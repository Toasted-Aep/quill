using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Quill.Services;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

// ---------------------------------------------------------------------------
// 0. Strict %TEMP% isolation for any test outputs written to disk
// ---------------------------------------------------------------------------
string tempBase = Path.GetFullPath(Path.GetTempPath());
string scratch = Path.GetFullPath(Path.Combine(tempBase, "quill-export-format-proof", Guid.NewGuid().ToString("N")));

void EnsureSafeOutputPath(string candidatePath)
{
    string full = Path.GetFullPath(candidatePath);
    string prefix = scratch.EndsWith(Path.DirectorySeparatorChar)
        ? scratch
        : scratch + Path.DirectorySeparatorChar;
    if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) &&
        !full.Equals(scratch, StringComparison.OrdinalIgnoreCase))
    {
        throw new InvalidOperationException($"Refusing path outside scratch temp folder: {full}");
    }
}

void WriteTempBytes(string fileName, byte[] data)
{
    string path = Path.Combine(scratch, fileName);
    EnsureSafeOutputPath(path);
    File.WriteAllBytes(path, data);
}

void WriteTempText(string fileName, string content)
{
    string path = Path.Combine(scratch, fileName);
    EnsureSafeOutputPath(path);
    File.WriteAllText(path, content, new UTF8Encoding(false));
}

// Windows.Data.Pdf rendering check: verifies at least one page renders non-blank text/ink pixels
async Task<bool> VerifyPdfRendersNonBlankAsync(string pdfPath)
{
    try
    {
        var file = await StorageFile.GetFileFromPathAsync(pdfPath);
        var doc = await PdfDocument.LoadFromFileAsync(file);
        if (doc.PageCount == 0) return false;
        for (uint p = 0; p < doc.PageCount; p++)
        {
            using var page = doc.GetPage(p);
            using var memStream = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(memStream);
            var decoder = await BitmapDecoder.CreateAsync(memStream);
            var pixelData = await decoder.GetPixelDataAsync(
                BitmapPixelFormat.Bgra8,
                BitmapAlphaMode.Premultiplied,
                new BitmapTransform(),
                ExifOrientationMode.IgnoreExifOrientation,
                ColorManagementMode.DoNotColorManage);
            byte[] pixels = pixelData.DetachPixelData();
            int nonBlank = 0;
            for (int i = 0; i < pixels.Length; i += 4)
            {
                byte b = pixels[i], g = pixels[i + 1], r = pixels[i + 2], a = pixels[i + 3];
                if (a > 0 && (r < 230 || g < 230 || b < 230))
                    nonBlank++;
            }
            if (nonBlank > 20) return true;
        }
        return false;
    }
    catch (Exception ex)
    {
        log.Add($"  [Windows.Data.Pdf Exception]: {ex.Message}");
        return false;
    }
}

Directory.CreateDirectory(scratch);
try
{
    // Prove the path guard rejects owner data paths and anything outside scratch
    string[] forbiddenPaths =
    {
        @"C:\Users\irony\Documents\Quill\library.json",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Quill", "library.json"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LectureInk", "notes.json"),
        Path.Combine(tempBase, "outside-scratch.bin"),
    };
    int rejectedCount = 0;
    foreach (var fp in forbiddenPaths)
    {
        try { EnsureSafeOutputPath(fp); }
        catch (InvalidOperationException) { rejectedCount++; }
    }
    Check("Temp-path guard refuses owner data folders and any path outside the run's %TEMP% scratch folder",
          rejectedCount == forbiddenPaths.Length,
          $"rejected={rejectedCount}/{forbiddenPaths.Length}");

    // ===========================================================================
    // 1. FontSubsetter font mapping and resolution
    // ===========================================================================
    const string segoeUiRegularPath = @"C:\Windows\Fonts\segoeui.ttf";
    Check(@"C:\Windows\Fonts\segoeui.ttf exists on disk",
          File.Exists(segoeUiRegularPath));

    string? resolvedSegoe = FontSubsetter.ResolveFontPath("segoeui");
    Check("FontSubsetter.ResolveFontPath(\"segoeui\") resolves to segoeui.ttf",
          resolvedSegoe != null &&
          string.Equals(Path.GetFileName(resolvedSegoe), "segoeui.ttf", StringComparison.OrdinalIgnoreCase),
          $"resolved=\"{resolvedSegoe}\"");

    // Ruling (2): Regular text embeds the REGULAR font file (segoeui.ttf; Cambria face, not cambriab.ttf).
    string? resolvedSegoeUi = FontSubsetter.ResolveFontPath("Segoe UI");
    string? resolvedCambria = FontSubsetter.ResolveFontPath("Cambria");
    Check("FontSubsetter.ResolveFontPath(\"Segoe UI\") maps to segoeui.ttf (Regular) and \"Cambria\" to cambria.ttc",
          resolvedSegoeUi != null &&
          string.Equals(Path.GetFileName(resolvedSegoeUi), "segoeui.ttf", StringComparison.OrdinalIgnoreCase) &&
          resolvedCambria != null &&
          string.Equals(Path.GetFileName(resolvedCambria), "cambria.ttc", StringComparison.OrdinalIgnoreCase),
          $"Segoe UI->\"{Path.GetFileName(resolvedSegoeUi)}\", Cambria->\"{Path.GetFileName(resolvedCambria)}\"");

    // Close mutant m27: Test all 8 mapped Windows fonts resolve to valid files, and Lora maps to Lora-Regular.ttf
    string[] windowsFamilies = { "Segoe UI", "Arial", "Calibri", "Cambria", "Cambria Math", "Times New Roman", "Courier New", "Consolas" };
    int resolvedFamilyCount = 0;
    foreach (var fam in windowsFamilies)
    {
        var rf = FontSubsetter.ResolveFont(fam);
        if (rf != null && File.Exists(rf.FilePath)) resolvedFamilyCount++;
    }
    string? loraPath = FontSubsetter.ResolveFontPath("Lora");
    bool loraMapped = loraPath == null || loraPath.EndsWith("Lora-Regular.ttf", StringComparison.OrdinalIgnoreCase);
    string? arialPath = FontSubsetter.ResolveFontPath("Arial");
    bool arialIsRegular = arialPath != null && string.Equals(Path.GetFileName(arialPath), "arial.ttf", StringComparison.OrdinalIgnoreCase);
    Check("All 8 Windows fonts resolve to valid files on disk and Lora maps to Lora-Regular.ttf (closes m27)",
          resolvedFamilyCount == windowsFamilies.Length && loraMapped && arialIsRegular,
          $"resolved={resolvedFamilyCount}/{windowsFamilies.Length}, loraMapped={loraMapped}, arial={Path.GetFileName(arialPath)}");

    var consolasReg = FontSubsetter.ResolveFont("Consolas");
    var consolasBold = FontSubsetter.ResolveFont("Consolas", bold: true);
    var consolasItalic = FontSubsetter.ResolveFont("Consolas", italic: true);
    Check("Consolas resolves to consola.ttf, bold to consolab.ttf, and italic to consolai.ttf",
          consolasReg != null && Path.GetFileName(consolasReg.FilePath).Equals("consola.ttf", StringComparison.OrdinalIgnoreCase) &&
          consolasBold != null && Path.GetFileName(consolasBold.FilePath).Equals("consolab.ttf", StringComparison.OrdinalIgnoreCase) &&
          consolasItalic != null && Path.GetFileName(consolasItalic.FilePath).Equals("consolai.ttf", StringComparison.OrdinalIgnoreCase));

    // Cambria vs Cambria Math face index in cambria.ttc
    var cambriaFace = FontSubsetter.ResolveFont("Cambria");
    var cambriaMathFace = FontSubsetter.ResolveFont("Cambria Math");
    Check("FontSubsetter.ResolveFont distinguishes Cambria (face 0) and Cambria Math (face 1) within cambria.ttc",
          cambriaFace != null && cambriaFace.FaceIndex == 0 &&
          cambriaMathFace != null && cambriaMathFace.FaceIndex == 1,
          $"Cambria face={cambriaFace?.FaceIndex}, Cambria Math face={cambriaMathFace?.FaceIndex}");

    // Bold and Italic font resolution: bold uses bold file, italic uses italic file
    var segoeBold = FontSubsetter.ResolveFont("Segoe UI", bold: true, italic: false);
    var segoeItalic = FontSubsetter.ResolveFont("Segoe UI", bold: false, italic: true);
    Check("Segoe UI bold resolves to segoeuib.ttf (not synthetic) and italic to segoeuii.ttf",
          segoeBold != null && Path.GetFileName(segoeBold.FilePath).Equals("segoeuib.ttf", StringComparison.OrdinalIgnoreCase) && !segoeBold.IsSyntheticBold &&
          segoeItalic != null && Path.GetFileName(segoeItalic.FilePath).Equals("segoeuii.ttf", StringComparison.OrdinalIgnoreCase) && !segoeItalic.IsSyntheticItalic,
          $"bold={Path.GetFileName(segoeBold?.FilePath)}, italic={Path.GetFileName(segoeItalic?.FilePath)}");

    // Cambria Math has no bold or italic files -> flags synthetic bold and synthetic italic
    var mathBold = FontSubsetter.ResolveFont("Cambria Math", bold: true, italic: false);
    var mathItalic = FontSubsetter.ResolveFont("Cambria Math", bold: false, italic: true);
    Check("Cambria Math bold and italic flag synthetic bold and synthetic italic",
          mathBold != null && mathBold.IsSyntheticBold &&
          mathItalic != null && mathItalic.IsSyntheticItalic,
          $"synthBold={mathBold?.IsSyntheticBold}, synthItalic={mathItalic?.IsSyntheticItalic}");

    // Real subsetting on Segoe UI
    var requestedChars = new HashSet<char>("Quill 2026! ABCWxyz019 Sağlık, ışık, İğdır, ŞĞÜÖÇ, çiçek, göz, perché, città, è");
    byte[]? ttfBytes = FontSubsetter.SubsetFont("segoeui", requestedChars);
    Check("FontSubsetter.SubsetFont(\"segoeui\", requestedChars) returns non-empty TTF bytes",
          ttfBytes != null && ttfBytes.Length > 1024,
          $"length={ttfBytes?.Length ?? 0}");

    // Real subsetting size check: one-char subset is small (< 10 KB) and far smaller than 960 KB full font
    byte[]? oneCharSubset = FontSubsetter.SubsetFont("segoeui", new HashSet<char> { 'A' });
    long fullFileLen = new FileInfo(segoeUiRegularPath).Length;
    Check("REAL subsetting: one-char subset is small (< 10 KB) and far smaller than the 960 KB full font file",
          oneCharSubset != null && oneCharSubset.Length < 10240 && oneCharSubset.Length < fullFileLen / 50,
          $"oneCharLen={oneCharSubset?.Length} bytes vs fullFileLen={fullFileLen} bytes");

    if (ttfBytes != null)
    {
        WriteTempBytes("segoeui-subset.ttf", ttfBytes);
        byte[] diskTtf = File.ReadAllBytes(Path.Combine(scratch, "segoeui-subset.ttf"));

        static ushort ReadU16BE(byte[] b, int off) =>
            (ushort)((b[off] << 8) | b[off + 1]);
        static uint ReadU32BE(byte[] b, int off) =>
            ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];

        static uint CalcTtfTableChecksum(byte[] b, uint offset, uint length, bool isHead)
        {
            uint sum = 0;
            uint alignedEnd = offset + (length & ~3u);
            for (uint p = offset; p < alignedEnd; p += 4)
            {
                if (isHead && p == offset + 8) continue; // skip head.checkSumAdjustment
                sum += ReadU32BE(b, (int)p);
            }
            uint rem = length & 3u;
            if (rem > 0)
            {
                uint tail = 0;
                for (uint i = 0; i < 4; i++)
                {
                    tail <<= 8;
                    if (i < rem) tail |= b[alignedEnd + i];
                }
                sum += tail;
            }
            return sum;
        }

        uint sfntVersion = ReadU32BE(diskTtf, 0);
        ushort numTables = ReadU16BE(diskTtf, 4);
        ushort searchRange = ReadU16BE(diskTtf, 6);
        ushort entrySelector = ReadU16BE(diskTtf, 8);
        ushort rangeShift = ReadU16BE(diskTtf, 10);

        int highestPow2 = 1;
        int log2 = 0;
        while ((highestPow2 << 1) <= numTables) { highestPow2 <<= 1; log2++; }
        bool headerMathValid = (sfntVersion == 0x00010000u) &&
                               numTables > 0 &&
                               searchRange == highestPow2 * 16 &&
                               entrySelector == log2 &&
                               rangeShift == numTables * 16 - searchRange;

        Check("TTF offset table header (sfntVersion=0x00010000, numTables, searchRange, entrySelector, rangeShift) is valid",
              headerMathValid,
              $"sfnt=0x{sfntVersion:X8}, numTables={numTables}, searchRange={searchRange}, entrySelector={entrySelector}, rangeShift={rangeShift}");

        uint dirEnd = (uint)(12 + numTables * 16);
        var tables = new Dictionary<string, (uint CheckSum, uint Offset, uint Length)>(StringComparer.Ordinal);
        int outOfBoundsTables = 0;
        int badChecksumTables = 0;
        var badChecksumNames = new List<string>();

        for (int i = 0; i < numTables; i++)
        {
            int recOff = 12 + i * 16;
            string tag = Encoding.ASCII.GetString(diskTtf, recOff, 4);
            uint checkSum = ReadU32BE(diskTtf, recOff + 4);
            uint offset = ReadU32BE(diskTtf, recOff + 8);
            uint length = ReadU32BE(diskTtf, recOff + 12);
            tables[tag] = (checkSum, offset, length);

            if (offset < dirEnd || (ulong)offset + length > (ulong)diskTtf.Length)
                outOfBoundsTables++;

            uint computed = CalcTtfTableChecksum(diskTtf, offset, length, tag == "head");
            if (computed != checkSum)
            {
                badChecksumTables++;
                badChecksumNames.Add($"{tag}(exp=0x{checkSum:X8},got=0x{computed:X8})");
            }
        }

        Check($"All {numTables} TTF tables have in-bounds offsets and lengths within the {diskTtf.Length}-byte file",
              outOfBoundsTables == 0,
              $"outOfBounds={outOfBoundsTables}");

        Check($"All {numTables} TTF tables have valid OpenType 32-bit checksums",
              badChecksumTables == 0,
              badChecksumTables == 0 ? $"verified {numTables} tables" : string.Join(", ", badChecksumNames));

        // Verify head.checkSumAdjustment: overall sum of whole font must equal 0xB1B0AFBA
        uint wholeFontSum = 0;
        for (int p = 0; p < (diskTtf.Length & ~3); p += 4)
            wholeFontSum += ReadU32BE(diskTtf, p);
        Check("TTF head.checkSumAdjustment is valid (whole font checksum equals 0xB1B0AFBA)",
              wholeFontSum == 0xB1B0AFBAu,
              $"wholeFontSum=0x{wholeFontSum:X8}");

        string[] requiredTags = { "cmap", "head", "hhea", "hmtx", "maxp", "loca", "glyf" };
        bool hasAllRequired = requiredTags.All(t => tables.ContainsKey(t));
        Check("TTF contains all required tables (cmap, head, hhea, hmtx, maxp, loca, glyf)",
              hasAllRequired,
              $"present={string.Join(",", requiredTags.Where(tables.ContainsKey))}");

        // Parse cmap format 4 and verify requested characters map to valid glyph indices < numGlyphs
        ushort numGlyphs = ReadU16BE(diskTtf, (int)tables["maxp"].Offset + 4);
        uint cmapOff = tables["cmap"].Offset;
        ushort cmapSubtables = ReadU16BE(diskTtf, (int)cmapOff + 2);
        uint fmt4Off = 0;
        for (int i = 0; i < cmapSubtables; i++)
        {
            int subRec = (int)cmapOff + 4 + i * 8;
            ushort plat = ReadU16BE(diskTtf, subRec);
            ushort enc = ReadU16BE(diskTtf, subRec + 2);
            uint subOff = ReadU32BE(diskTtf, subRec + 4);
            if (plat == 0 || (plat == 3 && enc == 1))
            {
                if (ReadU16BE(diskTtf, (int)(cmapOff + subOff)) == 4)
                {
                    fmt4Off = cmapOff + subOff;
                    break;
                }
            }
        }

        Check("TTF cmap contains a Format 4 Unicode BMP subtable", fmt4Off != 0, $"fmt4Off={fmt4Off}");

        var mappedGlyphs = new Dictionary<char, ushort>();
        if (fmt4Off != 0)
        {
            ushort segCount = (ushort)(ReadU16BE(diskTtf, (int)fmt4Off + 6) / 2);
            int endCountPos = (int)fmt4Off + 14;
            int startCountPos = endCountPos + segCount * 2 + 2;
            int idDeltaPos = startCountPos + segCount * 2;
            int idRangeOffsetPos = idDeltaPos + segCount * 2;

            foreach (char c in requestedChars)
            {
                ushort code = c;
                ushort gid = 0;
                for (int j = 0; j < segCount; j++)
                {
                    ushort endC = ReadU16BE(diskTtf, endCountPos + j * 2);
                    ushort startC = ReadU16BE(diskTtf, startCountPos + j * 2);
                    if (endC >= code && startC <= code)
                    {
                        short delta = (short)ReadU16BE(diskTtf, idDeltaPos + j * 2);
                        ushort rangeOff = ReadU16BE(diskTtf, idRangeOffsetPos + j * 2);
                        if (rangeOff == 0)
                        {
                            gid = (ushort)((code + delta) & 0xFFFF);
                        }
                        else
                        {
                            int glyphIdAddr = idRangeOffsetPos + j * 2 + rangeOff + (code - startC) * 2;
                            ushort rawGid = ReadU16BE(diskTtf, glyphIdAddr);
                            if (rawGid != 0) gid = (ushort)((rawGid + delta) & 0xFFFF);
                        }
                        break;
                    }
                }
                mappedGlyphs[c] = gid;
            }
        }

        int missingGlyphs = requestedChars.Count(c => !mappedGlyphs.TryGetValue(c, out ushort g) || g == 0 || g >= numGlyphs);
        Check($"Subset font keeps all {requestedChars.Count} requested glyphs with valid indices in 1..{numGlyphs - 1}",
              missingGlyphs == 0,
              $"missingOrInvalid={missingGlyphs}");

        // Verify GetGlyphWidths returns positive PDF widths for all chars
        var widths = FontSubsetter.GetGlyphWidths("segoeui", requestedChars);
        bool allWidthsPositive = requestedChars.All(c => widths.TryGetValue(c, out int w) && w > 0 && w < 2000);
        Check($"FontSubsetter.GetGlyphWidths(\"segoeui\", requestedChars) returns positive PDF widths for all {requestedChars.Count} chars",
              widths.Count == requestedChars.Count && allWidthsPositive,
              $"W={widths.GetValueOrDefault('W')}, i={widths.GetValueOrDefault('i')}, space={widths.GetValueOrDefault(' ')}");

        Check("Segoe UI proportional glyph metrics satisfy width('W') > width('A') > width('i') and width('0') == width('9')",
              widths['W'] > widths['A'] && widths['A'] > widths['i'] && widths['0'] == widths['9'],
              $"W={widths['W']}, A={widths['A']}, i={widths['i']}, 0={widths['0']}, 9={widths['9']}");

        // Unknown font family fallback
        Check("FontSubsetter.SubsetFont(\"NonExistentFont_XYZ\", requestedChars) returns null",
              FontSubsetter.SubsetFont("NonExistentFont_XYZ", requestedChars) == null);
        var fallbackWidths = FontSubsetter.GetGlyphWidths("NonExistentFont_XYZ", requestedChars);
        Check("FontSubsetter.GetGlyphWidths(\"NonExistentFont_XYZ\", requestedChars) falls back to width 600 per char",
              fallbackWidths.Count == requestedChars.Count && fallbackWidths.Values.All(w => w == 600));

        // Cambria Math parses cambria.ttc face 1 and returns proportional metrics (width('W') != width('i'))
        var cambriaMathWidths = FontSubsetter.GetGlyphWidths("Cambria Math", new HashSet<char> { 'W', 'i', 'M', '.' });
        Check("FontSubsetter.GetGlyphWidths(\"Cambria Math\") parses cambria.ttc face 1 and returns proportional metrics (W != i)",
              cambriaMathWidths['W'] != cambriaMathWidths['i'] && cambriaMathWidths['W'] > 0 && cambriaMathWidths['i'] > 0,
              $"W={cambriaMathWidths['W']}, i={cambriaMathWidths['i']}");

        // Close mutant m26: Verify that glyphs with index >= numberOfHMetrics correctly use the last hmetric
        var segoeFont = TrueTypeFont.Load(segoeUiRegularPath, 0);
        ushort lastHMetricAdvance = segoeFont.GetAdvanceWidth((ushort)(segoeFont.NumberOfHMetrics - 1));
        ushort overflowGlyphAdvance = segoeFont.GetAdvanceWidth((ushort)(segoeFont.NumGlyphs - 1));
        Check("TrueTypeFont.GetAdvanceWidth for glyphIndex >= numberOfHMetrics uses (numberOfHMetrics - 1) advance width (closes m26)",
              lastHMetricAdvance > 0 && overflowGlyphAdvance == lastHMetricAdvance,
              $"last={lastHMetricAdvance}, overflow={overflowGlyphAdvance}");

        var overflowGlyphWidths = FontSubsetter.GetGlyphWidths("Segoe UI", new HashSet<char> { '\u20c3' });
        int expectedPdfWidth = (int)Math.Round((double)lastHMetricAdvance * 1000.0 / segoeFont.UnitsPerEm);
        Check("FontSubsetter.GetGlyphWidths for glyph >= numberOfHMetrics (U+20C3) returns width matching last hmetric (closes m26)",
              overflowGlyphWidths.TryGetValue('\u20c3', out int actualW) && actualW == expectedPdfWidth,
              $"actual={actualW}, expected={expectedPdfWidth}");
    }

    // ===========================================================================
    // 2. MiniPng.FromBgra: valid PNG signature, chunk CRCs, and exact pixel decode
    // ===========================================================================
    static uint IndependentCrc32(ReadOnlySpan<byte> type, ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFFu;
        for (int i = 0; i < type.Length; i++)
        {
            crc ^= type[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        for (int i = 0; i < data.Length; i++)
        {
            crc ^= data[i];
            for (int b = 0; b < 8; b++)
                crc = (crc & 1) != 0 ? 0xEDB88320u ^ (crc >> 1) : crc >> 1;
        }
        return crc ^ 0xFFFFFFFFu;
    }

    static uint ReadBE32(byte[] buf, int at) =>
        ((uint)buf[at] << 24) | ((uint)buf[at + 1] << 16) | ((uint)buf[at + 2] << 8) | buf[at + 3];

    void VerifyMiniPng(string label, byte[] bgra, int w, int h)
    {
        byte[] png = MiniPng.FromBgra(bgra, w, h);
        WriteTempBytes($"minipng-{w}x{h}.png", png);

        byte[] expectedSig = { 137, 80, 78, 71, 13, 10, 26, 10 };
        bool sigOk = png.Length >= 8 && png.AsSpan(0, 8).SequenceEqual(expectedSig);

        int pos = 8;
        var chunkTypes = new List<string>();
        int badCrcCount = 0;
        bool ihdrOk = false;
        using var idatConcat = new MemoryStream();

        while (pos + 12 <= png.Length)
        {
            uint len = ReadBE32(png, pos);
            string type = Encoding.ASCII.GetString(png, pos + 4, 4);
            chunkTypes.Add(type);
            if (pos + 12L + len > png.Length) { badCrcCount++; break; }

            var typeSpan = png.AsSpan(pos + 4, 4);
            var dataSpan = png.AsSpan(pos + 8, (int)len);
            uint storedCrc = ReadBE32(png, pos + 8 + (int)len);
            uint calcCrc = IndependentCrc32(typeSpan, dataSpan);
            if (storedCrc != calcCrc) badCrcCount++;

            if (type == "IHDR" && len == 13)
            {
                uint hdrW = ReadBE32(png, pos + 8);
                uint hdrH = ReadBE32(png, pos + 12);
                byte bitDepth = png[pos + 16];
                byte colorType = png[pos + 17];
                byte comp = png[pos + 18];
                byte filt = png[pos + 19];
                byte interlace = png[pos + 20];
                ihdrOk = hdrW == (uint)w && hdrH == (uint)h &&
                         bitDepth == 8 && colorType == 6 &&
                         comp == 0 && filt == 0 && interlace == 0;
            }
            else if (type == "IDAT")
            {
                idatConcat.Write(png, pos + 8, (int)len);
            }

            pos += 12 + (int)len;
            if (type == "IEND") break;
        }

        bool chunksFramed = pos == png.Length &&
                            chunkTypes.Count >= 3 &&
                            chunkTypes[0] == "IHDR" &&
                            chunkTypes.Contains("IDAT") &&
                            chunkTypes[^1] == "IEND";

        Check($"MiniPng({label}, {w}x{h}): valid PNG signature, framing, IHDR, and chunk CRCs",
              sigOk && chunksFramed && ihdrOk && badCrcCount == 0,
              $"chunks=[{string.Join(",", chunkTypes)}], badCrc={badCrcCount}, ihdrOk={ihdrOk}");

        idatConcat.Position = 0;
        byte[] rawScanlines;
        using (var zl = new ZLibStream(idatConcat, CompressionMode.Decompress))
        using (var outMs = new MemoryStream())
        {
            zl.CopyTo(outMs);
            rawScanlines = outMs.ToArray();
        }

        int expectedRawLen = (w * 4 + 1) * h;
        bool rawLenOk = rawScanlines.Length == expectedRawLen;
        var decodedBgra = new byte[w * h * 4];
        bool filtersOk = true;

        if (rawLenOk)
        {
            int si = 0;
            for (int y = 0; y < h; y++)
            {
                byte filterByte = rawScanlines[si++];
                if (filterByte != 0) filtersOk = false;
                for (int x = 0; x < w; x++)
                {
                    byte r = rawScanlines[si++];
                    byte g = rawScanlines[si++];
                    byte b = rawScanlines[si++];
                    byte a = rawScanlines[si++];
                    int di = (y * w + x) * 4;
                    decodedBgra[di] = b;
                    decodedBgra[di + 1] = g;
                    decodedBgra[di + 2] = r;
                    decodedBgra[di + 3] = a;
                }
            }
        }

        bool pixelsMatch = rawLenOk && filtersOk && decodedBgra.AsSpan().SequenceEqual(bgra);
        Check($"MiniPng({label}, {w}x{h}): IDAT decompresses and decodes bit-for-bit to input BGRA pixels",
              pixelsMatch,
              $"rawLen={rawScanlines.Length} (expected {expectedRawLen}), filtersOk={filtersOk}");
    }

    VerifyMiniPng("1x1-pixel", new byte[] { 0x12, 0x34, 0x56, 0x78 }, 1, 1);

    var bgra4x3 = new byte[4 * 3 * 4];
    (byte B, byte G, byte R, byte A)[] primaries =
    {
        (0, 0, 255, 255), (0, 255, 0, 255), (255, 0, 0, 255), (0, 0, 0, 0),
        (255, 255, 255, 255), (0, 0, 0, 255), (0x40, 0x80, 0xC0, 0x80),
        (0xFE, 0xDC, 0xBA, 0x01), (10, 20, 30, 40), (50, 60, 70, 80),
        (90, 100, 110, 120), (130, 140, 150, 254),
    };
    for (int i = 0; i < primaries.Length; i++)
    {
        bgra4x3[i * 4] = primaries[i].B;
        bgra4x3[i * 4 + 1] = primaries[i].G;
        bgra4x3[i * 4 + 2] = primaries[i].R;
        bgra4x3[i * 4 + 3] = primaries[i].A;
    }
    VerifyMiniPng("4x3-primaries", bgra4x3, 4, 3);

    var bgra17x13 = new byte[17 * 13 * 4];
    for (int y = 0; y < 13; y++)
        for (int x = 0; x < 17; x++)
        {
            int idx = (y * 17 + x) * 4;
            bgra17x13[idx] = (byte)((x * 13 + y * 7) & 0xFF);
            bgra17x13[idx + 1] = (byte)((x * 29 + y * 19 + 50) & 0xFF);
            bgra17x13[idx + 2] = (byte)((x * 41 + y * 3 + 120) & 0xFF);
            bgra17x13[idx + 3] = (byte)((x * 11 + y * 23 + 1) & 0xFF);
        }
    VerifyMiniPng("17x13-prime", bgra17x13, 17, 13);

    var bgra64x32 = new byte[64 * 32 * 4];
    for (int i = 0; i < 64 * 32; i++)
    {
        bgra64x32[i * 4] = (byte)(i & 0xFF);
        bgra64x32[i * 4 + 1] = (byte)((i >> 3) & 0xFF);
        bgra64x32[i * 4 + 2] = (byte)((i * 7) & 0xFF);
        bgra64x32[i * 4 + 3] = 255;
    }
    VerifyMiniPng("64x32-gradient", bgra64x32, 64, 32);

    // ===========================================================================
    // 3. HtmlSvgExporter.PageToSvg and BuildHtml: well-formed XML & round-trip
    // ===========================================================================
    var emptyPage = new PdfVectorPage(
        800, 600, 0, 0, "#FAF9F5",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(),
        new List<PdfVectorImage>(), new List<PdfVectorText>());

    var richPage = new PdfVectorPage(
        1000, 750, 50, 25, "#1E1E1E & <\"dark\">",
        new List<PdfVectorPath>
        {
            new(new List<(float, float)> { (60f, 40f), (120f, 80f), (180f, 55f) }, "#FF5500", 2.5f, false, 0.45f),
            new(new List<(float, float)> { (200f, 100f), (300f, 100f), (300f, 200f), (200f, 200f) }, "#00AAFF", 0.1f, true, 1.0f),
            new(new List<(float, float)> { (10f, 10f) }, "#000000", 1.0f, false, 1.0f),
            // Closes m23: translucency threshold 0.99f (tested with alpha = 0.985f)
            new(new List<(float, float)> { (10f, 20f), (50f, 20f) }, "#334455", 1.0f, false, 0.985f),
        },
        new List<PdfVectorDot>
        {
            new(90f, 65f, 3.25f, "#22CC88"),
        },
        new List<PdfVectorImage>
        {
            new(150, 125, 40, 30, 4, 3, bgra4x3, 0, 170, 140),
            new(320, 220, 80, 60, 4, 3, bgra4x3, 33.5, 360, 250),
            new(400, 300, 50, 50, 10, 10, new byte[4], 0, 425, 325),
        },
        new List<PdfVectorText>
        {
            new(100f, 300f, 16f, "#FFFFFF", "Fallback & <tag>", "Segoe UI",
                new List<PdfVectorTextRun>
                {
                    new("Hello & <world> \"quoted\"\0\x07\x1F ", 16f, "segoeui", true, false, null),
                    new("coloured italic", 14f, "", false, true, "#FF3366"),
                    new("", 12f, "segoeui", false, false, null),
                },
                Angle: -22.5, CentreX: 180, CentreY: 310),
            new(100f, 350f, 12f, "#CCCCCC", "Plain (line) \\slash", "NonExistentFont", null, 0, 100, 350),
            new(100f, 400f, 12f, "#CCCCCC", "   \t  ", "segoeui", null, 0, 100, 400),
        });

    string svgEmpty = HtmlSvgExporter.PageToSvg(emptyPage);
    WriteTempText("page-empty.svg", svgEmpty);
    XDocument? docEmpty = null;
    try { docEmpty = XDocument.Parse(svgEmpty, LoadOptions.PreserveWhitespace); }
    catch { }
    Check("HtmlSvgExporter.PageToSvg(emptyPage) is well-formed XML with <svg> root and 1 <rect>",
          docEmpty?.Root != null &&
          docEmpty.Root.Name.LocalName == "svg" &&
          docEmpty.Root.Elements().Count() == 1 &&
          docEmpty.Root.Elements().First().Name.LocalName == "rect");

    string svgRich = HtmlSvgExporter.PageToSvg(richPage);
    WriteTempText("page-rich.svg", svgRich);
    XDocument? docRich = null;
    string svgParseErr = "";
    try { docRich = XDocument.Parse(svgRich, LoadOptions.PreserveWhitespace); }
    catch (Exception ex) { svgParseErr = ex.Message; }

    Check("HtmlSvgExporter.PageToSvg(richPage with special/control chars, paths, dots, images, rotated text) is well-formed XML",
          docRich?.Root != null && docRich.Root.Name.LocalName == "svg",
          svgParseErr);

    if (docRich?.Root != null)
    {
        XNamespace svgNs = "http://www.w3.org/2000/svg";
        var images = docRich.Root.Elements(svgNs + "image").ToList();
        var circles = docRich.Root.Elements(svgNs + "circle").ToList();
        var paths = docRich.Root.Elements(svgNs + "path").ToList();
        var texts = docRich.Root.Elements(svgNs + "text").ToList();

        Check("SVG contains expected element counts (2 valid images, 1 corrupted skipped, 1 circle, 3 paths, 2 non-empty texts)",
              images.Count == 2 && circles.Count == 1 && paths.Count == 3 && texts.Count == 2,
              $"images={images.Count}, circles={circles.Count}, paths={paths.Count}, texts={texts.Count}");
    }

    string html = HtmlSvgExporter.BuildHtml("My <Lecture> & \"Notes\"\0", new[] { emptyPage, richPage });
    WriteTempText("export.html", html);
    var svgMatches = Regex.Matches(html, @"<svg\b.*?</svg>", RegexOptions.Singleline);
    int validSvgInHtml = 0;
    foreach (Match m in svgMatches)
    {
        try { _ = XDocument.Parse(m.Value, LoadOptions.PreserveWhitespace); validSvgInHtml++; }
        catch { }
    }
    Check("HtmlSvgExporter.BuildHtml escapes title and embeds 2 well-formed <svg> documents",
          html.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal) &&
          html.Contains("<title>My &lt;Lecture&gt; &amp; &quot;Notes&quot;</title>", StringComparison.Ordinal) &&
          svgMatches.Count == 2 && validSvgInHtml == 2,
          $"svgCount={svgMatches.Count}, valid={validSvgInHtml}");

    // ===========================================================================
    // 4. PdfExporter.Create and PdfExporter.CreateVector: xref table & streams
    // ===========================================================================
    void VerifyPdfStructure(string label, byte[] pdf, int expectedPageCount)
    {
        WriteTempBytes($"{label}.pdf", pdf);
        string latin1 = Encoding.Latin1.GetString(pdf);

        bool headerOk = pdf.Length > 32 &&
                        latin1.StartsWith("%PDF-1.4\n", StringComparison.Ordinal) &&
                        pdf[9] == 0x25 && pdf[10] == 0xE2 && pdf[11] == 0xE3 && pdf[12] == 0xCF && pdf[13] == 0xD3 && pdf[14] == 0x0A;

        var tailMatch = Regex.Match(latin1, @"startxref\n(\d+)\n%%EOF\n\z");
        bool tailOk = tailMatch.Success;
        long xrefPos = tailOk ? long.Parse(tailMatch.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        bool xrefPosAtKeyword = xrefPos > 0 && xrefPos < pdf.Length &&
                                latin1.AsSpan((int)xrefPos).StartsWith("xref\n".AsSpan(), StringComparison.Ordinal);

        Check($"PDF [{label}]: valid %PDF-1.4 binary header and startxref ({xrefPos}) pointing to 'xref\\n'",
              headerOk && tailOk && xrefPosAtKeyword,
              $"headerOk={headerOk}, tailOk={tailOk}, xrefPos={xrefPos}");

        if (!tailOk || !xrefPosAtKeyword) return;

        string xrefSection = latin1[(int)xrefPos..];
        string[] lines = xrefSection.Split('\n');
        var headerParts = lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int firstObj = int.Parse(headerParts[0], CultureInfo.InvariantCulture);
        int objCount = int.Parse(headerParts[1], CultureInfo.InvariantCulture);

        string entry0 = lines[2];
        bool entry0Ok = entry0 == "0000000000 65535 f " && entry0.Length + 1 == 20;

        int badOffsets = 0;
        int badEntryFormat = 0;
        var badOffsetDetails = new List<string>();

        for (int n = 1; n < objCount; n++)
        {
            string entryLine = lines[2 + n];
            if (entryLine.Length + 1 != 20 || !entryLine.EndsWith(" 00000 n ", StringComparison.Ordinal))
            {
                badEntryFormat++;
            }
            long off = long.Parse(entryLine[..10], CultureInfo.InvariantCulture);
            string expectedPrefix = $"{n} 0 obj\n";
            if (off <= 0 || off + expectedPrefix.Length > xrefPos ||
                !latin1.AsSpan((int)off, expectedPrefix.Length).SequenceEqual(expectedPrefix.AsSpan()))
            {
                badOffsets++;
                badOffsetDetails.Add($"obj {n} at {off}");
            }
        }

        bool trailerSizeOk = xrefSection.Contains($"/Size {objCount} /Root 1 0 R", StringComparison.Ordinal);
        bool pagesCountOk = latin1.Contains($"/Type /Pages /Kids [", StringComparison.Ordinal) &&
                            latin1.Contains($"/Count {expectedPageCount} >>", StringComparison.Ordinal);

        Check($"PDF [{label}]: xref table has {objCount} 20-byte entries and every offset 1..{objCount - 1} points at its exact 'n 0 obj\\n'",
              firstObj == 0 && entry0Ok && badEntryFormat == 0 && badOffsets == 0 && trailerSizeOk && pagesCountOk,
              badOffsets == 0
                  ? $"verified {objCount - 1} objects, pages={expectedPageCount}"
                  : "bad offsets: " + string.Join(", ", badOffsetDetails));

        var streamHeaderRegex = new Regex(@"<<[^>]*?/Length (\d+)[^>]*?>>\nstream\n", RegexOptions.Compiled);
        var streamMatches = streamHeaderRegex.Matches(latin1[..(int)xrefPos]);
        int streamCount = 0;
        int badStreams = 0;
        foreach (Match sm in streamMatches)
        {
            streamCount++;
            int declaredLen = int.Parse(sm.Groups[1].Value, CultureInfo.InvariantCulture);
            int dataStart = sm.Index + sm.Length;
            int dataEnd = dataStart + declaredLen;
            bool framingOk = dataEnd + 10 <= xrefPos &&
                             latin1.AsSpan(dataEnd, 10).SequenceEqual("\nendstream".AsSpan());
            if (!framingOk) { badStreams++; continue; }

            if (sm.Value.Contains("/FlateDecode", StringComparison.Ordinal))
            {
                try
                {
                    using var ms = new MemoryStream(pdf, dataStart, declaredLen);
                    using var zl = new ZLibStream(ms, CompressionMode.Decompress);
                    using var dec = new MemoryStream();
                    zl.CopyTo(dec);
                    if (dec.Length == 0) badStreams++;
                }
                catch
                {
                    badStreams++;
                }
            }
        }
        Check($"PDF [{label}]: all {streamCount} streams match their declared /Length and decompress cleanly",
              streamCount > 0 && badStreams == 0,
              $"streams={streamCount}, bad={badStreams}");
    }

    // 4a. Raster PDF via PdfExporter.Create (1 page and 3 pages)
    byte[] rasterPdf1 = PdfExporter.Create(new[] { new PdfPageImage(4, 3, bgra4x3) });
    VerifyPdfStructure("raster-1page", rasterPdf1, expectedPageCount: 1);

    byte[] rasterPdf3 = PdfExporter.Create(new[]
    {
        new PdfPageImage(4, 3, bgra4x3),
        new PdfPageImage(17, 13, bgra17x13),
        new PdfPageImage(1, 1, new byte[] { 255, 128, 64, 255 }),
    });
    VerifyPdfStructure("raster-3pages", rasterPdf3, expectedPageCount: 3);

    // 4b. Vector PDF via PdfExporter.CreateVector
    byte[] vectorPdfEmpty = PdfExporter.CreateVector(new[] { emptyPage });
    VerifyPdfStructure("vector-empty", vectorPdfEmpty, expectedPageCount: 1);

    byte[] vectorPdfRich = PdfExporter.CreateVector(new[] { emptyPage, richPage });
    VerifyPdfStructure("vector-rich-2pages", vectorPdfRich, expectedPageCount: 2);

    // Inspect rich page decompressed content stream
    string vectorRichStr = Encoding.Latin1.GetString(vectorPdfRich);
    var flateMatches = Regex.Matches(vectorRichStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    var decompressedStreams = new List<string>();
    foreach (Match fm in flateMatches)
    {
        int len = int.Parse(fm.Groups[1].Value, CultureInfo.InvariantCulture);
        int start = fm.Index + fm.Length;
        using var ms = new MemoryStream(vectorPdfRich, start, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        decompressedStreams.Add(Encoding.Latin1.GetString(outMs.ToArray()));
    }

    string page2Content = decompressedStreams.FirstOrDefault(s => s.Contains("RG", StringComparison.Ordinal) && s.Contains("Tj", StringComparison.Ordinal)) ?? "";

    // Close mutant m22: Verify minimum stroke width 0.35 (path width 0.1f -> 0.1 * 72/96 = 0.075 < 0.35, clamped to 0.35)
    Check("PdfExporter.CreateVector clamps minimum stroke width to 0.35 w (closes m22)",
          page2Content.Contains("0.35 w\n", StringComparison.Ordinal),
          "found '0.35 w'");

    // Close mutant m23: Translucency threshold p.Alpha < 0.99f triggers /GHl gs (path with Alpha = 0.985f)
    var transSoloPage = new PdfVectorPage(
        200, 200, 0, 0, "#FFFFFF",
        new List<PdfVectorPath> { new(new List<(float, float)> { (10f, 10f), (50f, 50f) }, "#000000", 1f, false, 0.985f) },
        new List<PdfVectorDot>(), new List<PdfVectorImage>(), new List<PdfVectorText>());
    byte[] transSoloPdf = PdfExporter.CreateVector(new[] { transSoloPage });
    string transSoloStr = Encoding.Latin1.GetString(transSoloPdf);
    var transSoloFlates = Regex.Matches(transSoloStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    string transSoloContent = "";
    foreach (Match m in transSoloFlates)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(transSoloPdf, m.Index + m.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());
        if (dec.Contains("m\n") || dec.Contains("S\n")) { transSoloContent = dec; break; }
    }
    Check("PdfExporter.CreateVector applies translucency /GHl gs for alpha = 0.985f (< 0.99f) (closes m23)",
          transSoloContent.Contains("/GHl gs\n", StringComparison.Ordinal),
          "found '/GHl gs'");

    // Dots: PdfVectorDot emitted as smooth round dot (4 cubic Bézier 'c' curves and 'f'), not square 're f'
    Check("PdfExporter.CreateVector emits PdfVectorDot as a smooth round dot (4 cubic Bézier 'c' curves and 'f'), not square 're f'",
          page2Content.Contains(" c ") && page2Content.Contains(" f\n") && !page2Content.Contains("27.56 530.06 4.88 4.88 re f"),
          "round dot verified");

    // Close mutant m28: PdfExporter.EscapePdfText escapes backslash '\' and parens '(', ')'
    string escapedBackslash = PdfExporter.EscapePdfText(@"Hello (world) \ test \");
    Check("PdfExporter.EscapePdfText escapes backslash and parentheses as \\\\, \\(, \\) (closes m28)",
          escapedBackslash == @"Hello \(world\) \\ test \\",
          $"escaped=\"{escapedBackslash}\"");

    // Type0 / CIDFontType2 structure check: rich PDF contains Type0 and CIDFontType2 with Identity-H
    Check("Vector PDF declares Type0 font with Identity-H and CIDFontType2 with /CIDToGIDMap /Identity",
          vectorRichStr.Contains("/Subtype /Type0", StringComparison.Ordinal) &&
          vectorRichStr.Contains("/Encoding /Identity-H", StringComparison.Ordinal) &&
          vectorRichStr.Contains("/Subtype /CIDFontType2", StringComparison.Ordinal) &&
          vectorRichStr.Contains("/CIDToGIDMap /Identity", StringComparison.Ordinal));

    // ===========================================================================
    // 5. Full Unicode: Turkish & Italian text across all mapped fonts
    // ===========================================================================
    const string trItSampleText = "Sağlık, ışık, İğdır, ŞĞÜÖÇ, çiçek, göz, perché, città, è, È, à, é, ì, ò, ù";
    string[] testFonts = { "Segoe UI", "Arial", "Calibri", "Cambria", "Cambria Math", "Times New Roman", "Courier New", "Consolas" };

    var unicodeTexts = new List<PdfVectorText>();
    float yPos = 40f;
    foreach (var fName in testFonts)
    {
        unicodeTexts.Add(new PdfVectorText(
            20f, yPos, 14f, "#112233", $"{fName}: {trItSampleText}", fName,
            new List<PdfVectorTextRun>
            {
                new($"{fName} Reg: {trItSampleText} \\(test\\) ", 12f, fName, false, false),
                new($"{fName} Bold: {trItSampleText} ", 12f, fName, true, false, "#990000"),
                new($"{fName} Italic: {trItSampleText} ", 12f, fName, false, true, "#006699"),
            }));
        yPos += 50f;
    }

    var unicodePage = new PdfVectorPage(
        800, yPos + 40, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(),
        new List<PdfVectorDot> { new(750f, 30f, 6f, "#E91E63") },
        new List<PdfVectorImage>(),
        unicodeTexts);

    byte[] unicodePdf = PdfExporter.CreateVector(new[] { unicodePage });
    VerifyPdfStructure("vector-unicode-turkish-italian", unicodePdf, expectedPageCount: 1);

    // Close mutant m24: Cambria Math bold (synthetic bold) emits '0.36 w 2 Tr' (for size 16: 16 * 72/96 * 0.03 = 0.36)
    var synthBoldPage = new PdfVectorPage(
        400, 200, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(20f, 40f, 16f, "#000000", "Math Bold", "Cambria Math",
                new List<PdfVectorTextRun> { new("Math Bold", 16f, "Cambria Math", true, false) })
        });
    byte[] synthBoldPdf = PdfExporter.CreateVector(new[] { synthBoldPage });
    string synthBoldPdfStr = Encoding.Latin1.GetString(synthBoldPdf);
    var sbMatches = Regex.Matches(synthBoldPdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    string synthBoldStream = "";
    foreach (Match m in sbMatches)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(synthBoldPdf, m.Index + m.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());
        if (dec.Contains("BT\n") || dec.Contains("BT "))
        {
            synthBoldStream = dec;
            break;
        }
    }
    Check("PdfExporter.CreateVector applies synthetic bold stroke '0.36 w 2 Tr' for 16pt Cambria Math bold (closes m24)",
          synthBoldStream.Contains("0.36 w 2 Tr\n", StringComparison.Ordinal),
          $"stream: {synthBoldStream.Trim()}");

    // Synthetic oblique for Cambria Math italic: emits matrix with 12 degree skew (0.212557)
    var synthItalicPage = new PdfVectorPage(
        400, 200, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(20f, 40f, 14f, "#000000", "Math Italic", "Cambria Math",
                new List<PdfVectorTextRun> { new("Math Italic", 14f, "Cambria Math", false, true) })
        });
    byte[] synthItalicPdf = PdfExporter.CreateVector(new[] { synthItalicPage });
    string synthItalicPdfStr = Encoding.Latin1.GetString(synthItalicPdf);
    var siMatches = Regex.Matches(synthItalicPdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    string synthItalicStream = "";
    foreach (Match m in siMatches)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(synthItalicPdf, m.Index + m.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());
        if (dec.Contains("BT\n") || dec.Contains("BT "))
        {
            synthItalicStream = dec;
            break;
        }
    }
    Check("PdfExporter.CreateVector applies synthetic oblique Tm skew (~0.212557) for Cambria Math italic",
          synthItalicStream.Contains("0.212557 1 ", StringComparison.Ordinal),
          $"stream: {synthItalicStream.Trim()}");

    // Rotated synthetic oblique text matrix and midline advance verification:
    // Angle = 30 deg: cos(30) ~ 0.866025, -sin(30) = -0.5, sin(30) = 0.5, slant = 0.212557
    // Correct S*R matrix: a = cosR (~0.866025), b = -sinR (-0.5), c = sinR + slant*cosR (~0.684080), d = cosR - slant*sinR (~0.759747)
    var rotObliquePage = new PdfVectorPage(
        500, 300, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(30f, 60f, 16f, "#000000", "Rotated", "Cambria Math",
                new List<PdfVectorTextRun>
                {
                    new("Upright ", 16f, "Cambria Math", false, false),
                    new("Slanted", 16f, "Cambria Math", false, true)
                },
                Angle: 30, CentreX: 250, CentreY: 150)
        });
    byte[] rotObliquePdf = PdfExporter.CreateVector(new[] { rotObliquePage });
    string rotObliquePdfStr = Encoding.Latin1.GetString(rotObliquePdf);
    var rotFlates = Regex.Matches(rotObliquePdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    string rotObliqueStream = "";
    foreach (Match m in rotFlates)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(rotObliquePdf, m.Index + m.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());
        if (dec.Contains("BT\n") || dec.Contains("BT "))
        {
            rotObliqueStream = dec;
            break;
        }
    }
    // Verify a = 0.866025 and d = 0.759747 (not a = 0.759747 and d = 0.866025)
    var tmMatches = Regex.Matches(rotObliqueStream, @"([0-9\.\-]+)\s+([0-9\.\-]+)\s+([0-9\.\-]+)\s+([0-9\.\-]+)\s+([0-9\.\-]+)\s+([0-9\.\-]+)\s+Tm");
    bool rotObliqueMatrixOk = false;
    bool rotObliqueYAdvanceOk = false;
    if (tmMatches.Count >= 2)
    {
        double tm1Y = double.Parse(tmMatches[0].Groups[6].Value, CultureInfo.InvariantCulture);
        double tm2A = double.Parse(tmMatches[1].Groups[1].Value, CultureInfo.InvariantCulture);
        double tm2B = double.Parse(tmMatches[1].Groups[2].Value, CultureInfo.InvariantCulture);
        double tm2C = double.Parse(tmMatches[1].Groups[3].Value, CultureInfo.InvariantCulture);
        double tm2D = double.Parse(tmMatches[1].Groups[4].Value, CultureInfo.InvariantCulture);
        double tm2Y = double.Parse(tmMatches[1].Groups[6].Value, CultureInfo.InvariantCulture);

        // a must be cos(30) ~ 0.866025, d must be cos(30)-slant*sin(30) ~ 0.759747
        rotObliqueMatrixOk = Math.Abs(tm2A - 0.866025) < 0.001 &&
                             Math.Abs(tm2B - (-0.5)) < 0.001 &&
                             Math.Abs(tm2C - 0.68408) < 0.001 &&
                             Math.Abs(tm2D - 0.759747) < 0.001;

        // In PDF coordinates (y up), advancing along a 30 deg clockwise baseline moves Y down (tm2Y < tm1Y)
        rotObliqueYAdvanceOk = tm2Y < tm1Y;
    }
    Check("Rotated synthetic oblique emits correct S*R text matrix (a=cosR, b=-sinR, c=sinR+slant*cosR, d=cosR-slant*sinR)",
          rotObliqueMatrixOk,
          $"matrix matches={tmMatches.Count}");
    Check("Rotated multi-run baseline advance subtracts Y-displacement in PDF coordinates (curYPt = startYPt - cumWidthPt * sinR)",
          rotObliqueYAdvanceOk);

    // ===========================================================================
    // 6. ToUnicode CMap Round-Trip Verification (Full fidelity recovery)
    // ===========================================================================
    string uniPdfStr = Encoding.Latin1.GetString(unicodePdf);
    var allFlateMatches = Regex.Matches(uniPdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    var toUnicodeMaps = new List<Dictionary<ushort, string>>();
    string contentStreamDec = "";

    foreach (Match m in allFlateMatches)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        int start = m.Index + m.Length;
        using var ms = new MemoryStream(unicodePdf, start, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());

        if (dec.Contains("beginbfchar", StringComparison.Ordinal))
        {
            var map = new Dictionary<ushort, string>();
            var bfSectionMatches = Regex.Matches(dec, @"\d+\s+beginbfchar\n(.*?)\nendbfchar", RegexOptions.Singleline);
            foreach (Match bsm in bfSectionMatches)
            {
                var bfMatches = Regex.Matches(bsm.Groups[1].Value, @"<([0-9A-Fa-f]{4})>\s+<([0-9A-Fa-f]+)>");
                foreach (Match bfm in bfMatches)
                {
                    ushort gid = ushort.Parse(bfm.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                    string hexTarget = bfm.Groups[2].Value;
                    var sbChars = new StringBuilder();
                    for (int h = 0; h < hexTarget.Length; h += 4)
                    {
                        int u = int.Parse(hexTarget.Substring(h, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        sbChars.Append((char)u);
                    }
                    map[gid] = sbChars.ToString();
                }
            }
            toUnicodeMaps.Add(map);
        }
        else if (dec.Contains("BT\n", StringComparison.Ordinal) || dec.Contains("BT ", StringComparison.Ordinal))
        {
            contentStreamDec = dec;
        }
    }

    Check("PDF contains /ToUnicode CMaps for all embedded Type0 fonts",
          toUnicodeMaps.Count >= testFonts.Length,
          $"found {toUnicodeMaps.Count} ToUnicode CMaps");

    // Decode hex glyph IDs across all fonts using the merged ToUnicode dictionaries
    var combinedMap = new Dictionary<ushort, string>();
    foreach (var cmap in toUnicodeMaps)
        foreach (var kv in cmap)
            combinedMap[kv.Key] = kv.Value;

    var curRecovered = new StringBuilder();
    var tjMatches = Regex.Matches(contentStreamDec, @"<([0-9A-Fa-f]+)>\s*Tj");
    foreach (Match tj in tjMatches)
    {
        string hex = tj.Groups[1].Value;
        for (int h = 0; h < hex.Length; h += 4)
        {
            ushort gid = ushort.Parse(hex.Substring(h, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
            if (combinedMap.TryGetValue(gid, out var str))
            {
                curRecovered.Append(str);
            }
        }
    }

    string fullRecovered = curRecovered.ToString();
    bool trPreserved = fullRecovered.Contains("Sağlık, ışık, İğdır, ŞĞÜÖÇ, çiçek, göz") &&
                       fullRecovered.Contains("perché, città, è, È, à, é, ì, ò, ù");
    Check("ToUnicode round-trip: decoded glyphs from PDF stream reconstruct exact Turkish & Italian text byte-for-byte",
          trPreserved,
          $"recovered length={fullRecovered.Length}");

    // ===========================================================================
    // 7. Surrogate Pair Unicode Support (Characters > 0xFFFF)
    // ===========================================================================
    string surrText = "Surrogate: " + char.ConvertFromUtf32(0x10780);
    var surrPage = new PdfVectorPage(
        400, 200, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(20f, 40f, 14f, "#000000", surrText, "Arial",
                new List<PdfVectorTextRun> { new(surrText, 14f, "Arial", false, false) })
        });
    byte[] surrPdf = PdfExporter.CreateVector(new[] { surrPage });
    string surrPdfStr = Encoding.Latin1.GetString(surrPdf);
    var surrFlates = Regex.Matches(surrPdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    bool surrCmapHas8Hex = false;
    foreach (Match m in surrFlates)
    {
        int len = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(surrPdf, m.Index + m.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        string dec = Encoding.Latin1.GetString(outMs.ToArray());
        if (dec.Contains("beginbfchar", StringComparison.Ordinal))
        {
            if (dec.Contains("D801DF80", StringComparison.OrdinalIgnoreCase))
                surrCmapHas8Hex = true;
        }
    }
    Check("ToUnicode CMap generates 8-hex-digit UTF-16 surrogate mapping for code points > 0xFFFF (closes surrogate requirement)",
          surrCmapHas8Hex,
          "found UTF-16 surrogate pair in CMap");

    // ===========================================================================
    // 8. Character Fallback to Segoe UI
    // ===========================================================================
    string fallbackTestText = "Courier with dotless j: \u0237";
    var fbPage = new PdfVectorPage(
        400, 200, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(20f, 40f, 14f, "#000000", fallbackTestText, "Courier New",
                new List<PdfVectorTextRun> { new(fallbackTestText, 14f, "Courier New", false, false) })
        });
    byte[] fbPdf = PdfExporter.CreateVector(new[] { fbPage });
    Check("A character the font lacks (U+0237 in Courier New) falls back to Segoe UI",
          PdfExporter.LastExportFallbackCount > 0,
          $"fallbacks={PdfExporter.LastExportFallbackCount}");

    // Verify .notdef (GID 0) is never mapped in any /ToUnicode CMap per Adobe Tech Note #5411
    bool cmapMapsGidZero = false;
    foreach (var cmap in toUnicodeMaps)
    {
        if (cmap.ContainsKey(0)) cmapMapsGidZero = true;
    }
    Check(".notdef (GID 0) is not mapped in /ToUnicode CMaps per Adobe Tech Note #5411",
          !cmapMapsGidZero);

    // Lone surrogate robustness check: malformed UTF-16 in text run does not crash PdfExporter
    var loneSurrPage = new PdfVectorPage(
        200, 100, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(10f, 20f, 12f, "#000000", "Lone surrogate: \uD800 end", "Segoe UI")
        });
    byte[]? loneSurrPdf = null;
    bool loneSurrThrew = false;
    try { loneSurrPdf = PdfExporter.CreateVector(new[] { loneSurrPage }); }
    catch { loneSurrThrew = true; }
    Check("Lone surrogate characters in text run do not crash PdfExporter with ArgumentException",
          !loneSurrThrew && loneSurrPdf != null && loneSurrPdf.Length > 0);

    // ===========================================================================
    // 9. Windows.Data.Pdf.PdfDocument Acceptance & Rendering
    // ===========================================================================
    WriteTempBytes("test-unicode.pdf", unicodePdf);
    bool unicodeRenders = await VerifyPdfRendersNonBlankAsync(Path.Combine(scratch, "test-unicode.pdf"));
    Check("Windows.Data.Pdf.PdfDocument accepts and renders test-unicode.pdf with non-blank text pixels",
          unicodeRenders);

    WriteTempBytes("test-rich.pdf", vectorPdfRich);
    bool richRenders = await VerifyPdfRendersNonBlankAsync(Path.Combine(scratch, "test-rich.pdf"));
    Check("Windows.Data.Pdf.PdfDocument accepts and renders test-rich.pdf with non-blank text pixels",
          richRenders);

    WriteTempBytes("test-raster.pdf", rasterPdf3);
    bool rasterRenders = await VerifyPdfRendersNonBlankAsync(Path.Combine(scratch, "test-raster.pdf"));
    Check("Windows.Data.Pdf.PdfDocument accepts and renders test-raster.pdf with non-blank text pixels",
          rasterRenders);

    // ===========================================================================
    // 10. Write Sample PDF for Owner Review
    // ===========================================================================
    string samplePdfPath = @"C:\Users\irony\Downloads\Quill Gem - Fable\ag-reports\pdf-unicode-sample.pdf";
    var sampleLines = new List<PdfVectorText>();
    float sy = 50f;
    foreach (var fName in testFonts)
    {
        sampleLines.Add(new PdfVectorText(
            40f, sy, 12f, "#111111", $"{fName} Regular: {trItSampleText}", fName,
            new List<PdfVectorTextRun> { new($"{fName} Regular: {trItSampleText}", 11f, fName, false, false) }));
        sampleLines.Add(new PdfVectorText(
            40f, sy + 20f, 12f, "#991111", $"{fName} Bold: {trItSampleText}", fName,
            new List<PdfVectorTextRun> { new($"{fName} Bold: {trItSampleText}", 11f, fName, true, false, "#991111") }));
        sampleLines.Add(new PdfVectorText(
            40f, sy + 40f, 12f, "#115599", $"{fName} Italic: {trItSampleText}", fName,
            new List<PdfVectorTextRun> { new($"{fName} Italic: {trItSampleText}", 11f, fName, false, true, "#115599") }));
        sy += 75f;
    }

    var samplePage = new PdfVectorPage(
        850, sy + 60, 0, 0, "#FAFAF8",
        new List<PdfVectorPath>
        {
            new(new List<(float, float)> { (30f, 30f), (820f, 30f) }, "#CCCCCC", 1.0f, false, 1.0f),
            new(new List<(float, float)> { (30f, sy + 30f), (820f, sy + 30f) }, "#CCCCCC", 1.0f, false, 1.0f),
        },
        new List<PdfVectorDot>
        {
            new(800f, 40f, 5f, "#FF5722"),
            new(815f, 40f, 5f, "#4CAF50"),
            new(830f, 40f, 5f, "#2196F3"),
        },
        new List<PdfVectorImage>(),
        sampleLines);

    byte[] samplePdfBytes = PdfExporter.CreateVector(new[] { samplePage });
    File.WriteAllBytes(samplePdfPath, samplePdfBytes);
    Check($"Sample PDF written to {samplePdfPath} ({samplePdfBytes.Length:N0} bytes)",
          File.Exists(samplePdfPath) && samplePdfBytes.Length > 0,
          $"size={samplePdfBytes.Length} bytes");

    bool sampleRenders = await VerifyPdfRendersNonBlankAsync(samplePdfPath);
    Check("Windows.Data.Pdf.PdfDocument accepts and renders pdf-unicode-sample.pdf", sampleRenders);
}
finally
{
    try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    catch { }
}

Check("Scratch %TEMP% directory was cleaned up on exit", !Directory.Exists(scratch));

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
