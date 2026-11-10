using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Quill.Helpers;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

var asm = Assembly.GetExecutingAssembly();

// ---------------------------------------------------------------------------
// 1. Language catalogue and embedded .resw stream availability
// ---------------------------------------------------------------------------
Check("Loc.Languages lists 3 languages (en-US, tr, it)",
      Loc.Languages.Length == 3 &&
      Loc.Languages[0] == ("en-US", "English") &&
      Loc.Languages[1] == ("tr", "Türkçe") &&
      Loc.Languages[2] == ("it", "Italiano"),
      $"count={Loc.Languages.Length}");

var distinctTags = Loc.Languages.Select(l => l.Tag).Distinct(StringComparer.OrdinalIgnoreCase).Count();
var distinctNames = Loc.Languages.Select(l => l.Name).Distinct(StringComparer.Ordinal).Count();
Check("Loc.Languages has no duplicate tags or display names",
      distinctTags == Loc.Languages.Length && distinctNames == Loc.Languages.Length,
      $"distinctTags={distinctTags}, distinctNames={distinctNames}");

// Parse raw .resw XML streams directly to check for duplicate keys, empty values,
// and exact key sets per language.
var rawEntriesByLang = new Dictionary<string, List<(string Key, string? Value)>>(StringComparer.OrdinalIgnoreCase);
var rawMapByLang = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
var rawCommentsByLang = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
var rawXmlSpaceByLang = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);

foreach (var (tag, name) in Loc.Languages)
{
    string resName = "Quill.Strings." + tag + ".resw";
    using var s = asm.GetManifestResourceStream(resName);
    Check($"Embedded resource stream '{resName}' ({name}) exists", s != null);
    var entries = new List<(string Key, string? Value)>();
    var map = new Dictionary<string, string>(StringComparer.Ordinal);
    var comments = new Dictionary<string, string>(StringComparer.Ordinal);
    bool allPreserveSpace = true;
    if (s != null)
    {
        var doc = XDocument.Load(s);
        foreach (var d in doc.Root!.Elements("data"))
        {
            string key = (string?)d.Attribute("name") ?? "";
            string? val = (string?)d.Element("value");
            string? comm = (string?)d.Element("comment");
            if ((string?)d.Attribute(XNamespace.Xml + "space") != "preserve")
                allPreserveSpace = false;
            entries.Add((key, val));
            map[key] = val ?? "";
            if (comm != null) comments[key] = comm;
        }
    }
    rawEntriesByLang[tag] = entries;
    rawMapByLang[tag] = map;
    rawCommentsByLang[tag] = comments;
    rawXmlSpaceByLang[tag] = allPreserveSpace;
}

// ---------------------------------------------------------------------------
// 2. No duplicate keys and no unnamed <data> elements in any .resw
// ---------------------------------------------------------------------------
foreach (var (tag, _) in Loc.Languages)
{
    var entries = rawEntriesByLang[tag];
    int unnamed = entries.Count(e => string.IsNullOrWhiteSpace(e.Key));
    var dupes = entries.GroupBy(e => e.Key, StringComparer.Ordinal)
                       .Where(g => g.Count() > 1)
                       .Select(g => g.Key)
                       .ToList();
    Check($"[{tag}] .resw has > 0 entries and 0 unnamed <data> elements",
          entries.Count > 0 && unnamed == 0,
          $"count={entries.Count}, unnamed={unnamed}");
    Check($"[{tag}] .resw has 0 duplicate keys",
          dupes.Count == 0,
          dupes.Count == 0 ? $"unique={entries.Count}" : "duplicates: " + string.Join(", ", dupes));
    Check($"[{tag}] All {entries.Count} <data> elements specify xml:space=\"preserve\"",
          rawXmlSpaceByLang[tag],
          rawXmlSpaceByLang[tag] ? "all entries preserve whitespace" : "missing xml:space=\"preserve\"");
}

// ---------------------------------------------------------------------------
// 3. No empty or whitespace-only values in any .resw or via Loc.T(key)
// ---------------------------------------------------------------------------
foreach (var (tag, _) in Loc.Languages)
{
    var entries = rawEntriesByLang[tag];
    var emptyKeys = entries.Where(e => string.IsNullOrWhiteSpace(e.Value))
                           .Select(e => e.Key)
                           .ToList();
    Check($"[{tag}] .resw has 0 empty or whitespace-only <value> elements",
          emptyKeys.Count == 0,
          emptyKeys.Count == 0 ? $"checked {entries.Count} values" : "empty: " + string.Join(", ", emptyKeys));
}

var allKeys = rawEntriesByLang.Values
    .SelectMany(list => list.Select(e => e.Key))
    .Distinct(StringComparer.Ordinal)
    .ToList();

Check("Union of all .resw keys is 148 keys",
      allKeys.Count == 148,
      $"allKeys.Count={allKeys.Count}");

foreach (var (tag, _) in Loc.Languages)
{
    Loc.SetLanguage(tag);
    Check($"Loc.SetLanguage(\"{tag}\") sets Loc.Current == \"{tag}\"",
          Loc.Current == tag,
          $"Loc.Current=\"{Loc.Current}\"");

    var emptyViaLoc = new List<string>();
    var untranslatedKeyFallthrough = new List<string>();
    foreach (var key in allKeys)
    {
        string val = Loc.T(key);
        if (string.IsNullOrWhiteSpace(val)) emptyViaLoc.Add(key);
        if (val == key) untranslatedKeyFallthrough.Add(key);
    }

    Check($"[{tag}] Loc.T(key) returns a non-empty value for all {allKeys.Count} keys",
          emptyViaLoc.Count == 0,
          emptyViaLoc.Count == 0 ? $"all {allKeys.Count} non-empty" : "empty: " + string.Join(", ", emptyViaLoc));

    Check($"[{tag}] Loc.T(key) resolves every known key to a translation (never falls through to the raw key name)",
          untranslatedKeyFallthrough.Count == 0,
          untranslatedKeyFallthrough.Count == 0
              ? $"all {allKeys.Count} resolved"
              : "fell through to key: " + string.Join(", ", untranslatedKeyFallthrough));
}

// ---------------------------------------------------------------------------
// 4. Key coverage between languages (en-US, tr, it)
// ---------------------------------------------------------------------------
var enMap = rawMapByLang["en-US"];
var trMap = rawMapByLang["tr"];
var itMap = rawMapByLang["it"];

var extraInTr = trMap.Keys.Where(k => !enMap.ContainsKey(k)).ToList();
var extraInIt = itMap.Keys.Where(k => !enMap.ContainsKey(k)).ToList();
Check("Every key in tr/Resources.resw exists in en-US/Resources.resw (0 orphan keys)",
      extraInTr.Count == 0,
      extraInTr.Count == 0 ? $"tr keys={trMap.Count}" : "extra: " + string.Join(", ", extraInTr));
Check("Every key in it/Resources.resw exists in en-US/Resources.resw (0 orphan keys)",
      extraInIt.Count == 0,
      extraInIt.Count == 0 ? $"it keys={itMap.Count}" : "extra: " + string.Join(", ", extraInIt));

var trOnlyVsIt = trMap.Keys.Except(itMap.Keys, StringComparer.Ordinal).ToList();
var itOnlyVsTr = itMap.Keys.Except(trMap.Keys, StringComparer.Ordinal).ToList();
Check("tr/Resources.resw and it/Resources.resw contain the exact same 148 keys",
      trMap.Count == 148 && itMap.Count == 148 && trOnlyVsIt.Count == 0 && itOnlyVsTr.Count == 0,
      $"tr={trMap.Count}, it={itMap.Count}, trOnly={trOnlyVsIt.Count}, itOnly={itOnlyVsTr.Count}");

var missingInTr = enMap.Keys.Where(k => !trMap.ContainsKey(k)).ToList();
var missingInIt = enMap.Keys.Where(k => !itMap.ContainsKey(k)).ToList();
Check("All 148 en-US keys are present in tr/Resources.resw (0 missing)",
      enMap.Count == 148 && trMap.Count == 148 && missingInTr.Count == 0,
      $"en-US={enMap.Count}, tr={trMap.Count}, missing={missingInTr.Count}");
Check("All 148 en-US keys are present in it/Resources.resw (0 missing)",
      enMap.Count == 148 && itMap.Count == 148 && missingInIt.Count == 0,
      $"en-US={enMap.Count}, it={itMap.Count}, missing={missingInIt.Count}");

Check("tr/Resources.resw keys follow the exact same ordering as en-US",
      rawEntriesByLang["tr"].Select(e => e.Key).SequenceEqual(enMap.Keys),
      "tr keys match en-US order");
Check("it/Resources.resw keys follow the exact same ordering as en-US",
      rawEntriesByLang["it"].Select(e => e.Key).SequenceEqual(enMap.Keys),
      "it keys match en-US order");

var enComments = rawCommentsByLang["en-US"];
var trComments = rawCommentsByLang["tr"];
var itComments = rawCommentsByLang["it"];
Check("Any comment elements in en-US/Resources.resw are preserved in tr/Resources.resw",
      enComments.All(kv => trComments.TryGetValue(kv.Key, out var c) && c == kv.Value),
      $"en-US comments={enComments.Count}, tr comments={trComments.Count}");
Check("Any comment elements in en-US/Resources.resw are preserved in it/Resources.resw",
      enComments.All(kv => itComments.TryGetValue(kv.Key, out var c) && c == kv.Value),
      $"en-US comments={enComments.Count}, it comments={itComments.Count}");

// Names and symbols exempt from English identity check:
// Glow.Aurora: proper name of atmospheric glow effect (universal)
// Tool.ZoomBtn: "Zoom" is standard technical loanword in Italian
var allowedSameInTr = new HashSet<string>(StringComparer.Ordinal) { "Glow.Aurora" };
var trSameAsEn = trMap.Where(kv => kv.Value == enMap[kv.Key] && !allowedSameInTr.Contains(kv.Key))
                      .Select(kv => kv.Key).ToList();
Check("No tr/Resources.resw value equals English unless whitelisted name/symbol (Glow.Aurora)",
      trSameAsEn.Count == 0,
      trSameAsEn.Count == 0 ? "0 unexempt identical values" : "identical: " + string.Join(", ", trSameAsEn));

var allowedSameInIt = new HashSet<string>(StringComparer.Ordinal) { "Glow.Aurora", "Tool.ZoomBtn" };
var itSameAsEn = itMap.Where(kv => kv.Value == enMap[kv.Key] && !allowedSameInIt.Contains(kv.Key))
                      .Select(kv => kv.Key).ToList();
Check("No it/Resources.resw value equals English unless whitelisted name/symbol (Glow.Aurora, Tool.ZoomBtn)",
      itSameAsEn.Count == 0,
      itSameAsEn.Count == 0 ? "0 unexempt identical values" : "identical: " + string.Join(", ", itSameAsEn));

// ---------------------------------------------------------------------------
// 4b. Owner Turkish wording decisions (2026-11-10) and dash consistency
// ---------------------------------------------------------------------------
var expectedOwnerTr = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["Settings.RadialDial.Desc"] = "Kalem satırını Concepts tarzı bir kadranla değiştirin: kenarda on araç yuvası, yaylarda boyut / opaklık / düzgünlük, ortada renk. Açmak için tuvale — veya kadran düğmesine — basılı tutun.",
    ["Wheel.Cmd.Redo"] = "İleri al",
    ["Wheel.Mouse.Grab"] = "Tut — kaydırmak için sürükleyin",
    ["Wheel.Mouse.Select"] = "Seç — kementle seçmek için sürükleyin",
    ["Wheel.Mouse.Move"] = "Taşı — çizgileri sürükleyin",
    ["Wheel.Sel.Square"] = "Dikdörtgen kement",
    ["Wheel.Erase.Nudge"] = "İt",
    ["Wheel.Erase.Slice"] = "Böl",
    ["Wheel.Erase.Object"] = "Tam çizgi",
    ["Picker.MixTip"] = "Seçeceğiniz sonraki rengi, geçerli renkle boya gibi karıştırın"
};

var ownerMismatches = expectedOwnerTr
    .Where(kv => !trMap.TryGetValue(kv.Key, out var actual) || actual != kv.Value)
    .Select(kv => $"{kv.Key} (expected: \"{kv.Value}\", got: \"{trMap.GetValueOrDefault(kv.Key)}\")")
    .ToList();

Check("[tr] 10 owner wording decisions (2026-11-10) are pinned exactly",
      ownerMismatches.Count == 0,
      ownerMismatches.Count == 0 ? "all 10 owner decisions match" : "mismatches: " + string.Join("; ", ownerMismatches));

var dashKeys = new[] { "Wheel.Mouse.Grab", "Wheel.Mouse.Select", "Wheel.Mouse.Move", "Wheel.Chip.Tip" };
var dashChars = dashKeys.Select(k => (Key: k, Dash: trMap.TryGetValue(k, out var v) ? v.FirstOrDefault(c => char.GetUnicodeCategory(c) == UnicodeCategory.DashPunctuation) : '\0')).ToList();
bool dashOk = dashChars.All(d => d.Dash != '\0') && dashChars.Select(d => d.Dash).Distinct().Count() == 1;

Check("[tr] Wheel.Mouse.Grab / Select / Move and Wheel.Chip.Tip all use the same dash character",
      dashOk,
      dashOk
          ? $"all 4 keys use dash U+{(int)dashChars[0].Dash:X4} ('{dashChars[0].Dash}')"
          : "dash mismatch: " + string.Join(", ", dashChars.Select(d => $"{d.Key}=U+{(int)d.Dash:X4}")));

// Verify that Loc's internal _tables dictionary loaded the exact same key counts
var tablesField = typeof(Loc).GetField("_tables", BindingFlags.NonPublic | BindingFlags.Static);
var internalTables = tablesField?.GetValue(null) as Dictionary<string, Dictionary<string, string>>;
Check("Loc._tables loaded en-US (148), tr (148), and it (148)",
      internalTables != null &&
      internalTables.TryGetValue("en-US", out var tEn) && tEn.Count == 148 &&
      internalTables.TryGetValue("tr", out var tTr) && tTr.Count == 148 &&
      internalTables.TryGetValue("it", out var tIt) && tIt.Count == 148,
      internalTables != null
          ? $"en-US={internalTables["en-US"].Count}, tr={internalTables["tr"].Count}, it={internalTables["it"].Count}"
          : "_tables not found");

// ---------------------------------------------------------------------------
// 5. Format placeholders ({0}, {1}, ...) match across all languages
// ---------------------------------------------------------------------------
var placeholderRegex = new Regex(@"\{(\d+)(?:[,:][^}]*)?\}", RegexOptions.Compiled);

static (bool ValidBraces, List<int> Indices) ParsePlaceholders(string text, Regex rx)
{
    // Strip escaped {{ and }} before checking for stray braces
    string stripped = text.Replace("{{", "").Replace("}}", "");
    var matches = rx.Matches(stripped);
    string withoutValid = rx.Replace(stripped, "");
    bool validBraces = !withoutValid.Contains('{') && !withoutValid.Contains('}');
    var indices = matches.Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
                         .Distinct()
                         .OrderBy(x => x)
                         .ToList();
    return (validBraces, indices);
}

int malformedBraceCount = 0;
int nonContiguousCount = 0;
int mismatchCount = 0;
var parameterizedKeys = new List<(string Key, int ArgCount)>();

foreach (var key in allKeys)
{
    var (enValid, enIdx) = ParsePlaceholders(enMap[key], placeholderRegex);
    if (!enValid) malformedBraceCount++;
    bool contiguous = enIdx.SequenceEqual(Enumerable.Range(0, enIdx.Count));
    if (!contiguous) nonContiguousCount++;

    if (enIdx.Count > 0) parameterizedKeys.Add((key, enIdx.Count));

    foreach (var (tag, _) in Loc.Languages)
    {
        Loc.SetLanguage(tag);
        string resolved = Loc.T(key);
        var (langValid, langIdx) = ParsePlaceholders(resolved, placeholderRegex);
        if (!langValid) malformedBraceCount++;
        if (!enIdx.SequenceEqual(langIdx))
        {
            mismatchCount++;
            Check($"Placeholder match for '{key}' in [{tag}]", false,
                  $"en-US=[{string.Join(",", enIdx)}], {tag}=[{string.Join(",", langIdx)}]");
        }

        if (rawMapByLang[tag].TryGetValue(key, out string? rawVal))
        {
            var (rawValid, rawIdx) = ParsePlaceholders(rawVal, placeholderRegex);
            if (!rawValid) malformedBraceCount++;
            if (!enIdx.SequenceEqual(rawIdx))
            {
                mismatchCount++;
                Check($"Raw .resw placeholder match for '{key}' in [{tag}]", false,
                      $"en-US=[{string.Join(",", enIdx)}], {tag}=[{string.Join(",", rawIdx)}]");
            }
        }
    }
}

Check("All strings across all languages have balanced braces",
      malformedBraceCount == 0,
      $"malformedBraceCount={malformedBraceCount}");
Check("All parameterized keys use contiguous 0-based placeholder indices (0..N-1)",
      nonContiguousCount == 0 && parameterizedKeys.Count == 8,
      $"nonContiguous={nonContiguousCount}, parameterizedKeys={parameterizedKeys.Count}");
Check("Format placeholders ({0}, {1}, ...) match between en-US, tr, and it for all 148 keys",
      mismatchCount == 0,
      $"checked {allKeys.Count} keys across {Loc.Languages.Length} languages");

// Exercise Loc.T(key, params object?[] args) for every parameterized key in every language
foreach (var (tag, _) in Loc.Languages)
{
    Loc.SetLanguage(tag);
    foreach (var (key, argCount) in parameterizedKeys)
    {
        object?[] fmtArgs = Enumerable.Range(0, argCount).Select(i => (object?)$"VAL_{i}").ToArray();
        string formatted = Loc.T(key, fmtArgs);
        bool allPresent = Enumerable.Range(0, argCount).All(i => formatted.Contains($"VAL_{i}", StringComparison.Ordinal));
        bool noRawPlaceholders = !formatted.Contains("{0}", StringComparison.Ordinal);
        Check($"[{tag}] Loc.T(\"{key}\", {argCount} args) formats all placeholders cleanly",
              allPresent && noRawPlaceholders,
              $"result=\"{formatted}\"");
    }

    // Passing too few args to Loc.T(key, fmtArgs) catches FormatException and returns unformatted T(key)
    string unformatted = Loc.T("Status.NotebookFontSet");
    string onFormatError = Loc.T("Status.NotebookFontSet", "OnlyOneArg");
    Check($"[{tag}] Loc.T(\"Status.NotebookFontSet\", tooFewArgs) catches FormatException and returns T(key)",
          onFormatError == unformatted,
          $"got=\"{onFormatError}\"");
}

// ---------------------------------------------------------------------------
// 6. Fallback behaviour (unknown keys, missing translations, empty values, tags)
// ---------------------------------------------------------------------------
foreach (var (tag, _) in Loc.Languages)
{
    Loc.SetLanguage(tag);
    const string unknownKey = "NonExistent.Key.For.Proof";
    Check($"[{tag}] Unknown key '{unknownKey}' falls back to the key itself",
          Loc.T(unknownKey) == unknownKey,
          $"got=\"{Loc.T(unknownKey)}\"");

    const string unknownFmtKey = "NonExistent.Format.{0}.{1}";
    Check($"[{tag}] Unknown format key '{unknownFmtKey}' formats via fallback to key",
          Loc.T(unknownFmtKey, "A", 42) == "NonExistent.Format.A.42",
          $"got=\"{Loc.T(unknownFmtKey, "A", 42)}\"");
}

// Missing key in active language falls back to English (_fallback)
if (internalTables != null)
{
    Loc.SetLanguage("tr");
    try
    {
        internalTables["en-US"]["Fallback.Proof.MissingKey"] = "Fallback en-US Text";
        Check("[tr] Key present in en-US but absent in active language falls back to en-US value",
              Loc.T("Fallback.Proof.MissingKey") == "Fallback en-US Text",
              $"got=\"{Loc.T("Fallback.Proof.MissingKey")}\"");

        Loc.SetLanguage("it");
        Check("[it] Key present in en-US but absent in active language falls back to en-US value",
              Loc.T("Fallback.Proof.MissingKey") == "Fallback en-US Text",
              $"got=\"{Loc.T("Fallback.Proof.MissingKey")}\"");
    }
    finally
    {
        internalTables["en-US"].Remove("Fallback.Proof.MissingKey");
    }
}

// Verify that previously missing keys resolve to their respective translations in tr and it
Loc.SetLanguage("tr");
Check("[tr] Translated key 'Theme.Page' resolves to Turkish value",
      Loc.T("Theme.Page") == trMap["Theme.Page"] && Loc.T("Theme.Page") != enMap["Theme.Page"],
      $"got=\"{Loc.T("Theme.Page")}\"");
Check("[tr] Translated key 'Wheel.Cmd.Undo' resolves to 'Geri al'",
      Loc.T("Wheel.Cmd.Undo") == "Geri al",
      $"got=\"{Loc.T("Wheel.Cmd.Undo")}\"");
Check("[tr] Translated key 'Wheel.Cmd.Redo' resolves to 'İleri al'",
      Loc.T("Wheel.Cmd.Redo") == "İleri al",
      $"got=\"{Loc.T("Wheel.Cmd.Redo")}\"");

Loc.SetLanguage("it");
Check("[it] Translated key 'Theme.Page' resolves to Italian value",
      Loc.T("Theme.Page") == itMap["Theme.Page"] && Loc.T("Theme.Page") != enMap["Theme.Page"],
      $"got=\"{Loc.T("Theme.Page")}\"");
Check("[it] Translated key 'Wheel.Cmd.Undo' resolves to 'Annulla'",
      Loc.T("Wheel.Cmd.Undo") == "Annulla",
      $"got=\"{Loc.T("Wheel.Cmd.Undo")}\"");

// Empty value in _active falls back to _fallback (en-US), and empty in both falls back to key
if (internalTables != null)
{
    Loc.SetLanguage("tr");
    string origTrDone = internalTables["tr"]["Common.Done"];
    string origEnDone = internalTables["en-US"]["Common.Done"];
    try
    {
        internalTables["tr"]["Common.Done"] = "";
        Check("When active language has empty string for a key, Loc.T falls back to en-US",
              Loc.T("Common.Done") == "Done",
              $"got=\"{Loc.T("Common.Done")}\"");

        internalTables["en-US"]["Common.Done"] = "";
        Check("When both active and fallback have empty string for a key, Loc.T falls back to key name",
              Loc.T("Common.Done") == "Common.Done",
              $"got=\"{Loc.T("Common.Done")}\"");
    }
    finally
    {
        internalTables["tr"]["Common.Done"] = origTrDone;
        internalTables["en-US"]["Common.Done"] = origEnDone;
    }
}

// Case-insensitive tag resolution
Loc.SetLanguage("TR");
Check("Loc.SetLanguage(\"TR\") resolves case-insensitively to canonical \"tr\"",
      Loc.Current == "tr" && Loc.T("Common.Done") == "Bitti",
      $"Current=\"{Loc.Current}\", Done=\"{Loc.T("Common.Done")}\"");

Loc.SetLanguage("EN-us");
Check("Loc.SetLanguage(\"EN-us\") resolves case-insensitively to canonical \"en-US\"",
      Loc.Current == "en-US" && Loc.T("Common.Done") == "Done",
      $"Current=\"{Loc.Current}\", Done=\"{Loc.T("Common.Done")}\"");

Loc.SetLanguage("IT");
Check("Loc.SetLanguage(\"IT\") resolves case-insensitively to canonical \"it\"",
      Loc.Current == "it" && Loc.T("Common.Done") == "Fatto",
      $"Current=\"{Loc.Current}\", Done=\"{Loc.T("Common.Done")}\"");

// Empty/null/unknown language tag resolution under controlled CurrentUICulture
var savedUiCulture = CultureInfo.CurrentUICulture;
try
{
    CultureInfo.CurrentUICulture = new CultureInfo("fr-FR");
    Loc.SetLanguage("");
    Check("Loc.SetLanguage(\"\") with unsupported UI culture (fr-FR) falls back to \"en-US\"",
          Loc.Current == "en-US" && Loc.T("Common.Done") == "Done",
          $"Current=\"{Loc.Current}\"");

    Loc.SetLanguage(null);
    Check("Loc.SetLanguage(null) with unsupported UI culture (fr-FR) falls back to \"en-US\"",
          Loc.Current == "en-US",
          $"Current=\"{Loc.Current}\"");

    Loc.SetLanguage("de-DE");
    Check("Loc.SetLanguage(\"de-DE\") with unsupported UI culture (fr-FR) falls back to \"en-US\"",
          Loc.Current == "en-US",
          $"Current=\"{Loc.Current}\"");

    CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
    Loc.SetLanguage("");
    Check("Loc.SetLanguage(\"\") with Turkish UI culture (tr-TR) follows Windows to \"tr\"",
          Loc.Current == "tr" && Loc.T("Common.Done") == "Bitti",
          $"Current=\"{Loc.Current}\"");

    // SUSPECT: Loc.Resolve only checks exact tag match against Loc.Languages ("en-US", "tr", "it")
    // before falling back to CurrentUICulture.TwoLetterISOLanguageName. Passing a regional tag like
    // "tr-TR" or "it-IT" when CurrentUICulture is en-US ignores the argument's prefix and returns "en-US";
    // conversely, passing an unknown tag like "fr-FR" when CurrentUICulture is tr-TR returns "tr".
    CultureInfo.CurrentUICulture = new CultureInfo("en-US");
    Loc.SetLanguage("tr-TR");
    Check("SUSPECT: Loc.SetLanguage(\"tr-TR\") under en-US UI culture ignores regional prefix and resolves to \"en-US\"",
          Loc.Current == "en-US",
          $"Current=\"{Loc.Current}\"");

    CultureInfo.CurrentUICulture = new CultureInfo("tr-TR");
    Loc.SetLanguage("fr-FR");
    Check("SUSPECT: Loc.SetLanguage(\"fr-FR\") under tr-TR UI culture falls back to UI culture \"tr\" instead of \"en-US\"",
          Loc.Current == "tr",
          $"Current=\"{Loc.Current}\"");
}
finally
{
    CultureInfo.CurrentUICulture = savedUiCulture;
    Loc.SetLanguage("en-US");
}

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
