using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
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

Check("Union of all .resw keys is 213 keys",
      allKeys.Count == 213,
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
Check("tr/Resources.resw and it/Resources.resw contain the exact same 213 keys",
      trMap.Count == 213 && itMap.Count == 213 && trOnlyVsIt.Count == 0 && itOnlyVsTr.Count == 0,
      $"tr={trMap.Count}, it={itMap.Count}, trOnly={trOnlyVsIt.Count}, itOnly={itOnlyVsTr.Count}");

var missingInTr = enMap.Keys.Where(k => !trMap.ContainsKey(k)).ToList();
var missingInIt = enMap.Keys.Where(k => !itMap.ContainsKey(k)).ToList();
Check("All 213 en-US keys are present in tr/Resources.resw (0 missing)",
      enMap.Count == 213 && trMap.Count == 213 && missingInTr.Count == 0,
      $"en-US={enMap.Count}, tr={trMap.Count}, missing={missingInTr.Count}");
Check("All 213 en-US keys are present in it/Resources.resw (0 missing)",
      enMap.Count == 213 && itMap.Count == 213 && missingInIt.Count == 0,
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

// Names and symbols exempt from English identity check:
// Glow.Aurora: proper name of atmospheric glow effect (universal)
// Tool.ZoomBtn: "Zoom" is standard technical loanword in Italian
// Wheel.Auto: "auto" is standard compact label in Italian UI (matches dial 70.4 DIP top quadrant)
var allowedSameInIt = new HashSet<string>(StringComparer.Ordinal) { "Glow.Aurora", "Tool.ZoomBtn", "Wheel.Auto" };
var itSameAsEn = itMap.Where(kv => kv.Value == enMap[kv.Key] && !allowedSameInIt.Contains(kv.Key))
                      .Select(kv => kv.Key).ToList();
Check("No it/Resources.resw value equals English unless whitelisted name/symbol (Glow.Aurora, Tool.ZoomBtn, Wheel.Auto)",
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

// ---------------------------------------------------------------------------
// 4c. Italian review wording decisions (2026-11-11)
// ---------------------------------------------------------------------------
var expectedOwnerIt = new Dictionary<string, string>(StringComparer.Ordinal)
{
    ["Wheel.Cmd.Redo"] = "Ripristina",
    ["Wheel.Auto"] = "auto",
    ["Wheel.Erase.Nudge"] = "Spingi",
    ["Wheel.Erase.Slice"] = "Dividi",
    ["Wheel.Mouse.Select"] = "Seleziona - trascina con il lazo"
};

var itOwnerMismatches = expectedOwnerIt
    .Where(kv => !itMap.TryGetValue(kv.Key, out var actual) || actual != kv.Value)
    .Select(kv => $"{kv.Key} (expected: \"{kv.Value}\", got: \"{itMap.GetValueOrDefault(kv.Key)}\")")
    .ToList();

Check("[it] 5 Italian review wording decisions (2026-11-11) are pinned exactly",
      itOwnerMismatches.Count == 0,
      itOwnerMismatches.Count == 0 ? "all 5 Italian decisions match" : "mismatches: " + string.Join("; ", itOwnerMismatches));

// ---------------------------------------------------------------------------
// 4d. Pinned SHA-256 hashes over ordered key=value entries (all strings pinned)
// ---------------------------------------------------------------------------
var expectedListHashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
{
    ["en-US"] = "8419b4014bd520c76a269566a32ab2c3c0f919c1f74114162a90b9b39328853a",
    ["tr"] = "caf88f80a4989e165190dd8009d8baf64bc50f183b1cbfbfa26421e3acc6a094",
    ["it"] = "5760d4d32aeb201aac529de408174b8456e35a4a95dcbb897fa437048cab8657"
};

static Dictionary<string, string> ParseBaseline(string text) =>
    text.Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries)
        .Select(line => line.Split('=', 2))
        .Where(parts => parts.Length == 2)
        .ToDictionary(parts => parts[0], parts => parts[1], StringComparer.Ordinal);

var baselineByLang = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase)
{
    ["en-US"] = ParseBaseline(BaselineEn),
    ["tr"] = ParseBaseline(BaselineTr),
    ["it"] = ParseBaseline(BaselineIt)
};

foreach (var (tag, _) in Loc.Languages)
{
    var entries = rawEntriesByLang[tag];
    string payload = string.Join("\n", entries.Select(e => $"{e.Key}={e.Value}"));
    string actualSha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    string expectedSha = expectedListHashes[tag];
    bool match = actualSha == expectedSha;
    string detail = $"sha256={actualSha}";
    if (!match)
    {
        string? firstDiff = null;
        if (baselineByLang.TryGetValue(tag, out var baseline))
        {
            foreach (var (k, v) in entries)
            {
                if (!baseline.TryGetValue(k, out var expVal) || expVal != v)
                {
                    firstDiff = k;
                    break;
                }
            }
        }
        detail = $"expected={expectedSha}, got={actualSha}{(firstDiff != null ? $", first differing key: {firstDiff}" : "")}";
    }
    Check($"[{tag}] All {entries.Count} strings match pinned SHA-256 baseline ({expectedSha[..8]}...)", match, detail);
}

// Verify that Loc's internal _tables dictionary loaded the exact same key counts
var tablesField = typeof(Loc).GetField("_tables", BindingFlags.NonPublic | BindingFlags.Static);
var internalTables = tablesField?.GetValue(null) as Dictionary<string, Dictionary<string, string>>;
Check("Loc._tables loaded en-US (213), tr (213), and it (213)",
      internalTables != null &&
      internalTables.TryGetValue("en-US", out var tEn) && tEn.Count == 213 &&
      internalTables.TryGetValue("tr", out var tTr) && tTr.Count == 213 &&
      internalTables.TryGetValue("it", out var tIt) && tIt.Count == 213,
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

static List<int> ParsePlaceholderSequence(string text, Regex rx)
{
    string stripped = text.Replace("{{", "").Replace("}}", "");
    return rx.Matches(stripped)
             .Select(m => int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture))
             .ToList();
}

// Exact placeholder appearance sequence per language for keys with two or more placeholders.
// Pinning the sequence allows legitimate grammatical reorderings while catching unintended index swaps.
var expectedPlaceholderSequence = new Dictionary<string, Dictionary<string, int[]>>(StringComparer.Ordinal)
{
    ["Status.NotebookFontSet"] = new(StringComparer.OrdinalIgnoreCase)
    {
        ["en-US"] = new[] { 0, 1, 2 },
        ["tr"] = new[] { 0, 1, 2 },
        ["it"] = new[] { 0, 1, 2 }
    }
};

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
      nonContiguousCount == 0 && parameterizedKeys.Count == 15,
      $"nonContiguous={nonContiguousCount}, parameterizedKeys={parameterizedKeys.Count}");
Check("Format placeholders ({0}, {1}, ...) match between en-US, tr, and it for all 213 keys",
      mismatchCount == 0,
      $"checked {allKeys.Count} keys across {Loc.Languages.Length} languages");

int sequenceMismatchCount = 0;
var sequenceMismatchDetails = new List<string>();

foreach (var (key, langMap) in expectedPlaceholderSequence)
{
    foreach (var (tag, _) in Loc.Languages)
    {
        Loc.SetLanguage(tag);
        string resolved = Loc.T(key);
        var seq = ParsePlaceholderSequence(resolved, placeholderRegex);
        if (langMap.TryGetValue(tag, out var expSeq) && !seq.SequenceEqual(expSeq))
        {
            sequenceMismatchCount++;
            sequenceMismatchDetails.Add($"{key}[{tag}]: expected [{string.Join(",", expSeq)}], got [{string.Join(",", seq)}]");
        }

        if (rawMapByLang[tag].TryGetValue(key, out var rawVal))
        {
            var rawSeq = ParsePlaceholderSequence(rawVal, placeholderRegex);
            if (langMap.TryGetValue(tag, out var expRawSeq) && !rawSeq.SequenceEqual(expRawSeq))
            {
                sequenceMismatchCount++;
                sequenceMismatchDetails.Add($"Raw {key}[{tag}]: expected [{string.Join(",", expRawSeq)}], got [{string.Join(",", rawSeq)}]");
            }
        }
    }
}

Check("Placeholder sequence in order of appearance matches pinned sequence for keys with multiple placeholders",
      sequenceMismatchCount == 0,
      sequenceMismatchCount == 0
          ? $"checked {expectedPlaceholderSequence.Count} multi-placeholder key(s) across {Loc.Languages.Length} languages"
          : "sequence mismatches: " + string.Join("; ", sequenceMismatchDetails));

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
Check("[it] Translated key 'Wheel.Cmd.Redo' resolves to 'Ripristina'",
      Loc.T("Wheel.Cmd.Redo") == "Ripristina",
      $"got=\"{Loc.T("Wheel.Cmd.Redo")}\"");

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


// ---------------------------------------------------------------------------
// Baseline ordered key=value text (en-US, tr, it)
// ---------------------------------------------------------------------------
partial class Program
{
    private const string BaselineEn = """
Common.Done=Done
Settings.Title=Settings
Settings.Storage.Header=Notebook storage (universal sync)
Settings.Storage.Desc=Every version of the app reads and writes notebooks from this one folder, so they always stay in sync.
Settings.Storage.Change=Change folder…
Status.StorageUpdated=Storage folder updated — notebooks now sync from here.
Status.StorageOpenElsewhere=That storage folder is already open in another Quill window. Nothing was changed.
Status.TextFlushFailed=Some text on this page could not be saved. Everything else was saved.
Status.TextFlushStopped=Stopped: some text on this page could not be saved. Nothing on screen was changed.
Status.RecordContinuing=Continuing this page's recording…
Status.RecordAdded=Added {0} to this page's recording.
Status.RecordPartMissing=Part of this recording can't be found or opened, so it is skipped.
Status.RecordSavedParts=Saved as {0} files, because the parts could not be joined into one.
Status.RecordSavedGap=Audio saved, without a part that can't be found.
Dialog.TextFlushLeave.Title=Some text could not be saved
Dialog.TextFlushLeave.Body=One text box on this page could not be saved. If you leave now, what you typed in it since it was last saved will be gone. Stay to copy it first.
Dialog.TextFlushLeave.Stay=Stay on page
Dialog.TextFlushLeave.Leave=Leave anyway
Dialog.TextFlushClose.Title=Some text could not be saved
Dialog.TextFlushClose.Body=One text box on this page could not be saved. If you close Quill now, what you typed in it since it was last saved will be gone. Stay to copy it first.
Dialog.TextFlushClose.Stay=Stay in Quill
Dialog.TextFlushClose.Close=Close anyway
Settings.Font.Header=Default text font & size
Settings.Font.Font=Font
Settings.Font.Size=Size
Settings.Font.Desc=New text boxes start with this font and size.
Settings.Font.UseForNotebook=Use as default for the open notebook
Settings.Font.ClearOverride=Clear notebook override
Status.NoNotebookOpen=No notebook is open.
Status.NotebookFontSet=Text in “{0}” now defaults to {1} {2}.
Status.NotebookFontCleared=“{0}” follows the library-wide font again.
Settings.Startup.Header=Startup
Settings.Startup.Maximised=Start maximised
Settings.Startup.ShowPicker=Show the notebook picker at startup
Settings.Startup.PickerDesc=The picker opens over your last page — press Esc to skip it.
Settings.TouchMode=Touch screen mode (larger buttons)
Settings.Liquid=Liquid glass — panel transparency
Settings.Glow.Header=Glow animation
Settings.Glow.Desc=Breathe and Heartbeat pulse in place; Circulate, Comet and Chase travel the panel rims; Aurora drifts through nearby hues; Shimmer sweeps once every few seconds; Ember flickers like a coal.
Glow.Off=Off
Glow.Breathe=Breathe
Glow.Circulate=Circulate
Glow.Comet=Comet
Glow.Aurora=Aurora
Glow.Shimmer=Shimmer
Glow.Ember=Ember
Glow.Chase=Chase
Glow.Heartbeat=Heartbeat
Settings.Keys.Header=Keyboard shortcuts
Settings.Keys.Desc=Esc, Delete and F1 are the same in every layout. Anything a layout cannot bind is listed on the F1 sheet.
KeyPreset.Quill=Quill default
KeyPreset.OneNote=OneNote-like
KeyPreset.Photoshop=Photoshop-like
Status.KeyPresetActive={0} shortcuts are active — press F1 for the full list.
Settings.Theme.Header=Theme
Theme.Light=Light
Theme.Dark=Dark
Theme.System=Follow Windows
Theme.Page=Follow page background
Settings.Theme.PageDesc=The page you are on decides the whole app's look: a dark or Blueprint page puts Quill in dark mode, a white or Lightweight page in light mode.
Settings.Oled=True black dark theme (OLED)
Settings.Autosave=Autosave delay (seconds after you stop editing)
Settings.PenRepair.Dots=Pen repair — ignore stray dots
Settings.PenRepair.DotsDesc=Drops the tiny dot a bouncy pen tip leaves right where a stroke just ended. Deliberate dots (like dotting an i) still register.
Settings.PenRepair.Bridge=Pen repair — bridge lost contact
Settings.PenRepair.BridgeDesc=Continues the same stroke when the pen momentarily loses contact mid-line.
Settings.RadialDial.Header=Radial tool dial
Settings.RadialDial.Desc=Swap the pen row for a Concepts-style dial: ten tool slots on the rim, size / opacity / smoothness on the arcs, colour in the middle. Press and hold the canvas — or the dial chip — to summon it.
Wheel.Chip.Tip=Tool dial - press and hold, then flick to a slot
Wheel.Auto=auto
Wheel.Assign.Header=What sits in slot {0}?
Wheel.Assign.Empty=Leave this slot empty
Wheel.Tool.Eraser=Eraser
Wheel.Tool.Select=Lasso select
Wheel.Tool.Text=Text
Wheel.Tool.FreeSpace=Insert free space
Wheel.Tool.Eyedropper=Eyedropper
Wheel.Tool.Ruler=Ruler
Wheel.Tool.Mix=Mix
Wheel.Cmd.Undo=Undo
Wheel.Cmd.Redo=Redo
Wheel.Cmd.MouseMode=Mouse mode
Wheel.Mouse.Auto=Normal mouse
Wheel.Mouse.Grab=Grab - drag to pan
Wheel.Mouse.Select=Select - drag to lasso
Wheel.Mouse.Move=Move - drag strokes
Settings.MotionBlur.Header=Motion blur
Settings.MotionBlur.Desc=Softens the page while it pans or zooms fast, sharpening the instant it stops.
Settings.CommentPins.Header=Always show comment pins
Settings.CommentPins.Desc=Off: pins only appear while the Comment tool is active.
Settings.Toolbar.Header=Toolbar buttons
Settings.Toolbar.Desc=Switch off what you don't use — the top bar stops overflowing.
Tool.ToolSpace=Free space
Tool.TouchDrawToggle=Touch draw (pen mode)
Tool.ToolComment=Comments
Tool.ShapeBtn=Shapes & tables (pen mode)
Tool.MouseModeBtn=Mouse mode (pen mode)
Tool.BtnHistory=History & replay
Tool.VoiceBtn=Voice — recording & dictation
Tool.BtnAi=AI assistant
Tool.ZoomBtn=Zoom
Tool.PageSettingsBtn=Page background & grid
Tool.ExportBtn=Export
Tool.BtnCalc=Calculator
Settings.PenDock.Header=Pen toolbar docked to
PenDock.Bottom=Bottom
PenDock.Top=Top
PenDock.Left=Left
PenDock.Right=Right
Settings.Ai.Header=AI assistant
Settings.Ai.Desc=Summaries, action items, smart tags, questions and a writing assistant over the open page. Your API key is stored in the Windows Credential Locker, never in your notes file.
Settings.Ai.Provider=Provider
Settings.Ai.ProviderNone=None
Settings.Ai.Model=Model (blank = default)
Settings.Ai.Endpoint=Local server URL (OpenAI-compatible, e.g. Ollama / LM Studio)
Settings.Ai.Key=API key
Settings.Ai.SaveKey=Save key
Settings.Ai.KeyLocal=Local servers usually need no key.
Settings.Ai.KeySaved=A key is saved for {0}.
Settings.Ai.KeyMissing=No key saved for {0} yet.
Status.AiPickProvider=Pick a provider first.
Status.AiKeySaved=API key saved securely.
Settings.Accent.Header=Accent colour
Settings.Accent.Desc=Used for the glows, highlights, buttons and selection colours.
Settings.Accent.ClayDefault=Clay (default)
Settings.Accent.Custom=Custom colour (RGB)
Settings.Accent.Mine=My colours
Settings.Accent.SwatchTip={0} — tap to use, right-click to remove
Settings.Accent.AddTip=Save the current accent colour as one of my colours
Settings.AccentFollow.Header=Accent colour follows
AccentFollow.Manual=My chosen colour
AccentFollow.Pen=The active pen's colour
AccentFollow.Notebook=The open notebook's colour
Settings.Import.Header=Recover / import notebooks
Settings.Import.Recover=Recover my old notebooks (previous location)
Settings.Import.FromFile=Import notebooks from a file…
Settings.Import.Desc=Importing only adds notebooks you don't already have — it never overwrites or deletes your current notes.
Settings.Language.Header=Language
Settings.Language.System=Follow Windows
Settings.Language.Desc=Applies straight away. Anything not yet translated stays in English.
Status.LanguageChanged=Quill is now in {0}.
Wheel.Tool.Fill=Fill
Wheel.Tool.Pen=Pen
Wheel.Sel.Freeform=Freeform lasso
Wheel.Sel.Square=Square lasso
Wheel.Sel.Partial=Partial selection
Wheel.Sel.Complete=Complete selection
Wheel.Sel.Layer=Active layer
Wheel.Erase.Nudge=Nudge
Wheel.Erase.Slice=Slice
Wheel.Erase.Hard=Hard mask
Wheel.Erase.Soft=Soft mask
Wheel.Erase.Object=Whole stroke
Wheel.Cmd.Comment=Comment pin
Wheel.Cmd.TouchDraw=Touch draw
Wheel.Cmd.Shape=Insert shape
Wheel.Cmd.Dictate=Dictation
Wheel.Cmd.Record=Record audio
Wheel.Cmd.History=Edit history
Wheel.Set.Size=Size
Wheel.Set.Opacity=Opacity
Wheel.Set.Smoothness=Smoothness
Picker.MixLabel=MIX
Picker.MixTip=Mix the next colour you pick into the current one, as paint
Settings.DialDrag.Header=Dial drag
Settings.DialDrag.Enable=Move dial by holding
Settings.DialDrag.Tip=Hold the rim or centre with one finger or left click to move the dial. The pen never drags it.
Settings.DialHold.Header=Hold time
Settings.DialHold.Desc=How long to hold before the dial lifts to move (200 to 1200 ms).
Pen.Charcoal=Charcoal
Pen.Airbrush=Airbrush
Pen.Marker1=Marker 1
Pen.Marker2=Marker 2
Pen.Marker3=Marker 3
Pen.SpeedPen=Speed Pen
Pen.FlowPen=Flow Pen
Pen.DipPen=Dip Pen
Pen.Dotted=Dotted
Pen.Dashed=Dashed
Pen.Pencil1=Pencil 1
Pen.Pencil2=Pencil 2
Pen.GraphiteStick=Graphite Stick
Pen.Chalk=Chalk
Pen.OilPastel=Oil Pastel
Pen.DryBrush=Dry Brush
Pen.Spatter=Spatter
Pen.Hatch=Hatch
Pen.Halftone=Halftone
PenGroup.Writing=Writing
PenGroup.Markers=Markers
PenGroup.Lines=Lines and patterns
PenGroup.Pencils=Pencils and chalk
PenGroup.Paint=Paint
Settings.PenQuality.Header=Pen texture quality
Settings.PenQuality.Desc=Fast keeps drawing smooth on busy pages; High adds finer grain.
PenQuality.Fast=Fast
PenQuality.Normal=Normal
PenQuality.High=High
Layers.Add=Add layer
Layers.Rename=Rename
Layers.Delete=Delete
Layers.Caption=New marks go on the highlighted layer. Oil paint always sits below the layers, and text boxes always sit above the drawing.
Layers.BaseStays=The first layer can't be deleted.
Layers.Drag.Tip=Drag to change the layer order
Layers.Choose.Tip=Draw on {0}
Layers.NameBox=Layer name
Layers.Opacity=Opacity
Layers.Visible={0} visible
Layers.HiddenMark=hidden
Layers.One=1 object
Layers.Many={0} objects
Layers.Added={0} added. New marks go on it.
Layers.Deleted={0} deleted with everything on it. Undo brings it back.
""";

    private const string BaselineTr = """
Common.Done=Bitti
Settings.Title=Ayarlar
Settings.Storage.Header=Defter deposu (evrensel eşitleme)
Settings.Storage.Desc=Uygulamanın her sürümü defterleri bu tek klasörden okur ve buraya yazar, böylece her zaman eşitlenmiş kalırlar.
Settings.Storage.Change=Klasörü değiştir…
Status.StorageUpdated=Depo klasörü güncellendi — defterler artık buradan eşitleniyor.
Status.StorageOpenElsewhere=Bu depo klasörü başka bir Quill penceresinde zaten açık. Hiçbir şey değiştirilmedi.
Status.TextFlushFailed=Bu sayfadaki bazı metinler kaydedilemedi. Diğer her şey kaydedildi.
Status.TextFlushStopped=Durduruldu: bu sayfadaki bazı metinler kaydedilemedi. Ekranda hiçbir şey değiştirilmedi.
Status.RecordContinuing=Bu sayfanın kaydına devam ediliyor…
Status.RecordAdded=Bu sayfanın kaydına {0} eklendi.
Status.RecordPartMissing=Bu kaydın bir bölümü bulunamıyor veya açılamıyor, bu yüzden atlanıyor.
Status.RecordSavedParts=Bölümler tek dosyada birleştirilemediği için {0} dosya olarak kaydedildi.
Status.RecordSavedGap=Ses kaydedildi, ancak bulunamayan bir bölüm eksik.
Dialog.TextFlushLeave.Title=Bazı metinler kaydedilemedi
Dialog.TextFlushLeave.Body=Bu sayfadaki bir metin kutusu kaydedilemedi. Şimdi ayrılırsanız, son kayıttan beri bu kutuya yazdıklarınız kaybolur. Önce kopyalamak için sayfada kalın.
Dialog.TextFlushLeave.Stay=Sayfada kal
Dialog.TextFlushLeave.Leave=Yine de ayrıl
Dialog.TextFlushClose.Title=Bazı metinler kaydedilemedi
Dialog.TextFlushClose.Body=Bu sayfadaki bir metin kutusu kaydedilemedi. Quill'i şimdi kapatırsanız, son kayıttan beri bu kutuya yazdıklarınız kaybolur. Önce kopyalamak için Quill'de kalın.
Dialog.TextFlushClose.Stay=Quill'de kal
Dialog.TextFlushClose.Close=Yine de kapat
Settings.Font.Header=Varsayılan metin yazı tipi ve boyutu
Settings.Font.Font=Yazı tipi
Settings.Font.Size=Boyut
Settings.Font.Desc=Yeni metin kutuları bu yazı tipi ve boyutuyla başlar.
Settings.Font.UseForNotebook=Açık defter için varsayılan yap
Settings.Font.ClearOverride=Defter geçersiz kılmasını temizle
Status.NoNotebookOpen=Açık defter yok.
Status.NotebookFontSet=“{0}” içindeki metin artık varsayılan olarak {1} {2}.
Status.NotebookFontCleared=“{0}” yeniden kitaplık genelindeki yazı tipini izliyor.
Settings.Startup.Header=Başlangıç
Settings.Startup.Maximised=Ekranı kaplayarak başlat
Settings.Startup.ShowPicker=Başlangıçta defter seçiciyi göster
Settings.Startup.PickerDesc=Seçici son sayfanızın üzerinde açılır — atlamak için Esc'e basın.
Settings.TouchMode=Dokunmatik ekran modu (daha büyük düğmeler)
Settings.Liquid=Sıvı cam — panel saydamlığı
Settings.Glow.Header=Parıltı animasyonu
Settings.Glow.Desc=Nefes ve Kalp Atışı yerinde nabız gibi atar; Dolaşım, Kuyruklu Yıldız ve Kovalama panel kenarlarında dolaşır; Auroa yakın renkler arasında süzülür; Işıltı birkaç saniyede bir geçer; Kor bir köz gibi titreşir.
Glow.Off=Kapalı
Glow.Breathe=Nefes
Glow.Circulate=Dolaşım
Glow.Comet=Kuyruklu Yıldız
Glow.Aurora=Aurora
Glow.Shimmer=Işıltı
Glow.Ember=Kor
Glow.Chase=Kovalama
Glow.Heartbeat=Kalp Atışı
Settings.Keys.Header=Klavye kısayolları
Settings.Keys.Desc=Esc, Delete ve F1 her düzende aynıdır. Bir düzenin bağlayamadığı her şey F1 sayfasında listelenir.
KeyPreset.Quill=Quill varsayılanı
KeyPreset.OneNote=OneNote benzeri
KeyPreset.Photoshop=Photoshop benzeri
Status.KeyPresetActive={0} kısayolları etkin — tam liste için F1'e basın.
Settings.Theme.Header=Tema
Theme.Light=Açık
Theme.Dark=Koyu
Theme.System=Windows'u izle
Theme.Page=Sayfa arka planını izle
Settings.Theme.PageDesc=Bulunduğunuz sayfa uygulamanın tüm görünümünü belirler: Koyu veya Blueprint bir sayfa Quill'i koyu moda, beyaz veya Lightweight bir sayfa açık moda geçirir.
Settings.Oled=Saf siyah koyu tema (OLED)
Settings.Autosave=Otomatik kaydetme gecikmesi (düzenlemeyi bıraktıktan sonra saniye)
Settings.PenRepair.Dots=Kalem onarımı — başıboş noktaları yok say
Settings.PenRepair.DotsDesc=Zıplayan bir kalem ucunun, bir çizgi biter bitmez bıraktığı küçük noktayı atar. Bilinçli noktalar (i'nin noktası gibi) yine algılanır.
Settings.PenRepair.Bridge=Kalem onarımı — kopan teması köprüle
Settings.PenRepair.BridgeDesc=Kalem çizgi ortasında anlık olarak temasını kaybettiğinde aynı çizgiyi sürdürür.
Settings.RadialDial.Header=Dairesel araç kadranı
Settings.RadialDial.Desc=Kalem satırını Concepts tarzı bir kadranla değiştirin: kenarda on araç yuvası, yaylarda boyut / opaklık / düzgünlük, ortada renk. Açmak için tuvale — veya kadran düğmesine — basılı tutun.
Wheel.Chip.Tip=Araç kadranı — basılı tutun, ardından bir yuvaya kaydırın
Wheel.Auto=otomatik
Wheel.Assign.Header={0}. yuvada ne yer alsın?
Wheel.Assign.Empty=Bu yuvayı boş bırak
Wheel.Tool.Eraser=Silgi
Wheel.Tool.Select=Kement seçimi
Wheel.Tool.Text=Metin
Wheel.Tool.FreeSpace=Boş alan ekle
Wheel.Tool.Eyedropper=Damlalık
Wheel.Tool.Ruler=Cetvel
Wheel.Tool.Mix=Karıştır
Wheel.Cmd.Undo=Geri al
Wheel.Cmd.Redo=İleri al
Wheel.Cmd.MouseMode=Fare modu
Wheel.Mouse.Auto=Normal fare
Wheel.Mouse.Grab=Tut — kaydırmak için sürükleyin
Wheel.Mouse.Select=Seç — kementle seçmek için sürükleyin
Wheel.Mouse.Move=Taşı — çizgileri sürükleyin
Settings.MotionBlur.Header=Hareket bulanıklığı
Settings.MotionBlur.Desc=Sayfa hızla kaydırılırken veya yakınlaştırılırken yumuşatır, durduğu an netleştirir.
Settings.CommentPins.Header=Yorum iğnelerini her zaman göster
Settings.CommentPins.Desc=Kapalı: iğneler yalnızca Yorum aracı etkinken görünür.
Settings.Toolbar.Header=Araç çubuğu düğmeleri
Settings.Toolbar.Desc=Kullanmadıklarınızı kapatın — üst çubuk taşmayı bırakır.
Tool.ToolSpace=Boş alan
Tool.TouchDrawToggle=Dokunmatik çizim (kalem modu)
Tool.ToolComment=Yorumlar
Tool.ShapeBtn=Şekiller ve tablolar (kalem modu)
Tool.MouseModeBtn=Fare modu (kalem modu)
Tool.BtnHistory=Geçmiş ve yeniden oynatma
Tool.VoiceBtn=Ses — kayıt ve dikte
Tool.BtnAi=Yapay zekâ asistanı
Tool.ZoomBtn=Yakınlaştırma
Tool.PageSettingsBtn=Sayfa arka planı ve ızgara
Tool.ExportBtn=Dışa aktar
Tool.BtnCalc=Hesap makinesi
Settings.PenDock.Header=Kalem araç çubuğu şuraya sabitli
PenDock.Bottom=Alt
PenDock.Top=Üst
PenDock.Left=Sol
PenDock.Right=Sağ
Settings.Ai.Header=Yapay zekâ asistanı
Settings.Ai.Desc=Açık sayfa üzerinde özetler, eylem maddeleri, akıllı etiketler, sorular ve bir yazma asistanı. API anahtarınız Windows Kimlik Bilgisi Kasası'nda saklanır, asla not dosyanızda değil.
Settings.Ai.Provider=Sağlayıcı
Settings.Ai.ProviderNone=Yok
Settings.Ai.Model=Model (boş = varsayılan)
Settings.Ai.Endpoint=Yerel sunucu adresi (OpenAI uyumlu, örn. Ollama / LM Studio)
Settings.Ai.Key=API anahtarı
Settings.Ai.SaveKey=Anahtarı kaydet
Settings.Ai.KeyLocal=Yerel sunucular genellikle anahtar gerektirmez.
Settings.Ai.KeySaved={0} için bir anahtar kayıtlı.
Settings.Ai.KeyMissing={0} için henüz anahtar kaydedilmedi.
Status.AiPickProvider=Önce bir sağlayıcı seçin.
Status.AiKeySaved=API anahtarı güvenle kaydedildi.
Settings.Accent.Header=Vurgu rengi
Settings.Accent.Desc=Parıltılar, vurgular, düğmeler ve seçim renkleri için kullanılır.
Settings.Accent.ClayDefault=Kil (varsayılan)
Settings.Accent.Custom=Özel renk (RGB)
Settings.Accent.Mine=Renklerim
Settings.Accent.SwatchTip={0} — kullanmak için dokunun, kaldırmak için sağ tıklayın
Settings.Accent.AddTip=Geçerli vurgu rengini renklerimden biri olarak kaydet
Settings.AccentFollow.Header=Vurgu rengi şunu izler
AccentFollow.Manual=Seçtiğim renk
AccentFollow.Pen=Etkin kalemin rengi
AccentFollow.Notebook=Açık defterin rengi
Settings.Import.Header=Defterleri kurtar / içe aktar
Settings.Import.Recover=Eski defterlerimi kurtar (önceki konum)
Settings.Import.FromFile=Bir dosyadan defter içe aktar…
Settings.Import.Desc=İçe aktarma yalnızca sizde olmayan defterleri ekler — mevcut notlarınızın üzerine asla yazmaz ve onları silmez.
Settings.Language.Header=Dil
Settings.Language.System=Windows'u izle
Settings.Language.Desc=Hemen uygulanır. Henüz çevrilmemiş her şey İngilizce kalır.
Status.LanguageChanged=Quill artık {0} dilinde.
Wheel.Tool.Fill=Doldur
Wheel.Tool.Pen=Kalem
Wheel.Sel.Freeform=Serbest kement
Wheel.Sel.Square=Dikdörtgen kement
Wheel.Sel.Partial=Kısmi seçim
Wheel.Sel.Complete=Tam seçim
Wheel.Sel.Layer=Etkin katman
Wheel.Erase.Nudge=İt
Wheel.Erase.Slice=Böl
Wheel.Erase.Hard=Sert maske
Wheel.Erase.Soft=Yumuşak maske
Wheel.Erase.Object=Tam çizgi
Wheel.Cmd.Comment=Yorum iğnesi
Wheel.Cmd.TouchDraw=Dokunarak çiz
Wheel.Cmd.Shape=Şekil ekle
Wheel.Cmd.Dictate=Dikte
Wheel.Cmd.Record=Ses kaydet
Wheel.Cmd.History=Düzenleme geçmişi
Wheel.Set.Size=Boyut
Wheel.Set.Opacity=Opaklık
Wheel.Set.Smoothness=Düzgünlük
Picker.MixLabel=KARIŞIM
Picker.MixTip=Seçeceğiniz sonraki rengi, geçerli renkle boya gibi karıştırın
Settings.DialDrag.Header=Kadran sürükleme
Settings.DialDrag.Enable=Basılı tutarak kadranı taşı
Settings.DialDrag.Tip=Kadranı taşımak için kenarına veya ortasına tek parmakla ya da sol tıkla basılı tutun. Kalem kadranı sürüklemez.
Settings.DialHold.Header=Basılı tutma süresi
Settings.DialHold.Desc=Kadranın taşınmak üzere kalkması için basılı tutulacak süre (200 ile 1200 ms arası).
Pen.Charcoal=Kömür
Pen.Airbrush=Püskürtme
Pen.Marker1=Markör 1
Pen.Marker2=Markör 2
Pen.Marker3=Markör 3
Pen.SpeedPen=Hız Kalemi
Pen.FlowPen=Akış Kalemi
Pen.DipPen=Divit
Pen.Dotted=Noktalı
Pen.Dashed=Kesikli
Pen.Pencil1=Kurşun Kalem 1
Pen.Pencil2=Kurşun Kalem 2
Pen.GraphiteStick=Grafit Çubuk
Pen.Chalk=Tebeşir
Pen.OilPastel=Yağlı Pastel
Pen.DryBrush=Kuru Fırça
Pen.Spatter=Sıçratma
Pen.Hatch=Tarama
Pen.Halftone=Yarım Ton
PenGroup.Writing=Yazı
PenGroup.Markers=Markörler
PenGroup.Lines=Çizgiler ve desenler
PenGroup.Pencils=Kurşun kalem ve tebeşir
PenGroup.Paint=Boya
Settings.PenQuality.Header=Kalem doku kalitesi
Settings.PenQuality.Desc=Hızlı, yoğun sayfalarda çizimi akıcı tutar; Yüksek daha ince doku ekler.
PenQuality.Fast=Hızlı
PenQuality.Normal=Dengeli
PenQuality.High=Yüksek
Layers.Add=Katman ekle
Layers.Rename=Yeniden adlandır
Layers.Delete=Sil
Layers.Caption=Yeni çizimler vurgulanan katmana eklenir. Yağlı boya her zaman katmanların altında, metin kutuları her zaman çizimin üstünde durur.
Layers.BaseStays=İlk katman silinemez.
Layers.Drag.Tip=Katman sırasını değiştirmek için sürükleyin
Layers.Choose.Tip={0} üzerine çiz
Layers.NameBox=Katman adı
Layers.Opacity=Opaklık
Layers.Visible={0} görünür
Layers.HiddenMark=gizli
Layers.One=1 nesne
Layers.Many={0} nesne
Layers.Added={0} eklendi. Yeni çizimler buraya eklenir.
Layers.Deleted={0}, üzerindeki her şeyle birlikte silindi. Geri al ile geri gelir.
""";

    private const string BaselineIt = """
Common.Done=Fatto
Settings.Title=Impostazioni
Settings.Storage.Header=Archivio taccuini (sincronizzazione universale)
Settings.Storage.Desc=Ogni versione dell'app legge e scrive i taccuini in questa unica cartella, così restano sempre sincronizzati.
Settings.Storage.Change=Cambia cartella…
Status.StorageUpdated=Cartella di archivio aggiornata — i taccuini si sincronizzano da qui.
Status.StorageOpenElsewhere=Questa cartella di archivio è già aperta in un'altra finestra di Quill. Non è stato modificato nulla.
Status.TextFlushFailed=Non è stato possibile salvare parte del testo in questa pagina. Tutto il resto è stato salvato.
Status.TextFlushStopped=Interrotto: non è stato possibile salvare parte del testo in questa pagina. Sullo schermo non è cambiato nulla.
Status.RecordContinuing=La registrazione di questa pagina continua…
Status.RecordAdded=Registrazione di questa pagina: aggiunti {0}.
Status.RecordPartMissing=Una parte di questa registrazione non si trova o non si apre, quindi viene saltata.
Status.RecordSavedParts=Salvata in {0} file, perché le parti non si potevano unire.
Status.RecordSavedGap=Audio salvato, senza una parte che non si trova.
Dialog.TextFlushLeave.Title=Non è stato possibile salvare parte del testo
Dialog.TextFlushLeave.Body=Non è stato possibile salvare una casella di testo in questa pagina. Se esci ora, quello che hai scritto nella casella dall'ultimo salvataggio andrà perso. Resta per copiarlo prima.
Dialog.TextFlushLeave.Stay=Resta nella pagina
Dialog.TextFlushLeave.Leave=Esci comunque
Dialog.TextFlushClose.Title=Non è stato possibile salvare parte del testo
Dialog.TextFlushClose.Body=Non è stato possibile salvare una casella di testo in questa pagina. Se chiudi Quill ora, quello che hai scritto nella casella dall'ultimo salvataggio andrà perso. Resta per copiarlo prima.
Dialog.TextFlushClose.Stay=Resta in Quill
Dialog.TextFlushClose.Close=Chiudi comunque
Settings.Font.Header=Carattere e dimensione predefiniti
Settings.Font.Font=Carattere
Settings.Font.Size=Dimensione
Settings.Font.Desc=Le nuove caselle di testo partono con questo carattere e dimensione.
Settings.Font.UseForNotebook=Usa come predefinito per il taccuino aperto
Settings.Font.ClearOverride=Rimuovi l'override del taccuino
Status.NoNotebookOpen=Nessun taccuino aperto.
Status.NotebookFontSet=Il testo in “{0}” usa ora {1} {2} come predefinito.
Status.NotebookFontCleared=“{0}” segue di nuovo il carattere della libreria.
Settings.Startup.Header=Avvio
Settings.Startup.Maximised=Avvia a schermo massimizzato
Settings.Startup.ShowPicker=Mostra il selettore di taccuini all'avvio
Settings.Startup.PickerDesc=Il selettore si apre sopra l'ultima pagina — premi Esc per saltarlo.
Settings.TouchMode=Modalità touch (pulsanti più grandi)
Settings.Liquid=Vetro liquido — trasparenza dei pannelli
Settings.Glow.Header=Animazione del bagliore
Settings.Glow.Desc=Respiro e Battito pulsano sul posto; Circolo, Cometa e Inseguimento percorrono i bordi dei pannelli; Aurora scorre tra tinte vicine; Scintillio passa ogni pochi secondi; Brace tremola come un carbone.
Glow.Off=Disattivato
Glow.Breathe=Respiro
Glow.Circulate=Circolo
Glow.Comet=Cometa
Glow.Aurora=Aurora
Glow.Shimmer=Scintillio
Glow.Ember=Brace
Glow.Chase=Inseguimento
Glow.Heartbeat=Battito
Settings.Keys.Header=Scorciatoie da tastiera
Settings.Keys.Desc=Esc, Canc e F1 sono uguali in ogni layout. Ciò che un layout non può assegnare è elencato nella scheda F1.
KeyPreset.Quill=Predefinito Quill
KeyPreset.OneNote=Stile OneNote
KeyPreset.Photoshop=Stile Photoshop
Status.KeyPresetActive=Le scorciatoie {0} sono attive — premi F1 per l'elenco completo.
Settings.Theme.Header=Tema
Theme.Light=Chiaro
Theme.Dark=Scuro
Theme.System=Segui Windows
Theme.Page=Segui sfondo pagina
Settings.Theme.PageDesc=La pagina aperta decide l'aspetto dell'intera app: una pagina scura o Blueprint imposta Quill in modalità scura, una bianca o Lightweight in modalità chiara.
Settings.Oled=Tema scuro nero puro (OLED)
Settings.Autosave=Ritardo di salvataggio automatico (secondi dopo la fine della modifica)
Settings.PenRepair.Dots=Correzione penna — ignora i punti accidentali
Settings.PenRepair.DotsDesc=Elimina il puntino che una punta ballerina lascia proprio dove un tratto è appena finito. I punti voluti (come quello della i) restano.
Settings.PenRepair.Bridge=Correzione penna — ricongiungi il contatto perso
Settings.PenRepair.BridgeDesc=Prosegue lo stesso tratto quando la penna perde contatto per un istante.
Settings.RadialDial.Header=Quadrante strumenti radiale
Settings.RadialDial.Desc=Sostituisci la riga delle penne con un quadrante stile Concepts: dieci slot strumenti sul bordo, dimensione / opacità / fluidità sugli archi, colore al centro. Tieni premuta l'area di disegno — o il pulsante del quadrante — per richiamarlo.
Wheel.Chip.Tip=Quadrante strumenti — tieni premuto e scorri su uno slot
Wheel.Auto=auto
Wheel.Assign.Header=Cosa inserire nello slot {0}?
Wheel.Assign.Empty=Lascia vuoto questo slot
Wheel.Tool.Eraser=Gomma
Wheel.Tool.Select=Selezione lazo
Wheel.Tool.Text=Testo
Wheel.Tool.FreeSpace=Inserisci spazio libero
Wheel.Tool.Eyedropper=Contagocce
Wheel.Tool.Ruler=Righello
Wheel.Tool.Mix=Miscela
Wheel.Cmd.Undo=Annulla
Wheel.Cmd.Redo=Ripristina
Wheel.Cmd.MouseMode=Modalità mouse
Wheel.Mouse.Auto=Mouse normale
Wheel.Mouse.Grab=Afferra - trascina per scorrere
Wheel.Mouse.Select=Seleziona - trascina con il lazo
Wheel.Mouse.Move=Sposta - trascina i tratti
Settings.MotionBlur.Header=Sfocatura di movimento
Settings.MotionBlur.Desc=Ammorbidisce la pagina mentre scorre o zooma velocemente, tornando nitida appena si ferma.
Settings.CommentPins.Header=Mostra sempre i segnaposto dei commenti
Settings.CommentPins.Desc=Disattivato: i segnaposto appaiono solo con lo strumento Commento attivo.
Settings.Toolbar.Header=Pulsanti della barra strumenti
Settings.Toolbar.Desc=Disattiva ciò che non usi — la barra superiore smette di traboccare.
Tool.ToolSpace=Spazio libero
Tool.TouchDrawToggle=Disegno a tocco (modalità penna)
Tool.ToolComment=Commenti
Tool.ShapeBtn=Forme e tabelle (modalità penna)
Tool.MouseModeBtn=Modalità mouse (modalità penna)
Tool.BtnHistory=Cronologia e riproduzione
Tool.VoiceBtn=Voce — registrazione e dettatura
Tool.BtnAi=Assistente IA
Tool.ZoomBtn=Zoom
Tool.PageSettingsBtn=Sfondo pagina e griglia
Tool.ExportBtn=Esporta
Tool.BtnCalc=Calcolatrice
Settings.PenDock.Header=Barra della penna ancorata a
PenDock.Bottom=In basso
PenDock.Top=In alto
PenDock.Left=A sinistra
PenDock.Right=A destra
Settings.Ai.Header=Assistente IA
Settings.Ai.Desc=Riepiloghi, azioni, tag intelligenti, domande e un assistente di scrittura sulla pagina aperta. La chiave API è nella Cassaforte credenziali di Windows, mai nel file delle note.
Settings.Ai.Provider=Fornitore
Settings.Ai.ProviderNone=Nessuno
Settings.Ai.Model=Modello (vuoto = predefinito)
Settings.Ai.Endpoint=URL del server locale (compatibile OpenAI, es. Ollama / LM Studio)
Settings.Ai.Key=Chiave API
Settings.Ai.SaveKey=Salva chiave
Settings.Ai.KeyLocal=I server locali di solito non richiedono una chiave.
Settings.Ai.KeySaved=È salvata una chiave per {0}.
Settings.Ai.KeyMissing=Nessuna chiave salvata per {0}.
Status.AiPickProvider=Scegli prima un fornitore.
Status.AiKeySaved=Chiave API salvata in modo sicuro.
Settings.Accent.Header=Colore d'accento
Settings.Accent.Desc=Usato per bagliori, evidenziazioni, pulsanti e colori di selezione.
Settings.Accent.ClayDefault=Argilla (predefinito)
Settings.Accent.Custom=Colore personalizzato (RGB)
Settings.Accent.Mine=I miei colori
Settings.Accent.SwatchTip={0} — tocca per usarlo, clic destro per rimuoverlo
Settings.Accent.AddTip=Salva il colore d'accento attuale tra i miei colori
Settings.AccentFollow.Header=Il colore d'accento segue
AccentFollow.Manual=Il colore che ho scelto
AccentFollow.Pen=Il colore della penna attiva
AccentFollow.Notebook=Il colore del taccuino aperto
Settings.Import.Header=Recupera / importa taccuini
Settings.Import.Recover=Recupera i miei vecchi taccuini (posizione precedente)
Settings.Import.FromFile=Importa taccuini da un file…
Settings.Import.Desc=L'importazione aggiunge solo i taccuini che non hai — non sovrascrive né elimina le note attuali.
Settings.Language.Header=Lingua
Settings.Language.System=Segui Windows
Settings.Language.Desc=Si applica subito. Ciò che non è ancora tradotto resta in inglese.
Status.LanguageChanged=Quill è ora in {0}.
Wheel.Tool.Fill=Riempi
Wheel.Tool.Pen=Penna
Wheel.Sel.Freeform=Lazo a mano libera
Wheel.Sel.Square=Lazo quadrato
Wheel.Sel.Partial=Selezione parziale
Wheel.Sel.Complete=Selezione completa
Wheel.Sel.Layer=Livello attivo
Wheel.Erase.Nudge=Spingi
Wheel.Erase.Slice=Dividi
Wheel.Erase.Hard=Maschera dura
Wheel.Erase.Soft=Maschera morbida
Wheel.Erase.Object=Tratto intero
Wheel.Cmd.Comment=Segnaposto commento
Wheel.Cmd.TouchDraw=Disegno a dito
Wheel.Cmd.Shape=Inserisci forma
Wheel.Cmd.Dictate=Dettatura
Wheel.Cmd.Record=Registra audio
Wheel.Cmd.History=Cronologia modifiche
Wheel.Set.Size=Dimensione
Wheel.Set.Opacity=Opacità
Wheel.Set.Smoothness=Fluidità
Picker.MixLabel=MISCELA
Picker.MixTip=Miscela il prossimo colore scelto con quello attuale, come pittura
Settings.DialDrag.Header=Trascinamento quadrante
Settings.DialDrag.Enable=Sposta il quadrante tenendo premuto
Settings.DialDrag.Tip=Tieni premuto il bordo o il centro con un dito o col tasto sinistro per spostare il quadrante. La penna non lo trascina.
Settings.DialHold.Header=Tempo di pressione
Settings.DialHold.Desc=Quanto a lungo tenere premuto prima che il quadrante si sollevi per spostarsi (da 200 a 1200 ms).
Pen.Charcoal=Carboncino
Pen.Airbrush=Aerografo
Pen.Marker1=Pennarello 1
Pen.Marker2=Pennarello 2
Pen.Marker3=Pennarello 3
Pen.SpeedPen=Penna veloce
Pen.FlowPen=Penna fluida
Pen.DipPen=Pennino
Pen.Dotted=Punteggiata
Pen.Dashed=Tratteggiata
Pen.Pencil1=Matita 1
Pen.Pencil2=Matita 2
Pen.GraphiteStick=Barretta di grafite
Pen.Chalk=Gesso
Pen.OilPastel=Pastello a olio
Pen.DryBrush=Pennello asciutto
Pen.Spatter=Schizzi
Pen.Hatch=Tratteggio
Pen.Halftone=Retino
PenGroup.Writing=Scrittura
PenGroup.Markers=Pennarelli
PenGroup.Lines=Linee e motivi
PenGroup.Pencils=Matite e gessi
PenGroup.Paint=Pittura
Settings.PenQuality.Header=Qualità trama penne
Settings.PenQuality.Desc=Veloce mantiene il tratto fluido sulle pagine dense; Alta aggiunge una grana più fine.
PenQuality.Fast=Veloce
PenQuality.Normal=Normale
PenQuality.High=Alta
Layers.Add=Aggiungi livello
Layers.Rename=Rinomina
Layers.Delete=Elimina
Layers.Caption=I nuovi segni vanno sul livello evidenziato. La pittura a olio resta sempre sotto i livelli e le caselle di testo sempre sopra il disegno.
Layers.BaseStays=Il primo livello non si può eliminare.
Layers.Drag.Tip=Trascina per cambiare l'ordine dei livelli
Layers.Choose.Tip=Disegna su {0}
Layers.NameBox=Nome del livello
Layers.Opacity=Opacità
Layers.Visible={0} visibile
Layers.HiddenMark=nascosto
Layers.One=1 oggetto
Layers.Many={0} oggetti
Layers.Added={0} aggiunto. I nuovi segni vanno qui.
Layers.Deleted={0} eliminato con tutto il contenuto. Annulla lo ripristina.
""";
}
