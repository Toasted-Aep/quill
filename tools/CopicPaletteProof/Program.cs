using System.Globalization;
using System.Reflection;
using System.Text.RegularExpressions;
using Quill.Models;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

var tokenRegex = new Regex(@"^([A-Za-z0-9]+):([0-9a-fA-F]{6})$", RegexOptions.Compiled);

static string ExpectedFamilyOf(string code)
{
    int i = 0;
    while (i < code.Length && char.IsLetter(code[i])) i++;
    return i == 0 ? "Core" : code[..i];
}

static string ExpectedSeriesOf(string code)
{
    int i = 0;
    while (i < code.Length && char.IsLetter(code[i])) i++;
    return i < code.Length ? code[..(i + 1)] : code;
}

static int ExpectedSeriesDigit(string series) =>
    char.IsDigit(series[^1]) ? series[^1] - '0' : 0;

static int ExpectedBlendOf(string code)
{
    int i = 0;
    while (i < code.Length && char.IsLetter(code[i])) i++;
    string digits = code[i..];
    if (digits.Length == 0) return 0;
    return digits.Length == 2 ? digits[1] - '0' : -(digits.Length - 2);
}

// ---------------------------------------------------------------------------
// 1. Every raw row in Tier1Raw, Tier2Raw, and SectorsRaw parses completely
// ---------------------------------------------------------------------------
var tier1RawField = typeof(CopicPalette).GetField("Tier1Raw", BindingFlags.NonPublic | BindingFlags.Static);
var tier2RawField = typeof(CopicPalette).GetField("Tier2Raw", BindingFlags.NonPublic | BindingFlags.Static);
var sectorsRawField = typeof(CopicPalette).GetField("SectorsRaw", BindingFlags.NonPublic | BindingFlags.Static);

var tier1Raw = tier1RawField?.GetValue(null) as (string Name, string Data)[];
var tier2Raw = tier2RawField?.GetValue(null) as (string Name, string Data)[];
var sectorsRaw = sectorsRawField?.GetValue(null) as (string Id, string Name, string[] Columns)[];

Check("Reflection accessed Tier1Raw, Tier2Raw, and SectorsRaw",
      tier1Raw != null && tier2Raw != null && sectorsRaw != null);

int rawTokenCount = 0;
int malformedTokenCount = 0;
var rawExpectedSwatches = new Dictionary<string, (byte R, byte G, byte B)>(StringComparer.Ordinal);

void ValidateRawRow(string context, string rowData, CopicSwatch[]? parsedRow = null)
{
    var tokens = rowData.Split(' ', StringSplitOptions.RemoveEmptyEntries);
    int validInRow = 0;
    for (int idx = 0; idx < tokens.Length; idx++)
    {
        rawTokenCount++;
        var m = tokenRegex.Match(tokens[idx]);
        if (!m.Success)
        {
            malformedTokenCount++;
            Check($"Raw token valid in {context}: '{tokens[idx]}'", false, "malformed token");
            continue;
        }
        validInRow++;
        string code = m.Groups[1].Value;
        string hex = m.Groups[2].Value;
        byte r = byte.Parse(hex[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte g = byte.Parse(hex.Substring(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        byte b = byte.Parse(hex.Substring(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        rawExpectedSwatches[code] = (r, g, b);

        if (parsedRow != null && idx < parsedRow.Length)
        {
            var sw = parsedRow[idx];
            if (sw.Code != code || sw.R != r || sw.G != g || sw.B != b || sw.Family != ExpectedFamilyOf(code))
            {
                Check($"{context}[{idx}] swatch matches raw token '{tokens[idx]}'", false,
                      $"got=({sw.Code},{sw.Family},#{sw.R:X2}{sw.G:X2}{sw.B:X2})");
            }
        }
    }

    if (parsedRow != null)
    {
        Check($"{context} parses all {tokens.Length} tokens with 0 dropped",
              parsedRow.Length == tokens.Length && validInRow == tokens.Length,
              $"tokens={tokens.Length}, parsed={parsedRow.Length}");
    }
}

if (tier1Raw != null)
{
    Check("Tier1Categories has 3 categories matching Tier1Raw",
          CopicPalette.Tier1Categories.Length == 3 && tier1Raw.Length == 3);
    for (int i = 0; i < tier1Raw.Length; i++)
    {
        Check($"Tier1Categories[{i}].Name == \"{tier1Raw[i].Name}\"",
              CopicPalette.Tier1Categories[i].Name == tier1Raw[i].Name);
        ValidateRawRow($"Tier1[{tier1Raw[i].Name}]", tier1Raw[i].Data, CopicPalette.Tier1Categories[i].Colors);
    }
}

if (tier2Raw != null)
{
    Check("Tier2GrayCategories has 4 categories matching Tier2Raw",
          CopicPalette.Tier2GrayCategories.Length == 4 && tier2Raw.Length == 4);
    for (int i = 0; i < tier2Raw.Length; i++)
    {
        Check($"Tier2GrayCategories[{i}].Name == \"{tier2Raw[i].Name}\"",
              CopicPalette.Tier2GrayCategories[i].Name == tier2Raw[i].Name);
        ValidateRawRow($"Tier2[{tier2Raw[i].Name}]", tier2Raw[i].Data, CopicPalette.Tier2GrayCategories[i].Colors);
    }
}

if (sectorsRaw != null)
{
    Check("Sectors has 11 colour families matching SectorsRaw",
          CopicPalette.Sectors.Length == 11 && sectorsRaw.Length == 11);
    for (int i = 0; i < sectorsRaw.Length; i++)
    {
        var rawSec = sectorsRaw[i];
        var sec = CopicPalette.Sectors[i];
        int rawSecTokens = 0;
        for (int r = 0; r < rawSec.Columns.Length; r++)
        {
            var toks = rawSec.Columns[r].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            rawSecTokens += toks.Length;
            ValidateRawRow($"Sector[{rawSec.Id}].Row[{r}]", rawSec.Columns[r]);
        }
        int parsedSecSwatches = sec.Columns.Sum(c => c.Colors.Length);
        Check($"Sector '{sec.Id}' ({sec.Name}) parses all {rawSec.Columns.Length} rows ({rawSecTokens} markers) with 0 dropped",
              sec.Id == rawSec.Id && sec.Name == rawSec.Name &&
              sec.Columns.Length == rawSec.Columns.Length && parsedSecSwatches == rawSecTokens,
              $"rawRows={rawSec.Columns.Length}, cols={sec.Columns.Length}, rawTokens={rawSecTokens}, parsed={parsedSecSwatches}");
    }
}

Check("Every raw token across all 3 tiers is well-formed CODE:RRGGBB (0 malformed tokens)",
      malformedTokenCount == 0 && rawTokenCount == 370,
      $"rawTokenCount={rawTokenCount}, malformed={malformedTokenCount}");

// ---------------------------------------------------------------------------
// 2. No duplicate codes and complete CopicPalette.All flattening
// ---------------------------------------------------------------------------
int tier1Count = CopicPalette.Tier1Categories.Sum(c => c.Colors.Length);
int tier2Count = CopicPalette.Tier2GrayCategories.Sum(c => c.Colors.Length);
int tier3Count = CopicPalette.Sectors.Sum(s => s.Columns.Sum(col => col.Colors.Length));

Check("Tier swatch counts are Tier1=13, Tier2=46, Tier3=311, All=370",
      tier1Count == 13 && tier2Count == 46 && tier3Count == 311 && CopicPalette.All.Length == 370,
      $"Tier1={tier1Count}, Tier2={tier2Count}, Tier3={tier3Count}, All={CopicPalette.All.Length}");

var dupCodesOrdinal = CopicPalette.All
    .GroupBy(s => s.Code, StringComparer.Ordinal)
    .Where(g => g.Count() > 1)
    .Select(g => g.Key)
    .ToList();
var dupCodesIgnoreCase = CopicPalette.All
    .GroupBy(s => s.Code, StringComparer.OrdinalIgnoreCase)
    .Where(g => g.Count() > 1)
    .Select(g => g.Key)
    .ToList();

Check("No duplicate marker codes in CopicPalette.All (case-sensitive and case-insensitive)",
      dupCodesOrdinal.Count == 0 && dupCodesIgnoreCase.Count == 0,
      dupCodesIgnoreCase.Count == 0 ? "all 370 codes unique" : "dups: " + string.Join(", ", dupCodesIgnoreCase));

// Verify every swatch in All matches its raw RGB and Family
int rgbMismatchCount = 0;
foreach (var sw in CopicPalette.All)
{
    if (!rawExpectedSwatches.TryGetValue(sw.Code, out var exp) ||
        sw.R != exp.R || sw.G != exp.G || sw.B != exp.B ||
        sw.Family != ExpectedFamilyOf(sw.Code))
    {
        rgbMismatchCount++;
    }
}
Check("Every swatch in CopicPalette.All matches its authored hex RGB and derived Family",
      rgbMismatchCount == 0,
      $"mismatches={rgbMismatchCount}");

// Verify All is the exact concatenation of Tier1 + Tier2 + Sectors in wheel order
var manualAll = new List<CopicSwatch>();
foreach (var c in CopicPalette.Tier1Categories) manualAll.AddRange(c.Colors);
foreach (var c in CopicPalette.Tier2GrayCategories) manualAll.AddRange(c.Colors);
foreach (var s in CopicPalette.Sectors)
    foreach (var col in s.Columns)
        manualAll.AddRange(col.Colors);

Check("CopicPalette.All equals the exact sequence Tier1 -> Tier2 -> Sectors",
      CopicPalette.All.SequenceEqual(manualAll));

// ---------------------------------------------------------------------------
// 3. Wheel model's columns: completeness and ordering claims
// ---------------------------------------------------------------------------
(string Id, string Name, string Family, int Cols, int Swatches, string[] ExpectedSeriesOrder)[] expectedSectors =
{
    ("yellow-red",   "Yellow Red",   "YR", 6, 24, new[] { "YR8", "YR6", "YR3", "YR2", "YR1", "YR0" }),
    ("earth",        "Earth",        "E",  9, 53, new[] { "E9", "E8", "E7", "E5", "E4", "E3", "E2", "E1", "E0" }),
    ("yellow",       "Yellow",       "Y",  4, 20, new[] { "Y3", "Y2", "Y1", "Y0" }),
    ("yellow-green", "Yellow Green", "YG", 6, 24, new[] { "YG9", "YG6", "YG4", "YG2", "YG1", "YG0" }),
    ("green",        "Green",        "G",  6, 29, new[] { "G9", "G8", "G4", "G2", "G1", "G0" }),
    ("blue-green",   "Blue Green",   "BG", 8, 27, new[] { "BG9", "BG7", "BG5", "BG4", "BG3", "BG2", "BG1", "BG0" }),
    ("blue",         "Blue",         "B",  9, 35, new[] { "B9", "B7", "B6", "B5", "B4", "B3", "B2", "B1", "B0" }),
    ("blue-violet",  "Blue Violet",  "BV", 5, 22, new[] { "BV9", "BV3", "BV2", "BV1", "BV0" }),
    ("violet",       "Violet",       "V",  4, 18, new[] { "V9", "V2", "V1", "V0" }),
    ("red-violet",   "Red Violet",   "RV", 8, 29, new[] { "RV9", "RV6", "RV5", "RV4", "RV3", "RV2", "RV1", "RV0" }),
    ("red",          "Red",          "R",  7, 30, new[] { "R8", "R5", "R4", "R3", "R2", "R1", "R0" }),
};

int totalColumns = CopicPalette.Sectors.Sum(s => s.Columns.Length);
Check("Outer wheel has 72 code-series columns across 11 colour families",
      totalColumns == 72,
      $"totalColumns={totalColumns}");

for (int i = 0; i < expectedSectors.Length; i++)
{
    var exp = expectedSectors[i];
    var sec = CopicPalette.Sectors[i];

    // Check family order and column series sequence
    var actualSeries = sec.Columns.Select(c => c.Series).ToArray();
    bool seriesMatch = actualSeries.SequenceEqual(exp.ExpectedSeriesOrder, StringComparer.Ordinal);

    // Check strictly descending series digit within sector
    bool seriesStrictlyDescending = true;
    for (int c = 1; c < sec.Columns.Length; c++)
    {
        if (ExpectedSeriesDigit(sec.Columns[c - 1].Series) <= ExpectedSeriesDigit(sec.Columns[c].Series))
            seriesStrictlyDescending = false;
    }

    Check($"Sector[{i}] '{sec.Id}' has columns [{string.Join(", ", actualSeries)}] in strictly descending series order",
          sec.Id == exp.Id && sec.Name == exp.Name &&
          sec.Columns.Length == exp.Cols && seriesMatch && seriesStrictlyDescending,
          $"expected=[{string.Join(", ", exp.ExpectedSeriesOrder)}]");

    // Check each column's membership and strictly descending BlendOf order (darkest/highest blend number first)
    int badMembership = 0;
    int badBlendOrder = 0;
    foreach (var col in sec.Columns)
    {
        if (col.Colors.Length == 0) badMembership++;
        for (int k = 0; k < col.Colors.Length; k++)
        {
            var sw = col.Colors[k];
            if (sw.Family != exp.Family || ExpectedSeriesOf(sw.Code) != col.Series)
                badMembership++;
            if (k > 0 && ExpectedBlendOf(col.Colors[k - 1].Code) <= ExpectedBlendOf(sw.Code))
                badBlendOrder++;
        }
    }

    Check($"Sector '{sec.Id}' columns all contain only '{exp.Family}' markers of their own series in strictly descending blend-number order",
          badMembership == 0 && badBlendOrder == 0,
          $"badMembership={badMembership}, badBlendOrder={badBlendOrder}");
}

// Specific spot-check from CopicPalette.cs doc comment (line 19):
// "`R0` holds `R08 R05 R02 R01 R00 R000 R0000`"
var r0Col = CopicPalette.Sectors.Single(s => s.Id == "red").Columns.Single(c => c.Series == "R0");
var r0Codes = r0Col.Colors.Select(c => c.Code).ToArray();
Check("Column R0 holds exact sequence [R08, R05, R02, R01, R00, R000, R0000] as documented",
      r0Codes.SequenceEqual(new[] { "R08", "R05", "R02", "R01", "R00", "R000", "R0000" }),
      $"R0=[{string.Join(" ", r0Codes)}]");

// SUSPECT: CopicPalette.cs remarks (lines 11-12, 19-20, 247-248) claim "Colours stack outward from
// index 0, darkest first" / "the blending number still runs dark-to-light outward down a column".
// Ordering by BlendOf(code) descending actually has 11 adjacent pairs across 10 columns where the
// inner (higher blend-number) swatch has higher sRGB luminance than the next outer swatch
// (e.g. YR15 #FFB54D -> YR14 #FF9048, E19 #AA3110 -> E18 #5A2512, G29 #456150 -> G28 #00793C).
var lumaInversions = new List<string>();
foreach (var sec in CopicPalette.Sectors)
    foreach (var col in sec.Columns)
        for (int k = 0; k + 1 < col.Colors.Length; k++)
        {
            var a = col.Colors[k];
            var b = col.Colors[k + 1];
            int lumaA = a.R * 299 + a.G * 587 + a.B * 114;
            int lumaB = b.R * 299 + b.G * 587 + b.B * 114;
            if (lumaA > lumaB)
                lumaInversions.Add($"{a.Code}->{b.Code}");
        }
Check("SUSPECT: 6 adjacent marker pairs in outer columns invert sRGB dark-to-light order when sorted by BlendOf",
      lumaInversions.Count == 6 &&
      lumaInversions.Contains("YR15->YR14") &&
      lumaInversions.Contains("E19->E18") &&
      lumaInversions.Contains("G29->G28"),
      $"count={lumaInversions.Count}: {string.Join(", ", lumaInversions)}");

// SUSPECT: Tier 2 grey families run in opposite directions: Toner (T0..T10) and Warm (W00..W10)
// are ordered light-to-dark, whereas Neutral (N10..N0) and Cool (C10..C00) are ordered dark-to-light.
static int Luma(CopicSwatch s) => s.R * 299 + s.G * 587 + s.B * 114;
var toner = CopicPalette.Tier2GrayCategories.Single(c => c.Name == "Toner").Colors;
var warm = CopicPalette.Tier2GrayCategories.Single(c => c.Name == "Warm").Colors;
var neutral = CopicPalette.Tier2GrayCategories.Single(c => c.Name == "Neutral").Colors;
var cool = CopicPalette.Tier2GrayCategories.Single(c => c.Name == "Cool").Colors;
Check("SUSPECT: Tier2 Toner (T0->T10) and Warm (W00->W10) run light-to-dark while Neutral (N10->N0) and Cool (C10->C00) run dark-to-light",
      toner[0].Code == "T0" && toner[^1].Code == "T10" && Luma(toner[0]) > Luma(toner[^1]) &&
      warm[0].Code == "W00" && warm[^1].Code == "W10" && Luma(warm[0]) > Luma(warm[^1]) &&
      neutral[0].Code == "N10" && neutral[^1].Code == "N0" && Luma(neutral[0]) < Luma(neutral[^1]) &&
      cool[0].Code == "C10" && cool[^1].Code == "C00" && Luma(cool[0]) < Luma(cool[^1]));

// SUSPECT: FamilyOf scans leading letters, so numeric core swatches ("0", "100", "110") get
// Family == "Core", whereas named core swatches ("White", "Black") in CoreNames get
// Family == "White" and Family == "Black".
var coreNums = CopicPalette.Tier1Categories.Single(c => c.Name == "CoreNumbers").Colors;
var coreNames = CopicPalette.Tier1Categories.Single(c => c.Name == "CoreNames").Colors;
Check("SUSPECT: FamilyOf assigns Family=\"Core\" to 0/100/110 but Family=\"White\" and \"Black\" to White/Black",
      coreNums.All(s => s.Family == "Core") &&
      coreNames[0] is { Code: "White", Family: "White" } &&
      coreNames[1] is { Code: "Black", Family: "Black" });

// ---------------------------------------------------------------------------
// 4. Shared hex pairs and CopicPalette.Nearest tie-breaking & optimality
// ---------------------------------------------------------------------------
var sharedHexGroups = CopicPalette.All
    .GroupBy(s => (s.R, s.G, s.B))
    .Where(g => g.Count() > 1)
    .Select(g => string.Join("/", g.Select(s => s.Code)))
    .OrderBy(s => s, StringComparer.Ordinal)
    .ToArray();

var expectedSharedPairs = new[]
{
    "0/White",
    "E59/E18",
    "E87/E77",
    "E89/R89",
    "FB2/B06",
    "Y35/Y19",
};

Check("Exactly the 6 documented swatch pairs share an identical RGB hex value",
      sharedHexGroups.SequenceEqual(expectedSharedPairs, StringComparer.Ordinal),
      $"shared=[{string.Join(", ", sharedHexGroups)}]");

// Nearest(s.R, s.G, s.B) returns distance 0 and picks the first swatch in All on ties
int nearestExactFails = 0;
foreach (var sw in CopicPalette.All)
{
    var hit = CopicPalette.Nearest(sw.R, sw.G, sw.B);
    var expectedFirst = CopicPalette.All.First(x => x.R == sw.R && x.G == sw.G && x.B == sw.B);
    if (hit != expectedFirst) nearestExactFails++;
}
Check("CopicPalette.Nearest(s.R, s.G, s.B) returns the exact swatch (or first in All for the 6 tied pairs) for all 370 swatches",
      nearestExactFails == 0,
      $"failures={nearestExactFails}");

// Verify Nearest optimality across a 9x9x9 3D sRGB grid (729 query colours)
int nearestGridFails = 0;
for (int r = 0; r <= 255; r += 31)
    for (int g = 0; g <= 255; g += 31)
        for (int b = 0; b <= 255; b += 31)
        {
            var got = CopicPalette.Nearest((byte)r, (byte)g, (byte)b);
            int gotD = (got.R - r) * (got.R - r) + (got.G - g) * (got.G - g) + (got.B - b) * (got.B - b);
            int minD = CopicPalette.All.Min(s => (s.R - r) * (s.R - r) + (s.G - g) * (s.G - g) + (s.B - b) * (s.B - b));
            var expectedWinner = CopicPalette.All.First(s => (s.R - r) * (s.R - r) + (s.G - g) * (s.G - g) + (s.B - b) * (s.B - b) == minD);
            if (gotD != minD || got != expectedWinner) nearestGridFails++;
        }
Check("CopicPalette.Nearest achieves minimum squared sRGB distance and first-in-All tie-break across 729 3D grid queries",
      nearestGridFails == 0,
      $"failures={nearestGridFails}");

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
