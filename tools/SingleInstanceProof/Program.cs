using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Microsoft.Windows.AppLifecycle;
using Quill;
using Quill.Services;

// =====================================================================
// AUDIT FINDING 9 - one Quill per library. The DECISIONS, measured against the
// SHIPPED code (SingleInstancePolicy.cs is linked, not copied).
//
//   1. WHICH LIBRARY a launch would open: QUILL_DATA_FOLDER, then settings.json
//      (then .bak ONLY on a parse failure, never on a read error), then the
//      pre-rename settings on a genuine first run, then the default.
//   2. THE KEY: one library, one key, however the folder is spelled.
//   3. REDIRECT OR START, and the not-responding refusal.
//   4. THE FOLDER PICKER: refuse a library another window has open.
//   5. THE DECISION WRITES NOTHING: a fake data folder hashed and time-stamped
//      before and after.
//   6. THE UNLINKABLE WIRING, asserted against the source text.
//
// Every file lives in one fresh folder under %TEMP% and every path is checked
// against it. Nothing of the owner's is read.
// =====================================================================

bool failed = false;
int checks = 0;
void Check(bool ok, string label, string? detail = null)
{
    checks++;
    Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {label}" + (detail != null && !ok ? $"  -> {detail}" : ""));
    if (!ok) failed = true;
}

static string RepoRoot()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "Quill.sln"))) d = d.Parent;
    return d?.FullName ?? throw new InvalidOperationException("Quill.sln not found above " + AppContext.BaseDirectory);
}

static string StripComments(string s) => Regex.Replace(Regex.Replace(s, @"//[^\r\n]*", ""), @"/\*.*?\*/", "", RegexOptions.Singleline);

static string MethodBody(string source, string signatureAnchor)
{
    int start = source.IndexOf(signatureAnchor, StringComparison.Ordinal);
    if (start < 0) return string.Empty;
    int after = start + signatureAnchor.Length;
    int nextPub = source.IndexOf("\n    public ", after, StringComparison.Ordinal);
    int nextPriv = source.IndexOf("\n    private ", after, StringComparison.Ordinal);
    int nextInt = source.IndexOf("\n    internal ", after, StringComparison.Ordinal);
    int end = new[] { nextPub, nextPriv, nextInt }.Where(x => x > start).DefaultIfEmpty(source.Length).Min();
    return source.Substring(start, end - start);
}

// ---- the sandbox: ONE fresh folder under %TEMP%, and a guard on every path ----
string tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd('\\') + "\\";
string root = Path.Combine(tempRoot, "SingleInstanceProof-" + Guid.NewGuid().ToString("N")[..12]);
string Guard(string p)
{
    string full = Path.GetFullPath(p);
    if (!full.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) && !string.Equals(full, root, StringComparison.OrdinalIgnoreCase))
        throw new InvalidOperationException("REFUSED: path outside the scratch folder: " + full);
    return full;
}
string Dir(params string[] parts) => Guard(Path.Combine(new[] { root }.Concat(parts).ToArray()));
void Write(string path, string text) { path = Guard(path); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }

int reads = 0;
List<string> readLog = new();
(SettingsFileRead, string?) Reader(string path)
{
    Guard(path);                       // a read outside the sandbox is a hard stop
    reads++; readLog.Add(path);
    return SingleInstancePolicy.ReadFileReadOnly(path);
}
SettingsParse Parse(string t) => SingleInstancePolicy.ParseDataFolder(t);

Directory.CreateDirectory(root);
Console.WriteLine("scratch folder: " + root);
try
{
    // =================================================================
    Console.WriteLine("\n== 1. WHICH LIBRARY A LAUNCH WOULD OPEN ==");
    // =================================================================
    string anchor = Dir("docs", "Quill"), oldAnchor = Dir("docs", "LectureInk");
    string libX = Dir("libs", "X"), libY = Dir("libs", "Y"), libEnv = Dir("libs", "Env");
    FolderResolution R(string? env) => SingleInstancePolicy.ResolveLibraryFolder(env, anchor, oldAnchor, Reader, Parse);
    void ResetAnchors() { foreach (var d in new[] { anchor, oldAnchor }) if (Directory.Exists(d)) Directory.Delete(d, true); }

    ResetAnchors();
    var r = R(null);
    Check(r.Source == FolderSource.Default && r.RawFolder == anchor, "no settings anywhere -> the default anchor", $"{r}");

    Write(Path.Combine(anchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libX) + "}");
    r = R(null);
    Check(r.Source == FolderSource.Settings && r.RawFolder == libX, "settings.json DataFolder is used", $"{r}");

    reads = 0; readLog.Clear();
    r = R(libEnv);
    Check(r.Source == FolderSource.Environment && r.RawFolder == libEnv, "QUILL_DATA_FOLDER beats settings.json", $"{r}");
    Check(reads == 0, "with QUILL_DATA_FOLDER set no settings file is read at all (the variable also moves the anchor)", $"reads: {string.Join(", ", readLog)}");
    r = R("   ");
    Check(r.Source == FolderSource.Settings, "a whitespace-only QUILL_DATA_FOLDER is ignored (as LibraryStore.EnvFolder does)", $"{r}");

    Write(Path.Combine(anchor, "settings.json"), "{\"ImportedLegacy\":true}");
    r = R(null);
    Check(r.Source == FolderSource.Default && r.RawFolder == anchor, "settings.json without DataFolder -> the anchor", $"{r}");
    Write(Path.Combine(anchor, "settings.json"), "{\"DataFolder\":\"  \"}");
    r = R(null);
    Check(r.Source == FolderSource.Default && r.RawFolder == anchor, "blank DataFolder -> the anchor", $"{r}");

    // finding 17: parse failure falls to .bak, a read error does NOT
    Write(Path.Combine(anchor, "settings.json"), "{ not json");
    Write(Path.Combine(anchor, "settings.json.bak"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + "}");
    r = R(null);
    Check(r.Source == FolderSource.SettingsBackup && r.RawFolder == libY, "settings.json does not PARSE -> settings.json.bak is used", $"{r}");
    foreach (var bad in new[] { "null", "[1,2]", "\"text\"", "{\"DataFolder\":5}", "" })
    {
        Write(Path.Combine(anchor, "settings.json"), bad);
        r = R(null);
        Check(r.Source == FolderSource.SettingsBackup, $"primary '{bad}' counts as unparsable -> .bak", $"{r}");
    }
    Write(Path.Combine(anchor, "settings.json"), "{ not json");
    Write(Path.Combine(anchor, "settings.json.bak"), "also not json");
    r = R(null);
    Check(r.Source == FolderSource.SettingsUnusable && r.RawFolder == anchor, "both unparsable -> unusable (app fails closed), keyed on the anchor", $"{r}");

    // a REAL read error: the file is held open exclusively
    Write(Path.Combine(anchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libX) + "}");
    Write(Path.Combine(anchor, "settings.json.bak"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + "}");
    using (var held = new FileStream(Guard(Path.Combine(anchor, "settings.json")), FileMode.Open, FileAccess.Read, FileShare.None))
    {
        reads = 0; readLog.Clear();
        r = R(null);
        Check(r.Source == FolderSource.SettingsUnusable && r.RawFolder == anchor, "settings.json held open (READ error) -> unusable, keyed on the anchor", $"{r}");
        Check(!readLog.Any(p => p.EndsWith(".bak")), "...and its .bak is NOT consulted (finding 17)", string.Join(", ", readLog));
    }

    // pre-rename adoption only on a genuine first run
    ResetAnchors();
    Write(Path.Combine(oldAnchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + "}");
    r = R(null);
    Check(r.Source == FolderSource.LegacySettings && r.RawFolder == libY, "no settings.json, no .bak: the pre-rename settings are adopted", $"{r}");
    Write(Path.Combine(anchor, "settings.json"), "{\"ImportedLegacy\":true}");
    r = R(null);
    Check(r.Source == FolderSource.Default, "settings.json present: the pre-rename settings are NOT adopted", $"{r}");
    ResetAnchors();
    Write(Path.Combine(anchor, "settings.json.bak"), "{ not json");
    Write(Path.Combine(oldAnchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + "}");
    r = R(null);
    Check(r.Source == FolderSource.SettingsUnusable, "only a .bak exists (and is bad): the pre-rename settings are NOT adopted (the app's sawFile)", $"{r}");
    ResetAnchors();
    Write(Path.Combine(oldAnchor, "settings.json"), "garbage");
    r = R(null);
    Check(r.Source == FolderSource.Default, "pre-rename settings unparsable -> the default", $"{r}");
    ResetAnchors();
    reads = 0;
    r = R(libEnv);
    Check(reads == 0, "env set: not even the pre-rename folder is read", $"reads {reads}");

    // =================================================================
    Console.WriteLine("\n== 2. THE KEY: ONE LIBRARY, ONE KEY ==");
    // =================================================================
    string Key(string p, Func<string, string>? canon = null) =>
        SingleInstancePolicy.InstanceKey(SingleInstancePolicy.NormaliseFolder(p, canon));
    Directory.CreateDirectory(Dir("keys", "Notes"));
    string baseP = Dir("keys", "Notes");
    string kBase = Key(baseP);
    Check(Key(baseP + "\\") == kBase, "trailing backslash");
    Check(Key(baseP + "\\\\") == kBase, "doubled trailing backslash");
    Check(Key(baseP + "/") == kBase, "trailing forward slash");
    Check(Key(baseP.ToUpperInvariant()) == kBase, "upper case");
    Check(Key(baseP.ToLowerInvariant()) == kBase, "lower case");
    Check(Key(baseP.Replace('\\', '/')) == kBase, "forward slashes");
    Check(Key(Dir("keys", "Other", "..", "Notes")) == kBase, "dot-dot segment");
    Check(Key(Dir("keys", ".", "Notes")) == kBase, "dot segment");
    Check(Key(@"\\?\" + baseP) == kBase, @"\\?\ extended prefix");
    string rel = Path.GetRelativePath(Environment.CurrentDirectory, baseP);
    if (Path.GetPathRoot(rel) == "")
        Check(Key(rel) == kBase, "relative path (resolved against the working directory, as the file system does)");
    string drv = Path.GetPathRoot(baseP)!;
    Check(Key(drv) == Key(drv.ToLowerInvariant()) && SingleInstancePolicy.NormaliseFolder(drv).EndsWith("\\"), "a drive root keeps its one separator and is stable", SingleInstancePolicy.NormaliseFolder(drv));
    Check(Key(Dir("keys", "Notes2")) != kBase, "a different folder has a different key");
    Check(Key(Dir("keys", "Notes")) != Key(Dir("keys", "Notes", "sub")), "a sub-folder is a different library");
    Check(kBase.StartsWith("Quill.Library.") && kBase.Length == "Quill.Library.".Length + 32, "key shape: prefix + 32 hex characters", kBase);

    Check(Key(Dir("keys", "Notes"), FolderCanonicaliser.Canonicalise) == Key(Dir("keys", "NOTES") + "\\", FolderCanonicaliser.Canonicalise),
        "with the real canonicaliser: case and trailing separator still collapse");
    string nonexist = Dir("keys", "NotYet", "a", "b");
    Check(Key(nonexist, FolderCanonicaliser.Canonicalise) == Key(nonexist.ToUpperInvariant() + "\\", FolderCanonicaliser.Canonicalise),
        "a folder that does not exist yet still gets a stable key");
    Check(!Directory.Exists(Dir("keys", "NotYet")), "...and computing it did not create it");

    // 8.3 short name
    string longName = Dir("keys", "A Rather Long Folder Name For Short Names");
    Directory.CreateDirectory(longName);
    var sb = new StringBuilder(512);
    uint n = GetShortPathNameW(longName, sb, 512);
    string shortP = n > 0 ? sb.ToString() : longName;
    if (!string.Equals(shortP, longName, StringComparison.OrdinalIgnoreCase))
    {
        // .NET's own Path.GetFullPath already expands 8.3 names, so there is no un-canonicalised control to fail
        Check(Key(shortP, FolderCanonicaliser.Canonicalise) == Key(longName, FolderCanonicaliser.Canonicalise), "8.3 short name and long name -> the same key with the canonicaliser", shortP);
    }
    else Console.WriteLine("  [skip] this volume has 8.3 names disabled: no short name to test (listed in the report)");

    // junction
    string real = Dir("keys", "RealLib"); Directory.CreateDirectory(Path.Combine(real, "sub"));
    string junc = Dir("keys", "JunctionToRealLib");
    var mk = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{junc}\" \"{real}\"") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true })!;
    mk.StandardOutput.ReadToEnd(); mk.StandardError.ReadToEnd(); mk.WaitForExit();
    if (Directory.Exists(junc))
    {
        Check(Key(junc) != Key(real), "(control) without the canonicaliser a junction and its target differ");
        Check(Key(junc, FolderCanonicaliser.Canonicalise) == Key(real, FolderCanonicaliser.Canonicalise), "junction and its target -> the same key");
        Check(Key(Path.Combine(junc, "sub"), FolderCanonicaliser.Canonicalise) == Key(Path.Combine(real, "sub"), FolderCanonicaliser.Canonicalise), "a folder reached THROUGH the junction -> the same key as the real one");
        Check(Key(Path.Combine(junc, "new", "deep"), FolderCanonicaliser.Canonicalise) == Key(Path.Combine(real, "new", "deep"), FolderCanonicaliser.Canonicalise), "a not-yet-existing folder below the junction -> the same key");
        // the whole decision pipeline, as Program.Main runs it: the SAME library reached through a junction is ONE library
        var ij = SingleInstancePolicy.Identify(junc, anchor, oldAnchor, Reader, Parse, FolderCanonicaliser.Canonicalise);
        var ir = SingleInstancePolicy.Identify(real, anchor, oldAnchor, Reader, Parse, FolderCanonicaliser.Canonicalise);
        Check(ij.Key == ir.Key, "Identify (the pipeline Program.Main runs): junction and target resolve to ONE key");
        Directory.Delete(junc);        // removes the link only
    }
    else Console.WriteLine("  [skip] mklink /J not available here (listed in the report)");

    // =================================================================
    Console.WriteLine("\n== 3. REDIRECT OR START ==");
    // =================================================================
    Check(SingleInstancePolicy.Decide(false, null) == LaunchAction.StartAsFirst, "nobody owns the key -> start as the first instance");
    Check(SingleInstancePolicy.Decide(false, false) == LaunchAction.StartAsFirst, "no owner: responsiveness is irrelevant");
    Check(SingleInstancePolicy.Decide(true, true) == LaunchAction.RedirectAndExit, "owner answers -> redirect and exit");
    Check(SingleInstancePolicy.Decide(true, null) == LaunchAction.RedirectAndExit, "owner state unknown (no window yet: the loading veil's first moments) -> redirect and exit, never start a second writer");
    Check(SingleInstancePolicy.Decide(true, false) == LaunchAction.RefuseNotResponding, "owner hung -> refuse with the message, never start");
    Check(SingleInstancePolicy.NotRespondingMessage.Contains("not responding") && SingleInstancePolicy.NotRespondingMessage.Contains("Close it first"), "the not-responding message says what the owner ruled");
    Check(SingleInstancePolicy.GetNotRespondingMessage(new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessage, "not-responding box picks English for en-US");
    Check(SingleInstancePolicy.GetNotRespondingMessage(new CultureInfo("tr-TR")) == SingleInstancePolicy.NotRespondingMessageTr && SingleInstancePolicy.NotRespondingMessageTr != SingleInstancePolicy.NotRespondingMessage, "not-responding box picks Turkish for tr-TR");
    Check(SingleInstancePolicy.GetNotRespondingMessage(new CultureInfo("it-IT")) == SingleInstancePolicy.NotRespondingMessageIt && SingleInstancePolicy.NotRespondingMessageIt != SingleInstancePolicy.NotRespondingMessage && SingleInstancePolicy.NotRespondingMessageIt != SingleInstancePolicy.NotRespondingMessageTr, "not-responding box picks Italian for it-IT");
    Check(SingleInstancePolicy.GetNotRespondingMessage(new CultureInfo("de-DE")) == SingleInstancePolicy.NotRespondingMessage, "not-responding box falls back to English for de-DE");

    // In-app language takes priority over Windows UI culture; missing / empty / unknown falls back to CurrentUICulture (owner ruling 2026-11-13)
    Check(SingleInstancePolicy.GetNotRespondingMessage("tr", new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessageTr, "not-responding box uses Quill setting 'tr' even on English Windows");
    Check(SingleInstancePolicy.GetNotRespondingMessage("it", new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessageIt, "not-responding box uses Quill setting 'it' even on English Windows");
    Check(SingleInstancePolicy.GetNotRespondingMessage("en-US", new CultureInfo("tr-TR")) == SingleInstancePolicy.NotRespondingMessage, "not-responding box uses Quill setting 'en-US' even on Turkish Windows");
    Check(SingleInstancePolicy.GetNotRespondingMessage("", new CultureInfo("tr-TR")) == SingleInstancePolicy.NotRespondingMessageTr, "not-responding box empty app setting ('follow Windows') falls back to CurrentUICulture (tr-TR)");
    Check(SingleInstancePolicy.GetNotRespondingMessage(null, new CultureInfo("tr-TR")) == SingleInstancePolicy.NotRespondingMessageTr, "not-responding box missing app setting falls back to CurrentUICulture (tr-TR)");
    Check(SingleInstancePolicy.GetNotRespondingMessage("fr", new CultureInfo("tr-TR")) == SingleInstancePolicy.NotRespondingMessageTr, "not-responding box unknown app setting 'fr' falls back to CurrentUICulture (tr-TR)");
    Check(SingleInstancePolicy.GetNotRespondingMessage("fr", new CultureInfo("de-DE")) == SingleInstancePolicy.NotRespondingMessage, "not-responding box unknown app setting + unknown Windows UI culture falls back to English");
    Check(SingleInstancePolicy.GetNotRespondingMessage(" tr ", new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessageTr, "not-responding box trims whitespace around Quill setting ' tr '");
    Check(SingleInstancePolicy.GetNotRespondingMessage("tr_TR", new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessageTr && SingleInstancePolicy.GetNotRespondingMessage("it_IT", new CultureInfo("en-US")) == SingleInstancePolicy.NotRespondingMessageIt, "not-responding box supports underscore locale tags ('tr_TR', 'it_IT')");

    // Settings Language extraction across settings.json / .bak / Default / SettingsUnusable / env-refusal
    {
        ResetAnchors();
        Write(Path.Combine(anchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libX) + ",\"Settings\":{\"Language\":\"tr\"}}");
        var resSet = R(null);
        Check(resSet.Source == FolderSource.Settings && resSet.Language == "tr", "ResolveLibraryFolder captures Language from Settings in settings.json");

        Write(Path.Combine(anchor, "settings.json"), "{\"Settings\":{\"Language\":\"it\"}}");
        var resDef = R(null);
        Check(resDef.Source == FolderSource.Default && resDef.Language == "it", "ResolveLibraryFolder captures Language even when DataFolder is absent (Default)");

        Write(Path.Combine(anchor, "settings.json"), "{ not json");
        Write(Path.Combine(anchor, "settings.json.bak"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + ",\"Settings\":{\"Language\":\"tr\"}}");
        var resBak = R(null);
        Check(resBak.Source == FolderSource.SettingsBackup && resBak.Language == "tr", "ResolveLibraryFolder captures Language from settings.json.bak on parse failure");

        using (var held = new FileStream(Guard(Path.Combine(anchor, "settings.json")), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var resErr = R(null);
            Check(resErr.Source == FolderSource.SettingsUnusable && resErr.Language == null, "unreadable settings.json yields null Language (falls back to CurrentUICulture)");
        }

        string envLangDir = Dir("libs", "EnvLang");
        Write(Path.Combine(envLangDir, "settings.json"), "{\"Settings\":{\"Language\":\"tr\"}}");
        Check(SingleInstancePolicy.ResolveLanguageFromFolder(envLangDir, Reader, Parse) == "tr", "ResolveLanguageFromFolder reads Language for QUILL_DATA_FOLDER refusal");
        Write(Path.Combine(envLangDir, "settings.json"), "{ bad");
        Write(Path.Combine(envLangDir, "settings.json.bak"), "{\"Settings\":{\"Language\":\"it\"}}");
        Check(SingleInstancePolicy.ResolveLanguageFromFolder(envLangDir, Reader, Parse) == "it", "ResolveLanguageFromFolder falls back to .bak on parse failure");
        using (var held2 = new FileStream(Guard(Path.Combine(envLangDir, "settings.json")), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Check(SingleInstancePolicy.ResolveLanguageFromFolder(envLangDir, Reader, Parse) == null, "ResolveLanguageFromFolder returns null on read error without consulting .bak");
        }
        Check(SingleInstancePolicy.ResolveLanguageFromFolder(Dir("libs", "MissingEnvLang"), Reader, Parse) == null, "ResolveLanguageFromFolder returns null when settings.json is missing");

        string bakOnlyLangDir = Dir("libs", "BakOnlyEnvLang");
        Write(Path.Combine(bakOnlyLangDir, "settings.json.bak"), "{\"Settings\":{\"Language\":\"tr\"}}");
        Check(SingleInstancePolicy.ResolveLanguageFromFolder(bakOnlyLangDir, Reader, Parse) == "tr", "ResolveLanguageFromFolder falls back to .bak when settings.json is missing");

        ResetAnchors();
        Write(Path.Combine(oldAnchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libY) + ",\"Settings\":{\"Language\":\"tr\"}}");
        var resLegDf = R(null);
        Check(resLegDf.Source == FolderSource.LegacySettings && resLegDf.RawFolder == libY && resLegDf.Language == "tr", "legacy adoption with DataFolder preserves Settings.Language");

        ResetAnchors();
        Write(Path.Combine(oldAnchor, "settings.json"), "{\"Settings\":{\"Language\":\"it\"}}");
        var resLegDef = R(null);
        Check(resLegDef.Source == FolderSource.Default && resLegDef.RawFolder == anchor && resLegDef.Language == "it", "legacy adoption without DataFolder preserves Settings.Language");

        var pNullSettings = SingleInstancePolicy.ParseDataFolder("{\"DataFolder\":\"C:\\\\lib\",\"Settings\":null}");
        Check(pNullSettings.Ok && pNullSettings.DataFolder == "C:\\lib" && pNullSettings.Language == null, "ParseDataFolder accepts null Settings object");
    }

    // FormatFailOpenMessage: one-line problem-log entry
    {
        var exMulti = new InvalidOperationException("line one\r\nline two\nline three");
        string line = SingleInstancePolicy.FormatFailOpenMessage(exMulti);
        Check(line.StartsWith("single-instance protection was off for this launch: InvalidOperationException:", StringComparison.Ordinal)
              && !line.Contains('\r') && !line.Contains('\n'),
            "FormatFailOpenMessage produces one clean problem-log line", line);

        var exBlank = new InvalidOperationException("   ");
        Check(SingleInstancePolicy.FormatFailOpenMessage(exBlank) == "single-instance protection was off for this launch: InvalidOperationException",
            "FormatFailOpenMessage omits ': ' when exception message is blank");
    }

    // ClaimOrHandOver orchestration, fail-open warning capture, and confirmed-owner refusal (owner rulings 2026-10-29 & 2026-11-13)
    {
        bool claimed = false, refused = false, fg = false, redir = false;
        Exception? failOpenEx = null;
        bool startFirst = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: k => "self",
            isCurrent: o => true,
            onClaimedAsFirst: (o, k) => claimed = k == "K1",
            isOwnerResponsive: _ => true,
            allowForeground: _ => fg = true,
            redirectActivation: _ => redir = true,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(startFirst && claimed && !refused && !fg && !redir && failOpenEx == null, "ClaimOrHandOver: first instance claims key and starts with no fail-open warning");

        claimed = refused = fg = redir = false; failOpenEx = null;
        bool handedOver = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: k => "other",
            isCurrent: o => false,
            onClaimedAsFirst: (o, k) => claimed = true,
            isOwnerResponsive: _ => true,
            allowForeground: _ => fg = true,
            redirectActivation: _ => { redir = true; return true; },
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(handedOver && fg && redir && !claimed && !refused && failOpenEx == null, "ClaimOrHandOver: responsive owner receives redirect and second launch exits");

        refused = false; failOpenEx = null;
        bool timedOutRefused = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: k => "other",
            isCurrent: o => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => true,
            allowForeground: _ => { },
            redirectActivation: _ => false,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(timedOutRefused && refused && failOpenEx == null, "ClaimOrHandOver: redirect timeout refuses and exits without starting");

        int tries = 0; claimed = refused = false; failOpenEx = null;
        bool recoveredAfterOwnerExit = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: k => ++tries == 1 ? "dying-owner" : "self",
            isCurrent: o => o == "self",
            onClaimedAsFirst: (_, _) => claimed = true,
            isOwnerResponsive: _ => true,
            allowForeground: _ => { },
            redirectActivation: _ => throw new InvalidOperationException("owner exited mid-redirect"),
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(recoveredAfterOwnerExit && claimed && !refused && tries == 2 && failOpenEx == null, "ClaimOrHandOver: owner exiting during redirect is retried and claimed cleanly");

        refused = false; failOpenEx = null;
        bool startOnIdentifyThrow = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => throw new IOException("identify failed"),
            findOrRegister: _ => "other",
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => false,
            allowForeground: _ => { },
            redirectActivation: _ => false,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(startOnIdentifyThrow && !refused && failOpenEx is IOException, "fail-open: if identification throws, Quill starts anyway and records the exception");

        refused = false; failOpenEx = null;
        bool startOnRegisterThrow = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => throw new InvalidOperationException("FindOrRegisterForKey failed"),
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => false,
            allowForeground: _ => { },
            redirectActivation: _ => false,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(startOnRegisterThrow && !refused && failOpenEx is InvalidOperationException, "fail-open: if FindOrRegisterForKey throws, Quill starts anyway and records the exception");

        refused = false; failOpenEx = null;
        bool startOnIsCurrentThrow = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => "owner",
            isCurrent: _ => throw new InvalidOperationException("IsCurrent failed"),
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => false,
            allowForeground: _ => { },
            redirectActivation: _ => false,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(startOnIsCurrentThrow && !refused && failOpenEx is InvalidOperationException, "fail-open: if IsCurrent throws, Quill starts anyway and records the exception");

        refused = false; failOpenEx = null;
        bool startOnSubscribeThrow = SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => "self",
            isCurrent: _ => true,
            onClaimedAsFirst: (_, _) => throw new InvalidOperationException("Activated += failed"),
            isOwnerResponsive: _ => false,
            allowForeground: _ => { },
            redirectActivation: _ => false,
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(startOnSubscribeThrow && !refused && failOpenEx is InvalidOperationException, "fail-open: if Activated subscription throws, Quill starts anyway and records the exception");

        int redirAttempts = 0; refused = false; failOpenEx = null;
        bool refuseOnRedirectThrow = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => "other",
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => true,
            allowForeground: _ => { },
            redirectActivation: _ => { redirAttempts++; throw new InvalidOperationException("RedirectActivationToAsync failed"); },
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(refuseOnRedirectThrow && refused && redirAttempts == 3 && failOpenEx == null, "confirmed owner: if RedirectActivationToAsync throws on all 3 attempts, Quill refuses and exits without starting");

        refused = redir = false; failOpenEx = null;
        bool handedOverOnRespThrow = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => "other",
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => throw new InvalidOperationException("Process.GetProcessById failed"),
            allowForeground: _ => { },
            redirectActivation: _ => { redir = true; return true; },
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(handedOverOnRespThrow && redir && !refused && failOpenEx == null, "ClaimOrHandOver: isOwnerResponsive throwing treats responsiveness as unknown and attempts redirect");

        refused = redir = false; failOpenEx = null;
        bool handedOverOnAllowFgThrow = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => "K1",
            findOrRegister: _ => "other",
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => true,
            allowForeground: _ => throw new InvalidOperationException("UIPI denied"),
            redirectActivation: _ => { redir = true; return true; },
            refuseNotResponding: () => refused = true,
            onFailOpen: ex => failOpenEx = ex);
        Check(handedOverOnAllowFgThrow && redir && !refused && failOpenEx == null, "ClaimOrHandOver: allowForeground throwing does not fail open (still redirects and exits)");
    }

    // the whole pipeline: the same library reached two ways keeps the same decision input
    ResetAnchors();
    Write(Path.Combine(anchor, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(libX.ToUpperInvariant() + "\\") + "}");
    var a1 = SingleInstancePolicy.Identify(null, anchor, oldAnchor, Reader, Parse, FolderCanonicaliser.Canonicalise);
    var a2 = SingleInstancePolicy.Identify(libX, anchor, oldAnchor, Reader, Parse, FolderCanonicaliser.Canonicalise);
    Check(a1.Key == a2.Key, "a library chosen in settings.json and the same one chosen by QUILL_DATA_FOLDER share a key (one Quill)");
    var a3 = SingleInstancePolicy.Identify(libEnv, anchor, oldAnchor, Reader, Parse, FolderCanonicaliser.Canonicalise);
    Check(a1.Key != a3.Key, "a scratch library chosen with QUILL_DATA_FOLDER has its own key (runs beside the real one)");
    var a4 = SingleInstancePolicy.Identify(null, Dir("docs2", "Quill"), Dir("docs2", "LectureInk"), Reader, Parse, FolderCanonicaliser.Canonicalise);
    Check(a4.Key != a3.Key && a4.Key != a1.Key, "the default library has a third key");

    // =================================================================
    Console.WriteLine("\n== 4. THE FOLDER PICKER ==");
    // =================================================================
    string kNew = Key(libY), kOwn = Key(libX);
    Check(SingleInstancePolicy.MaySwitchTo(kNew, kOwn, new[] { Key(Dir("elsewhere")) }), "a folder nobody else has -> allowed");
    Check(!SingleInstancePolicy.MaySwitchTo(kNew, kOwn, new[] { kNew }), "a folder another window holds -> refused");
    Check(!SingleInstancePolicy.MaySwitchTo(kNew, kOwn, new[] { Key(Dir("e")), kNew, Key(Dir("f")) }), "...wherever it is in the list");
    Check(SingleInstancePolicy.MaySwitchTo(kOwn, kOwn, new[] { Key(Dir("e")) }), "the folder this window already holds -> a no-op, not a collision");
    Check(SingleInstancePolicy.MaySwitchTo(kOwn, kOwn, new[] { kOwn }), "the folder this window already holds -> allowed even if ownKey appears in list");
    Check(SingleInstancePolicy.MaySwitchTo(kNew, null, Array.Empty<string>()), "no instances, no key -> allowed");
    Check(SingleInstancePolicy.MaySwitchTo(() => throw new InvalidOperationException("normalise failed"), kOwn, () => new[] { kNew }), "fail-open: picker allows switch when key normalisation throws");
    Check(SingleInstancePolicy.MaySwitchTo(() => kNew, kOwn, () => throw new InvalidOperationException("GetInstances failed")), "fail-open: picker allows switch when GetInstances throws");
    Check(SingleInstancePolicy.NeedsRekey(kOwn, kNew) && !SingleInstancePolicy.NeedsRekey(kOwn, kOwn), "the registration moves only when the key changed");
    Check(SingleInstancePolicy.FolderOpenElsewhereMessage.Contains("another Quill window") && SingleInstancePolicy.FolderOpenElsewhereMessage.Contains("Nothing was changed"), "the refusal message says nothing was changed");

    // Loc tables (en-US, tr, it) contain the new key with natural translations (owner ruling 2026-10-29)
    {
        string repoRoot = RepoRoot();
        Dictionary<string, string> ReadResw(string lang)
        {
            string p = Path.Combine(repoRoot, "src", "Quill", "Strings", lang, "Resources.resw");
            var map = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var d in XDocument.Load(p).Root!.Elements("data"))
            {
                var name = (string?)d.Attribute("name");
                if (name != null) map[name] = (string?)d.Element("value") ?? "";
            }
            return map;
        }
        var en = ReadResw("en-US");
        var tr = ReadResw("tr");
        var it = ReadResw("it");
        string locKey = SingleInstancePolicy.FolderOpenElsewhereKey;
        Check(en.TryGetValue(locKey, out var enVal) && enVal == SingleInstancePolicy.FolderOpenElsewhereMessage, $"Loc table en-US has {locKey} matching FolderOpenElsewhereMessage");
        Check(tr.TryGetValue(locKey, out var trVal) && !string.IsNullOrWhiteSpace(trVal) && trVal != enVal, $"Loc table tr has {locKey} with Turkish translation");
        Check(it.TryGetValue(locKey, out var itVal) && !string.IsNullOrWhiteSpace(itVal) && itVal != enVal && itVal != trVal, $"Loc table it has {locKey} with Italian translation");
    }

    // =================================================================
    Console.WriteLine("\n== 5. THE DECISION WRITES NOTHING ==");
    // =================================================================
    string fake = Dir("fakeprofile");
    string fDocs = Path.Combine(fake, "Documents", "Quill"), fOld = Path.Combine(fake, "Documents", "LectureInk");
    string fData = Path.Combine(fake, "data");
    string fScratch = Path.Combine(fake, "scratchlib");           // exists, with a library in it
    string fNotYet = Path.Combine(fake, "never", "created");      // does NOT exist
    Write(Path.Combine(fDocs, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(fData) + "}");
    Write(Path.Combine(fDocs, "settings.json.bak"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(fScratch) + "}");
    Write(Path.Combine(fOld, "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(fData) + "}");
    Write(Path.Combine(fData, "library.json"), new string('x', 100_000));
    Write(Path.Combine(fData, "library.json.bak"), "{}");
    Write(Path.Combine(fData, "paint", "tile0.bin"), "tile");
    Write(Path.Combine(fScratch, "library.json"), "{\"Notebooks\":[]}");
    Thread.Sleep(50);

    string Snapshot()
    {
        var sbd = new StringBuilder();
        foreach (var e in Directory.EnumerateFileSystemEntries(fake, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            bool isDir = Directory.Exists(e);
            var info = isDir ? (FileSystemInfo)new DirectoryInfo(e) : new FileInfo(e);
            string hash = isDir ? "-" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e)));
            sbd.Append(e).Append('|').Append(isDir ? "D" : "F").Append('|').Append(isDir ? 0 : ((FileInfo)info).Length)
               .Append('|').Append(info.CreationTimeUtc.Ticks).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('|').Append(hash).AppendLine();
        }
        return sbd.ToString();
    }
    string before = Snapshot();
    int entriesBefore = before.Split('\n', StringSplitOptions.RemoveEmptyEntries).Length;
    var variants = new (string Name, string? Env)[] { ("settings route", null), ("env route (existing scratch library)", fScratch), ("env route (folder that does not exist)", fNotYet), ("env route, trailing slash + upper case", fScratch.ToUpperInvariant() + "\\") };
    foreach (var v in variants)
    {
        var id = SingleInstancePolicy.Identify(v.Env, fDocs, fOld, Reader, Parse, FolderCanonicaliser.Canonicalise);
        var d1 = SingleInstancePolicy.Decide(true, true);
        var d2 = SingleInstancePolicy.Decide(true, false);
        var d3 = SingleInstancePolicy.Decide(false, null);
        Console.WriteLine($"    {v.Name}: {id.Folder.Source}, key {id.Key}");
    }
    string afterV = Snapshot();
    Check(before == afterV, "settings route + 3 env routes: names, sizes, creation and write times and SHA-256 of every file identical before and after");
    Check(!Directory.Exists(fNotYet) && !Directory.Exists(Path.Combine(fake, "never")), "the folder QUILL_DATA_FOLDER named but that does not exist was NOT created");
    // the pre-rename route: take my own settings files away first (setup, not under test)
    File.Delete(Guard(Path.Combine(fDocs, "settings.json"))); File.Delete(Guard(Path.Combine(fDocs, "settings.json.bak")));
    string before2 = Snapshot();
    var legacyId = SingleInstancePolicy.Identify(null, fDocs, fOld, Reader, Parse, FolderCanonicaliser.Canonicalise);
    Check(legacyId.Folder.Source == FolderSource.LegacySettings, "(setup) the pre-rename route was taken", legacyId.Folder.Source.ToString());
    string after2 = Snapshot();
    Check(Directory.GetFileSystemEntries(fake, "*", SearchOption.AllDirectories).Length > 0 && entriesBefore >= 8, $"the fake data folder is populated ({entriesBefore} entries)");
    // compare the first batch (before the two deletes of my own) and the second
    Check(before2 == after2, "pre-rename route: names, sizes, creation and write times and SHA-256 of every file identical before and after");
    // a second, pristine tree
    string fake2 = Dir("fakeprofile2");
    Write(Path.Combine(fake2, "Documents", "Quill", "settings.json"), "{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(Path.Combine(fake2, "data")) + "}");
    Write(Path.Combine(fake2, "Documents", "Quill", "settings.json.bak"), "{}");
    Write(Path.Combine(fake2, "data", "library.json"), new string('y', 50_000));
    Write(Path.Combine(fake2, "scratchlib", "library.json"), "{}");
    Thread.Sleep(50);
    string Snap2()
    {
        var sbd = new StringBuilder();
        foreach (var e in Directory.EnumerateFileSystemEntries(fake2, "*", SearchOption.AllDirectories).OrderBy(x => x, StringComparer.Ordinal))
        {
            bool isDir = Directory.Exists(e);
            var info = isDir ? (FileSystemInfo)new DirectoryInfo(e) : new FileInfo(e);
            sbd.Append(e).Append('|').Append(isDir ? "D" : "F").Append('|').Append(info.CreationTimeUtc.Ticks).Append('|').Append(info.LastWriteTimeUtc.Ticks).Append('|')
               .Append(isDir ? "-" : Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(e)))).AppendLine();
        }
        return sbd.ToString();
    }
    string b = Snap2();
    foreach (var env in new string?[] { null, Path.Combine(fake2, "scratchlib"), Path.Combine(fake2, "nope", "deeper"), Path.Combine(fake2, "SCRATCHLIB") + "\\" })
        SingleInstancePolicy.Identify(env, Path.Combine(fake2, "Documents", "Quill"), Path.Combine(fake2, "Documents", "LectureInk"), Reader, Parse, FolderCanonicaliser.Canonicalise);
    string a = Snap2();
    Check(b == a, "settings route + three env routes: names, creation and write times and SHA-256 of every file identical before and after");
    Check(!Directory.Exists(Path.Combine(fake2, "nope")), "the env folder that does not exist was NOT created");
    Check(!Directory.Exists(Path.Combine(fake2, "Documents", "LectureInk")), "the missing pre-rename folder was NOT created");
    Console.WriteLine($"    ({reads} guarded reads so far, none outside the scratch folder)");

    // =================================================================
    Console.WriteLine("\n== 5b. SINGLEINSTANCE WIRING WITH FAKES (BEHAVIOUR) ==");
    // =================================================================
    {
        string? prevEnv = Environment.GetEnvironmentVariable(SingleInstancePolicy.EnvVarName);
        string siLibA = Dir("si_fakes", "LibA");
        string siLibB = Dir("si_fakes", "LibB");
        string siLibC = Dir("si_fakes", "LibC");
        Directory.CreateDirectory(siLibA);
        Directory.CreateDirectory(siLibB);
        Directory.CreateDirectory(siLibC);
        string keyA = SingleInstancePolicy.InstanceKey(SingleInstance.NormaliseFolder(siLibA));
        string keyB = SingleInstancePolicy.InstanceKey(SingleInstance.NormaliseFolder(siLibB));

        // R07-R10 & H10: test SingleInstance.ParseAppSettings directly by behaviour (via reflection)
        var parseMi = typeof(SingleInstance).GetMethod("ParseAppSettings", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)
            ?? throw new InvalidOperationException("SingleInstance.ParseAppSettings not found");
        SettingsParse RunParseAppSettings(string text) => (SettingsParse)parseMi.Invoke(null, new object[] { text })!;

        var pasValid = RunParseAppSettings("{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(siLibA) + ",\"Settings\":{\"Language\":\"tr\"}}");
        Check(pasValid.Ok && pasValid.DataFolder == siLibA && pasValid.Language == "tr",
            "SingleInstance.ParseAppSettings parses valid JSON with DataFolder and string Language");

        var pasNoFields = RunParseAppSettings("{}");
        Check(pasNoFields.Ok && pasNoFields.DataFolder == null && pasNoFields.Language == null,
            "SingleInstance.ParseAppSettings parses valid JSON without DataFolder or Language");

        var pasNullSettings = RunParseAppSettings("{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(siLibB) + ",\"Settings\":null}");
        Check(pasNullSettings.Ok && pasNullSettings.DataFolder == siLibB && pasNullSettings.Language == null,
            "SingleInstance.ParseAppSettings accepts null Settings dictionary");

        var pasNonStringLang = RunParseAppSettings("{\"DataFolder\":" + System.Text.Json.JsonSerializer.Serialize(siLibA) + ",\"Settings\":{\"Language\":42}}");
        Check(pasNonStringLang.Ok && pasNonStringLang.DataFolder == siLibA && pasNonStringLang.Language == null,
            "SingleInstance.ParseAppSettings ignores non-string Language value");

        var pasNullJson = RunParseAppSettings("null");
        Check(!pasNullJson.Ok && pasNullJson.DataFolder == null && pasNullJson.Language == null,
            "SingleInstance.ParseAppSettings rejects literal 'null' JSON");

        var pasBrokenJson = RunParseAppSettings("{ not valid json");
        Check(!pasBrokenJson.Ok && pasBrokenJson.DataFolder == null && pasBrokenJson.Language == null,
            "SingleInstance.ParseAppSettings rejects broken JSON without throwing");

        // Minor 1 & A13 guard: before calling SingleInstance.ClaimOrHandOver(), verify by behaviour every
        // policy route that resolves a library folder (ResolveLibraryFolder, Identify) and pin the
        // unlinkable SingleInstance.IdentifyThisLaunch() -> SingleInstancePolicy.Identify(GetEnvironmentVariable(EnvVarName), ...)
        // route, plus SingleInstancePolicy.ClaimOrHandOver hand-over without refuseNotResponding.
        string siRawForGuard = File.ReadAllText(Path.Combine(RepoRoot(), "src", "Quill", "SingleInstance.cs")).Replace("\r\n", "\n");
        string siStrippedForGuard = StripComments(siRawForGuard);

        bool envVarNameOk = SingleInstancePolicy.EnvVarName == "QUILL_DATA_FOLDER";
        Check(envVarNameOk, "SingleInstance pre-flight guard: SingleInstancePolicy.EnvVarName is QUILL_DATA_FOLDER");

        int preGuardReads = 0;
        var preGuardRes = SingleInstancePolicy.ResolveLibraryFolder(
            siLibA,
            Dir("si_fakes", "GuardAnchor"),
            Dir("si_fakes", "GuardOldAnchor"),
            p => { preGuardReads++; Guard(p); return (SettingsFileRead.Missing, null); },
            RunParseAppSettings);
        bool envHonoured = preGuardRes.Source == FolderSource.Environment && preGuardRes.RawFolder == siLibA && preGuardReads == 0;
        Check(envHonoured, "SingleInstance pre-flight guard: ResolveLibraryFolder honours QUILL_DATA_FOLDER with zero anchor reads");

        int preGuardIdReads = 0;
        var preGuardId = SingleInstancePolicy.Identify(
            siLibA,
            Dir("si_fakes", "GuardAnchor2"),
            Dir("si_fakes", "GuardOldAnchor2"),
            p => { preGuardIdReads++; Guard(p); return (SettingsFileRead.Missing, null); },
            RunParseAppSettings,
            FolderCanonicaliser.Canonicalise);
        bool idHonoured = preGuardId.Folder.Source == FolderSource.Environment && preGuardId.Folder.RawFolder == siLibA && preGuardId.Key == keyA && preGuardIdReads == 0;
        Check(idHonoured, "SingleInstance pre-flight guard: Identify honours QUILL_DATA_FOLDER with zero anchor reads");

        string siIdentifyBody = MethodBody(siStrippedForGuard, "IdentifyThisLaunch()");
        bool identifyLaunchOk = Regex.IsMatch(
            siIdentifyBody,
            @"SingleInstancePolicy\.Identify\s*\(\s*Environment\.GetEnvironmentVariable\s*\(\s*SingleInstancePolicy\.EnvVarName\s*\)\s*,");
        Check(identifyLaunchOk, "SingleInstance pre-flight guard: IdentifyThisLaunch passes QUILL_DATA_FOLDER to SingleInstancePolicy.Identify");

        string siClaimBodyForGuard = MethodBody(siStrippedForGuard, "ClaimOrHandOver()");
        bool claimCallsIdentifyLaunch = siClaimBodyForGuard.Contains("IdentifyThisLaunch()", StringComparison.Ordinal)
            && !siClaimBodyForGuard.Contains("SingleInstancePolicy.Identify", StringComparison.Ordinal)
            && !siClaimBodyForGuard.Contains("ResolveLibraryFolder", StringComparison.Ordinal);
        Check(claimCallsIdentifyLaunch, "SingleInstance pre-flight guard: ClaimOrHandOver resolves library only through IdentifyThisLaunch()");

        if (!envVarNameOk || !envHonoured || !idHonoured || !identifyLaunchOk || !claimCallsIdentifyLaunch)
            throw new InvalidOperationException("REFUSED: pre-flight library-resolution guard failed; stopping before SingleInstance.ClaimOrHandOver can touch MyDocuments.");

        bool preGuardRefused = false;
        bool preGuardHandOver = !SingleInstancePolicy.ClaimOrHandOver<string>(
            identifyKey: () => keyA,
            findOrRegister: _ => "foreign",
            isCurrent: _ => false,
            onClaimedAsFirst: (_, _) => { },
            isOwnerResponsive: _ => true,
            allowForeground: _ => { },
            redirectActivation: _ => true,
            refuseNotResponding: () => preGuardRefused = true);
        if (!preGuardHandOver || preGuardRefused)
            throw new InvalidOperationException("REFUSED: SingleInstancePolicy.ClaimOrHandOver called refuseNotResponding on a succeeding redirect; stopping before user32!MessageBoxW can block.");

        try
        {
            Environment.SetEnvironmentVariable(SingleInstancePolicy.EnvVarName, siLibA);

            // A15: fail-open in SingleInstance.ClaimOrHandOver sets startup warning and TakeStartupWarning clears it once
            AppInstance.FindOrRegisterHandler = _ => throw new InvalidOperationException("AppInstance unavailable");
            AppInstance.CurrentHandler = () => new AppInstance { IsCurrent = true };
            bool failOpenClaim = SingleInstance.ClaimOrHandOver();
            string? warn1 = SingleInstance.TakeStartupWarning();
            string? warn2 = SingleInstance.TakeStartupWarning();
            Check(failOpenClaim && warn1 != null && warn1.Contains("AppInstance unavailable") && warn2 == null,
                "SingleInstance: fail-open sets startup warning and TakeStartupWarning returns and clears it once");

            // R05 & X03: ClaimOrHandOver when a non-current owner holds the key and accepts the redirect hands over (returns false) and passes non-null activation args.
            // Pre-check comment-stripped SingleInstance.cs for both `RedirectTimeoutMs = 5000;` and `.Wait(RedirectTimeoutMs)` inside ClaimOrHandOver()
            // so mutants like A18 (`.Wait(0)`), X04 (`RedirectTimeoutMs = -1`), or `RedirectTimeoutMs = 0` fail without waiting forever or reaching user32!MessageBoxW.
            bool timeoutConstOk = Regex.IsMatch(siStrippedForGuard, @"\bprivate\s+const\s+int\s+RedirectTimeoutMs\s*=\s*5000\s*;");
            bool waitUsesConst = siClaimBodyForGuard.Contains(".Wait(RedirectTimeoutMs)", StringComparison.Ordinal);
            if (timeoutConstOk && waitUsesConst)
            {
                int redirectedToForeign = 0;
                AppActivationArguments? redirectedArgs = null;
                var foreignOwnerA = new AppInstance
                {
                    IsCurrent = false,
                    Key = keyA,
                    ProcessId = (uint)Environment.ProcessId,
                    OnRedirectActivation = args => { redirectedArgs = args; redirectedToForeign++; return Task.CompletedTask; }
                };
                var callerInstance = new AppInstance { IsCurrent = true, Key = keyA };
                AppInstance.FindOrRegisterHandler = _ => foreignOwnerA;
                AppInstance.CurrentHandler = () => callerInstance;
                bool secondLaunchStarts = SingleInstance.ClaimOrHandOver();
                Check(!secondLaunchStarts && redirectedToForeign == 1 && redirectedArgs != null && SingleInstance.OwnKey == null && SingleInstance.TakeStartupWarning() == null,
                    "SingleInstance.ClaimOrHandOver hands over (returns false) with non-null activation args and never starts a second writer when a non-current owner answers");
            }
            else
            {
                Check(false, "SingleInstance.ClaimOrHandOver hands over (returns false) with non-null activation args and never starts a second writer when a non-current owner answers",
                    "skipped live redirect call because RedirectTimeoutMs or .Wait(RedirectTimeoutMs) was mutated (would hang or enter modal user32!MessageBoxW)");
            }

            // A16 & A17: ClaimOrHandOver as first instance sets OwnKey and subscribes Activated -> MainWindow.HandleExternalActivation
            int extActivations = 0;
            App.MainWindowInstance = new MainWindow { OnExternalActivation = () => extActivations++ };
            var selfA = new AppInstance { IsCurrent = true, Key = keyA };
            AppInstance.FindOrRegisterHandler = k => { selfA.Key = k; return selfA; };
            AppInstance.CurrentHandler = () => selfA;
            bool claimedA = SingleInstance.ClaimOrHandOver();
            Check(claimedA && SingleInstance.OwnKey == keyA, "SingleInstance.ClaimOrHandOver sets OwnKey on first instance");
            selfA.RaiseActivated();
            Check(extActivations == 1, "SingleInstance.ClaimOrHandOver subscribes Activated -> MainWindow.HandleExternalActivation");

            // R12: ClaimOrHandOver stores _self = owner so a subsequent Rekey returning the same AppInstance object does not double-subscribe Activated
            bool unregSameObj = false;
            selfA.OnUnregisterKey = () => unregSameObj = true;
            AppInstance.FindOrRegisterHandler = k => { selfA.Key = k; return selfA; };
            SingleInstance.Rekey(siLibB);
            extActivations = 0;
            selfA.RaiseActivated();
            Check(unregSameObj && SingleInstance.OwnKey == keyB && extActivations == 1,
                "SingleInstance.ClaimOrHandOver records _self so Rekey returning the same AppInstance does not double-subscribe Activated");
            SingleInstance.Rekey(siLibA);

            // A21: MaySwitchTo filters !i.IsCurrent so another instance's key is refused while own key is allowed
            var otherB = new AppInstance { IsCurrent = false, Key = keyB };
            AppInstance.InstancesHandler = () => new[] { selfA, otherB };
            Check(!SingleInstance.MaySwitchTo(siLibB), "SingleInstance.MaySwitchTo refuses folder held by another (!IsCurrent) instance");
            Check(SingleInstance.MaySwitchTo(siLibA), "SingleInstance.MaySwitchTo allows folder already held by this instance");

            // A22 & A23: Rekey moves OwnKey to newKey when NeedsRekey and inst.IsCurrent, and attaches Activated
            var selfB = new AppInstance { IsCurrent = true, Key = keyB };
            bool unregisteredA = false;
            selfA.OnUnregisterKey = () => unregisteredA = true;
            AppInstance.FindOrRegisterHandler = k => k == keyB ? selfB : selfA;
            SingleInstance.Rekey(siLibB);
            Check(unregisteredA && SingleInstance.OwnKey == keyB, "SingleInstance.Rekey moves OwnKey to new library key");
            extActivations = 0;
            selfB.RaiseActivated();
            Check(extActivations == 1, "SingleInstance.Rekey subscribes Activated on new AppInstance");

            // R02: Rekey updates _self = inst so a second Rekey returning the same selfB object does not double-subscribe Activated
            bool unregSelfB1 = false;
            selfB.OnUnregisterKey = () => unregSelfB1 = true;
            AppInstance.CurrentHandler = () => selfB;
            AppInstance.FindOrRegisterHandler = k => { selfB.Key = k; return selfB; };
            SingleInstance.Rekey(siLibA);
            extActivations = 0;
            selfB.RaiseActivated();
            Check(unregSelfB1 && SingleInstance.OwnKey == keyA && extActivations == 1,
                "SingleInstance.Rekey updates _self to new AppInstance so a second Rekey returning it does not double-subscribe Activated");
            SingleInstance.Rekey(siLibB);

            // Minor 2 fix: Rekey rollback when !inst.IsCurrent unregisters old key on selfB, re-attaches Activated on backB, and updates _self
            var takenC = new AppInstance { IsCurrent = false, Key = Dir("si_fakes", "LibC") };
            var backB = new AppInstance { IsCurrent = true, Key = keyB };
            bool unregSelfBRollback = false;
            selfB.OnUnregisterKey = () => unregSelfBRollback = true;
            AppInstance.CurrentHandler = () => selfB;
            AppInstance.FindOrRegisterHandler = k => k == keyB ? backB : takenC;
            SingleInstance.Rekey(siLibC);
            Check(unregSelfBRollback && SingleInstance.OwnKey == keyB, "SingleInstance.Rekey rollback unregisters current key and keeps old OwnKey when new key is taken");
            extActivations = 0;
            backB.RaiseActivated();
            Check(extActivations == 1, "SingleInstance.Rekey rollback re-subscribes Activated on reclaimed old AppInstance");

            // H04: second rollback returning the same backB must not double-subscribe Activated (proves _self = back)
            bool unregBackBRollback2 = false;
            backB.OnUnregisterKey = () => unregBackBRollback2 = true;
            AppInstance.CurrentHandler = () => backB;
            SingleInstance.Rekey(siLibC);
            extActivations = 0;
            backB.RaiseActivated();
            Check(unregBackBRollback2 && extActivations == 1, "SingleInstance.Rekey rollback updates _self so repeated rollback does not double-subscribe Activated");

            // R01: Rekey rollback when oldKey was ALSO taken by another process (!back.IsCurrent) must NOT subscribe Activated on the foreign instance
            var stolenB = new AppInstance { IsCurrent = false, Key = keyB };
            bool unregBackBStolen = false;
            backB.OnUnregisterKey = () => unregBackBStolen = true;
            AppInstance.CurrentHandler = () => backB;
            AppInstance.FindOrRegisterHandler = k => k == keyB ? stolenB : takenC;
            SingleInstance.Rekey(siLibC);
            extActivations = 0;
            stolenB.RaiseActivated();
            Check(unregBackBStolen && extActivations == 0,
                "SingleInstance.Rekey rollback does not subscribe Activated when old key was also taken (!back.IsCurrent)");

            // Minor 2 & W6: ReleaseAfterClose calls AppInstance.GetCurrent().UnregisterKey() by behaviour and clears OwnKey
            bool unregOnClose = false;
            backB.OnUnregisterKey = () => unregOnClose = true;
            AppInstance.CurrentHandler = () => backB;
            SingleInstance.ReleaseAfterClose();
            Check(unregOnClose && SingleInstance.OwnKey == null, "SingleInstance.ReleaseAfterClose unregisters key on current AppInstance and clears OwnKey");
        }
        finally
        {
            Environment.SetEnvironmentVariable(SingleInstancePolicy.EnvVarName, prevEnv);
            AppInstance.FindOrRegisterHandler = null;
            AppInstance.CurrentHandler = null;
            AppInstance.InstancesHandler = null;
            App.MainWindowInstance = null;
            SingleInstance.ReleaseAfterClose();
            SingleInstance.TakeStartupWarning();
        }
    }

    // =================================================================
    Console.WriteLine("\n== 6. THE WIRING I CANNOT LINK, ASSERTED AGAINST THE SOURCE TEXT ==");
    // =================================================================
    string repo = RepoRoot();
    string src(params string[] p) => File.ReadAllText(Path.Combine(new[] { repo, "src", "Quill" }.Concat(p).ToArray())).Replace("\r\n", "\n");
    string program = src("Program.cs"), si = src("SingleInstance.cs"), policy = src("Services", "SingleInstancePolicy.cs");
    string mainwin = src("MainWindow.xaml.cs"), mwSi = src("MainWindow.SingleInstance.cs"), csproj = src("Quill.csproj"), store = src("Services", "LibraryStore.cs");
    // code only: a commented-out call must not satisfy an assertion
    program = StripComments(program); si = StripComments(si); policy = StripComments(policy); mwSi = StripComments(mwSi); mainwin = StripComments(mainwin);

    // (a) the real app resolves the library the way section 1 assumes
    void Has(string label, string hay, string needle)
    {
        bool ok = hay.Contains(needle, StringComparison.Ordinal);
        Check(ok, label, "the source no longer contains: " + needle.Trim());
    }

    Has("LibraryStore still reads QUILL_DATA_FOLDER", store, "Environment.GetEnvironmentVariable(\"QUILL_DATA_FOLDER\")");
    Has("LibraryStore.Dir still takes the variable, then DataFolder, then the anchor", store, "var e = EnvFolder;\n            if (e != null) return e;\n            var f = Settings.DataFolder;\n            return !string.IsNullOrWhiteSpace(f) ? f! : AnchorDir;");
    Has("the anchor is still the variable, else Documents\\Quill", store, "_anchorOverride ?? EnvFolder ??\n        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), \"Quill\");");
    Has("the settings file is still anchor\\settings.json", store, "Path.Combine(AnchorDir, \"settings.json\")");
    Has("the pre-rename anchor is still Documents\\LectureInk", store, "Environment.SpecialFolder.MyDocuments), \"LectureInk\");");
    Has("the .bak is still tried after the primary (SettingsPath + \".bak\")", store, "new[] { SettingsPath, SettingsPath + \".bak\" }");
    Has("a read error still stops the .bak (SettingsReadError ... break)", store, "SettingsReadError = true;");
    Has("pre-rename adoption still needs !sawFile and !IsIsolated", store, "if (_settings == null && !sawFile && !IsIsolated)");
    Has("settings are read with the plain JsonSerializer.Deserialize<AppSettings>", store, "var s = JsonSerializer.Deserialize<AppSettings>(text);");

    // (b) the decision comes first and the app starts only after it
    int iClaim = program.IndexOf("SingleInstance.ClaimOrHandOver()", StringComparison.Ordinal);
    int iStart = program.IndexOf("Application.Start(", StringComparison.Ordinal);
    int iComwrap = program.IndexOf("InitializeComWrappers()", StringComparison.Ordinal);
    Check(iComwrap >= 0 && iClaim > iComwrap && iStart > iClaim, "Program.Main: ComWrappers, then the single-instance decision, then Application.Start");
    Check(Regex.IsMatch(program, @"if \(!SingleInstance\.ClaimOrHandOver\(\)\) return;"), "Program.Main returns (no App, no window) when the decision is hand-over or refuse");
    Has("the XAML-generated Main is disabled", csproj, "DISABLE_XAML_GENERATED_MAIN");
    var progCode = Regex.Replace(Regex.Replace(program, @"//[^\r\n]*", ""), @"/\*.*?\*/", "", RegexOptions.Singleline);
    Check(!progCode.Contains("LibraryStore") && !progCode.Contains("new MainWindow"), "Program.cs touches neither LibraryStore nor a window");

    // (c) nothing before the decision writes
    string[] writeApis = { "File.WriteAll", "File.Create", "File.Delete", "File.Move", "File.Copy", "File.Append", "File.Replace", "Directory.CreateDirectory", "Directory.Delete", "Directory.Move", "FileMode.Create", "FileMode.Append", "FileMode.OpenOrCreate", "SetLastWrite", "SetCreationTime", "SaveSettings", "LogProblem", "LogNote", "LibraryStore.Dir", "LibraryStore.Settings", "BeginLoad", "WriteAtomic", "StreamWriter" };
    foreach (var (name, text) in new[] { ("Program.cs", program), ("SingleInstance.cs", si), ("SingleInstancePolicy.cs", policy) })
    {
        var code = Regex.Replace(Regex.Replace(text, @"//[^\n]*", ""), @"/\*.*?\*/", "", RegexOptions.Singleline);
        var hit = writeApis.Where(w => code.Contains(w, StringComparison.Ordinal)).ToList();
        Check(hit.Count == 0, $"{name} calls no write / create / log / load API", string.Join(", ", hit));
    }
    Check(si.IndexOf("IdentifyThisLaunch()", StringComparison.Ordinal) < si.IndexOf("AppInstance.FindOrRegisterForKey(key)", StringComparison.Ordinal), "SingleInstance: the library is identified BEFORE the key is claimed");
    Has("the key claim is AppInstance.FindOrRegisterForKey", si, "AppInstance.FindOrRegisterForKey(key)");
    Has("the second launch redirects the activation", si, "owner.RedirectActivationToAsync(args)");
    Has("the second launch lets the first take the foreground first", si, "AllowSetForegroundWindow(owner.ProcessId)");
    Check(si.IndexOf("AllowSetForegroundWindow(owner.ProcessId)", StringComparison.Ordinal) < si.IndexOf("RedirectActivationToAsync", StringComparison.Ordinal), "...and does so BEFORE the redirect");
    Has("a hung owner is detected with IsHungAppWindow", si, "IsHungAppWindow(h)");
    Has("SingleInstance delegates startup orchestration to SingleInstancePolicy.ClaimOrHandOver", si, "SingleInstancePolicy.ClaimOrHandOver(");
    Has("a launch that took no hand-over is refused, not started", policy, "if (!done) { refuseNotResponding(); return false; }");
    Has("the instance key comes from the policy", si, "SingleInstancePolicy.Identify(");
    Has("the app's own deserialiser judges the settings file", si, "JsonSerializer.Deserialize<LibraryStore.AppSettings>(text)");
    Has("the folder identity is canonicalised for the key", si, "FolderCanonicaliser.Canonicalise");

    // Method-scoped pins (kill W3, W5, W6, W7 and pin new fail-open logging / in-app language wiring)
    string siNormalise = MethodBody(si, "NormaliseFolder(string folder)");
    Has("W3 pin: SingleInstance.NormaliseFolder canonicalises with FolderCanonicaliser.Canonicalise", siNormalise, "SingleInstancePolicy.NormaliseFolder(folder, FolderCanonicaliser.Canonicalise)");

    string siMaySwitch = MethodBody(si, "MaySwitchTo(string newFolder)");
    Has("W5 pin: SingleInstance.MaySwitchTo passes _ownKey (not null)", siMaySwitch, "_ownKey,");
    Has("SingleInstance.MaySwitchTo normalises newFolder and reads AppInstance.GetInstances", siMaySwitch, "SingleInstancePolicy.InstanceKey(NormaliseFolder(newFolder))");
    Has("SingleInstance.MaySwitchTo enumerates other instances via AppInstance.GetInstances", siMaySwitch, "AppInstance.GetInstances()");

    string siRelease = MethodBody(si, "ReleaseAfterClose()");
    Has("W6 pin: SingleInstance.ReleaseAfterClose calls AppInstance.GetCurrent().UnregisterKey()", siRelease, "AppInstance.GetCurrent().UnregisterKey()");
    Has("SingleInstance.ReleaseAfterClose clears _ownKey", siRelease, "_ownKey = null;");

    string siClaim = MethodBody(si, "ClaimOrHandOver()");
    Has("SingleInstance.ClaimOrHandOver captures resolved = id.Folder for Refuse(resolved)", siClaim, "resolved = id.Folder;");
    Has("SingleInstance.ClaimOrHandOver passes resolved to Refuse(resolved)", siClaim, "refuseNotResponding: () => Refuse(resolved)");
    Has("SingleInstance.ClaimOrHandOver captures fail-open exception in memory via FormatFailOpenMessage", siClaim, "SingleInstancePolicy.FormatFailOpenMessage(ex)");
    Has("X04 pin: SingleInstance.RedirectTimeoutMs is 5000 ms", si, "private const int RedirectTimeoutMs = 5000;");
    Has("SingleInstance.ClaimOrHandOver waits RedirectTimeoutMs (not 0) for RedirectActivationToAsync", siClaim, ".Wait(RedirectTimeoutMs)");
    Has("X01 pin: SingleInstance.ClaimOrHandOver passes OwnerResponsive to isOwnerResponsive", siClaim, "isOwnerResponsive: OwnerResponsive,");

    string siOwnerResp = MethodBody(si, "OwnerResponsive(AppInstance owner)");
    Has("X05 pin: SingleInstance.OwnerResponsive returns null when MainWindowHandle is IntPtr.Zero", siOwnerResp, "if (h == IntPtr.Zero) return null;");
    Has("SingleInstance.OwnerResponsive returns !IsHungAppWindow(h)", siOwnerResp, "return !IsHungAppWindow(h);");

    string siParse = MethodBody(si, "ParseAppSettings(string text)");
    Has("SingleInstance.ParseAppSettings extracts Language from AppSettings.Settings", siParse, "s.Settings.TryGetValue(\"Language\"");
    Has("SingleInstance.ParseAppSettings checks Language ValueKind == String", siParse, "el.ValueKind == System.Text.Json.JsonValueKind.String");

    string siRefuse = MethodBody(si, "Refuse(FolderResolution? resolved)");
    Has("X06 pin: SingleInstance.Refuse checks FolderSource.Environment for live settings language", siRefuse, "resolved is { Source: FolderSource.Environment } envRes");
    Has("SingleInstance.Refuse resolves Language under QUILL_DATA_FOLDER after the refusal decision", siRefuse, "SingleInstancePolicy.ResolveLanguageFromFolder(");
    Has("SingleInstance.Refuse uses resolved?.Language on non-env launches", siRefuse, ": resolved?.Language;");
    Has("SingleInstance.Refuse picks message using Quill setting then CurrentUICulture", siRefuse, "SingleInstancePolicy.GetNotRespondingMessage(appLang, CultureInfo.CurrentUICulture)");

    string siRespawn = MethodBody(si, "Respawn()");
    Has("X09 pin: SingleInstance.Respawn returns early only when ProcessPath is null or empty", siRespawn, "if (string.IsNullOrEmpty(path)) return;");
    Has("SingleInstance.Respawn starts Environment.ProcessPath with UseShellExecute = false", siRespawn, "Process.Start(new ProcessStartInfo { FileName = path, UseShellExecute = false });");

    string mwBeginLoad = MethodBody(mainwin, "private async Task BeginLibraryLoadAsync()");
    int iFinish = mwBeginLoad.IndexOf("FinishStartup();", StringComparison.Ordinal);
    int iWarn = mwBeginLoad.IndexOf("SingleInstance.TakeStartupWarning()", StringComparison.Ordinal);
    int iLogNote = iWarn >= 0 ? mwBeginLoad.IndexOf("LibraryStore.LogNote(siWarning);", iWarn, StringComparison.Ordinal) : -1;
    Check(iFinish >= 0 && iWarn > iFinish && iLogNote > iWarn && iLogNote - iWarn < 200, "MainWindow.BeginLibraryLoadAsync logs fail-open warning to crash.log only AFTER FinishStartup()");

    // (d) first window: bring forward, restore minimised, closing latch
    string mwHandleExt = MethodBody(mwSi, "HandleExternalActivation()");
    string mwBring = MethodBody(mwSi, "BringToFrontForSecondLaunch()");
    Has("W7 pin: HandleExternalActivation latches when _closingSI is true", mwHandleExt, "if (_closingSI) { _relaunchAfterClose = true; return; }");
    Has("BringToFrontForSecondLaunch also guards _closingSI", mwBring, "if (_closingSI) { _relaunchAfterClose = true; return; }");
    Has("the first window restores a minimised window", mwBring, "if (IsIconic(hwnd)) ShowWindowSI(hwnd, SW_RESTORE_SI);");
    Has("...then takes the foreground and activates", mwBring, "SetForegroundWindow(hwnd);\n            Activate();");
    int iUnreg = mwSi.IndexOf("SingleInstance.ReleaseAfterClose();", StringComparison.Ordinal);
    int iLatch = mwSi.IndexOf("if (_relaunchAfterClose) SingleInstance.Respawn();", StringComparison.Ordinal);
    Check(iUnreg >= 0 && iLatch > iUnreg, "the key is released BEFORE the latch is read (no launch is lost)");
    Has("the app's start-up hands the window to the handler", src("App.xaml.cs"), "MainWindowInstance = new MainWindow();");
    int cb = mainwin.IndexOf("SingleInstanceClosingBegins();", StringComparison.Ordinal);
    int cc = mainwin.IndexOf("CaptureWindowPlacement();", cb, StringComparison.Ordinal);
    int cf = mainwin.IndexOf("LibraryStore.Flush();", cb, StringComparison.Ordinal);
    int ce = mainwin.IndexOf("SingleInstanceClosingEnds();", cb, StringComparison.Ordinal);
    Check(cb > 0 && cc > cb && cf > cc && ce > cf && ce - cb < 1500, "MainWindow.Closed: latch on first, key released after LibraryStore.Flush()");

    // (e) the folder picker asks first and re-keys after
    int p1 = mainwin.IndexOf("SingleInstance.MaySwitchTo(f)", StringComparison.Ordinal);
    int p2 = mainwin.IndexOf("LibraryStore.SetDataFolder(f, _library);", StringComparison.Ordinal);
    int p3 = mainwin.IndexOf("SingleInstance.Rekey(LibraryStore.Dir);", StringComparison.Ordinal);
    Check(p1 > 0 && p2 > p1 && p3 > p2, "folder picker: MaySwitchTo before SetDataFolder, Rekey after it");
    Has("the picker refuses with the localised policy key", mainwin, "ShowStatus(Loc.T(Quill.Services.SingleInstancePolicy.FolderOpenElsewhereKey));");
}
finally
{
    // delete only what this run created, inside its own scratch folder
    try { Guard(root); if (Directory.Exists(root)) Directory.Delete(root, true); } catch (Exception ex) { Console.WriteLine("  (cleanup: " + ex.Message + ")"); }
}

Console.WriteLine($"\n{checks} checks. " + (failed ? "**FAILED**" : "ALL PASSED"));
return failed ? 1 : 0;

[DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
static extern uint GetShortPathNameW(string longPath, StringBuilder shortPath, uint len);
