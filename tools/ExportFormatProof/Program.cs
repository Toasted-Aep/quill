using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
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
    // 1. FontSubsetter on C:\Windows\Fonts\segoeui.ttf (read-only)
    // ===========================================================================
    const string segoeUiRegularPath = @"C:\Windows\Fonts\segoeui.ttf";
    Check(@"C:\Windows\Fonts\segoeui.ttf exists on disk",
          File.Exists(segoeUiRegularPath));

    string? resolvedSegoe = FontSubsetter.ResolveFontPath("segoeui");
    Check("FontSubsetter.ResolveFontPath(\"segoeui\") resolves to segoeui.ttf",
          resolvedSegoe != null &&
          string.Equals(Path.GetFileName(resolvedSegoe), "segoeui.ttf", StringComparison.OrdinalIgnoreCase),
          $"resolved=\"{resolvedSegoe}\"");

    // SUSPECT: FontNameToFileName maps "Segoe UI" to "segoeuib.ttf" (Segoe UI Bold)
    // instead of "segoeui.ttf" (Segoe UI Regular), and "Cambria" to "cambriab.ttf".
    string? resolvedSegoeUi = FontSubsetter.ResolveFontPath("Segoe UI");
    string? resolvedCambria = FontSubsetter.ResolveFontPath("Cambria");
    Check("SUSPECT: FontSubsetter.ResolveFontPath(\"Segoe UI\") maps to segoeuib.ttf (Bold) instead of segoeui.ttf",
          resolvedSegoeUi != null &&
          string.Equals(Path.GetFileName(resolvedSegoeUi), "segoeuib.ttf", StringComparison.OrdinalIgnoreCase) &&
          resolvedCambria != null &&
          string.Equals(Path.GetFileName(resolvedCambria), "cambriab.ttf", StringComparison.OrdinalIgnoreCase),
          $"Segoe UI->\"{Path.GetFileName(resolvedSegoeUi)}\", Cambria->\"{Path.GetFileName(resolvedCambria)}\"");

    var requestedChars = new HashSet<char>("Quill 2026! ABCWxyz019");
    byte[]? ttfBytes = FontSubsetter.SubsetFont("segoeui", requestedChars);
    Check("FontSubsetter.SubsetFont(\"segoeui\", requestedChars) returns non-empty TTF bytes",
          ttfBytes != null && ttfBytes.Length > 1024,
          $"length={ttfBytes?.Length ?? 0}");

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
            uint end = offset + length;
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

        string[] requiredTags = { "cmap", "head", "hhea", "hmtx", "maxp", "loca", "glyf" };
        bool hasAllRequired = requiredTags.All(t => tables.ContainsKey(t));
        Check("TTF contains all required tables (cmap, head, hhea, hmtx, maxp, loca, glyf)",
              hasAllRequired,
              $"present={string.Join(",", requiredTags.Where(tables.ContainsKey))}");

        // Parse cmap format 4 and verify every requested character maps to a non-zero glyph index < numGlyphs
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
        Check($"Font keeps all {requestedChars.Count} requested glyphs with valid glyph indices in 1..{numGlyphs - 1}",
              missingGlyphs == 0,
              $"missingOrInvalid={missingGlyphs}");

        // Verify GetGlyphWidths returns accurate positive PDF widths (1000 units/em) for all requested chars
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

        // SUSPECT: FontSubsetter.SubsetFont does not strip unused glyphs; it returns the full TTF file
        // unchanged regardless of usedChars.
        long fullFileLen = new FileInfo(segoeUiRegularPath).Length;
        byte[]? oneCharSubset = FontSubsetter.SubsetFont("segoeui", new HashSet<char> { 'A' });
        Check("SUSPECT: FontSubsetter.SubsetFont ignores usedChars and returns the full unmodified TTF file",
              ttfBytes.Length == fullFileLen && oneCharSubset != null && oneCharSubset.Length == fullFileLen,
              $"subsetLen={ttfBytes.Length}, oneCharLen={oneCharSubset?.Length}, fullFileLen={fullFileLen}");

        // SUSPECT: FontSubsetter maps "Cambria Math" to "cambria.ttc" (a TrueType Collection with 'ttcf'
        // header), which GetGlyphWidths cannot parse as a single TTF, falling back to width 600 for all chars.
        if (FontSubsetter.ResolveFontPath("Cambria Math") != null)
        {
            var cambriaMathWidths = FontSubsetter.GetGlyphWidths("Cambria Math", new HashSet<char> { 'W', 'i', 'M', '.' });
            Check("SUSPECT: FontSubsetter.GetGlyphWidths(\"Cambria Math\") fails on cambria.ttc header and falls back to uniform 600 widths",
                  cambriaMathWidths.Values.All(w => w == 600),
                  $"W={cambriaMathWidths['W']}, i={cambriaMathWidths['i']}");
        }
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

        // Decode IDAT zlib stream and reconstruct BGRA pixels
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

    // 2a. 1x1 single pixel
    VerifyMiniPng("1x1-pixel", new byte[] { 0x12, 0x34, 0x56, 0x78 }, 1, 1);

    // 2b. 4x3 primary + alpha pattern
    var bgra4x3 = new byte[4 * 3 * 4];
    (byte B, byte G, byte R, byte A)[] primaries =
    {
        (0, 0, 255, 255),     // opaque red
        (0, 255, 0, 255),     // opaque green
        (255, 0, 0, 255),     // opaque blue
        (0, 0, 0, 0),         // transparent
        (255, 255, 255, 255), // opaque white
        (0, 0, 0, 255),       // opaque black
        (0x40, 0x80, 0xC0, 0x80),
        (0xFE, 0xDC, 0xBA, 0x01),
        (10, 20, 30, 40),
        (50, 60, 70, 80),
        (90, 100, 110, 120),
        (130, 140, 150, 254),
    };
    for (int i = 0; i < primaries.Length; i++)
    {
        bgra4x3[i * 4] = primaries[i].B;
        bgra4x3[i * 4 + 1] = primaries[i].G;
        bgra4x3[i * 4 + 2] = primaries[i].R;
        bgra4x3[i * 4 + 3] = primaries[i].A;
    }
    VerifyMiniPng("4x3-primaries", bgra4x3, 4, 3);

    // 2c. 17x13 prime-dimension pattern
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

    // 2d. 64x32 gradient image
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
        new List<PdfVectorPath>(),
        new List<PdfVectorDot>(),
        new List<PdfVectorImage>(),
        new List<PdfVectorText>());

    var richPage = new PdfVectorPage(
        1000, 750, 50, 25, "#1E1E1E & <\"dark\">",
        new List<PdfVectorPath>
        {
            // Open translucent stroke
            new(new List<(float, float)> { (60f, 40f), (120f, 80f), (180f, 55f) }, "#FF5500", 2.5f, false, 0.45f),
            // Closed opaque polygon with ultra-thin width (< 0.35 clamped to 0.35)
            new(new List<(float, float)> { (200f, 100f), (300f, 100f), (300f, 200f), (200f, 200f) }, "#00AAFF", 0.1f, true, 1.0f),
            // Single-point path (ignored)
            new(new List<(float, float)> { (10f, 10f) }, "#000000", 1.0f, false, 1.0f),
        },
        new List<PdfVectorDot>
        {
            new(90f, 65f, 3.25f, "#22CC88"),
        },
        new List<PdfVectorImage>
        {
            // Unrotated image
            new(150, 125, 40, 30, 4, 3, bgra4x3, 0, 170, 140),
            // Rotated image
            new(320, 220, 80, 60, 4, 3, bgra4x3, 33.5, 360, 250),
            // Corrupted image buffer (too short for PixW*PixH*4) - must be caught without breaking XML
            new(400, 300, 50, 50, 10, 10, new byte[4], 0, 425, 325),
        },
        new List<PdfVectorText>
        {
            // Multi-run text with XML special chars, control chars (\0, \x07, \x1F), bold, italic, custom run colour, and rotation
            new(100f, 300f, 16f, "#FFFFFF", "Fallback & <tag>", "Segoe UI",
                new List<PdfVectorTextRun>
                {
                    new("Hello & <world> \"quoted\"\0\x07\x1F ", 16f, "segoeui", true, false, null),
                    new("coloured italic", 14f, "", false, true, "#FF3366"),
                    new("", 12f, "segoeui", false, false, null), // empty run skipped
                },
                Angle: -22.5, CentreX: 180, CentreY: 310),
            // Single-run fallback (Runs == null)
            new(100f, 350f, 12f, "#CCCCCC", "Plain (line) \\slash", "NonExistentFont", null, 0, 100, 350),
            // Whitespace-only text (skipped)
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

        Check("SVG contains expected element counts (2 valid images, 1 corrupted skipped, 1 circle, 2 paths, 2 non-empty texts)",
              images.Count == 2 && circles.Count == 1 && paths.Count == 2 && texts.Count == 2,
              $"images={images.Count}, circles={circles.Count}, paths={paths.Count}, texts={texts.Count}");

        // Verify embedded base64 data URI in <image> decodes to identical MiniPng bytes
        string href0 = (string?)images[0].Attribute("href") ?? "";
        const string dataPrefix = "data:image/png;base64,";
        byte[] embeddedPng = href0.StartsWith(dataPrefix, StringComparison.Ordinal)
            ? Convert.FromBase64String(href0[dataPrefix.Length..])
            : Array.Empty<byte>();
        Check("SVG <image> data URI base64 payload decodes to exact MiniPng bytes",
              embeddedPng.AsSpan().SequenceEqual(MiniPng.FromBgra(bgra4x3, 4, 3)));

        // Verify rotated image and rotated text carry transform="rotate(...)"
        string? img1Transform = (string?)images[1].Attribute("transform");
        string? text0Transform = (string?)texts[0].Attribute("transform");
        Check("SVG rotated <image> and <text> carry transform=\"rotate(angle cx cy)\" in page-local coordinates",
              img1Transform == "rotate(33.5 310 225)" && text0Transform == "rotate(-22.5 130 285)",
              $"img1=\"{img1Transform}\", text0=\"{text0Transform}\"");

        // Verify XML escaping and control character stripping in <tspan>
        var tspans = texts[0].Elements(svgNs + "tspan").ToList();
        Check("SVG <tspan> strips invalid XML control chars (\\0, \\x07, \\x1F) and preserves '&', '<', '>', '\"'",
              tspans.Count == 2 &&
              tspans[0].Value == "Hello & <world> \"quoted\" " &&
              (string?)tspans[0].Attribute("font-weight") == "bold" &&
              tspans[1].Value == "coloured italic" &&
              (string?)tspans[1].Attribute("font-style") == "italic" &&
              (string?)tspans[1].Attribute("fill") == "#FF3366",
              $"tspan[0]=\"{tspans.ElementAtOrDefault(0)?.Value}\"");
    }

    // BuildHtml wraps multiple pages into standalone HTML with well-formed <svg> blocks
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

        // 1. Header check
        bool headerOk = pdf.Length > 32 &&
                        latin1.StartsWith("%PDF-1.4\n", StringComparison.Ordinal) &&
                        pdf[9] == 0x25 && pdf[10] == 0xE2 && pdf[11] == 0xE3 && pdf[12] == 0xCF && pdf[13] == 0xD3 && pdf[14] == 0x0A;

        // 2. Locate startxref and %%EOF at the tail
        var tailMatch = Regex.Match(latin1, @"startxref\n(\d+)\n%%EOF\n\z");
        bool tailOk = tailMatch.Success;
        long xrefPos = tailOk ? long.Parse(tailMatch.Groups[1].Value, CultureInfo.InvariantCulture) : -1;
        bool xrefPosAtKeyword = xrefPos > 0 && xrefPos < pdf.Length &&
                                latin1.AsSpan((int)xrefPos).StartsWith("xref\n".AsSpan(), StringComparison.Ordinal);

        Check($"PDF [{label}]: valid %PDF-1.4 binary header and startxref ({xrefPos}) pointing to 'xref\\n'",
              headerOk && tailOk && xrefPosAtKeyword,
              $"headerOk={headerOk}, tailOk={tailOk}, xrefPos={xrefPos}");

        if (!tailOk || !xrefPosAtKeyword) return;

        // 3. Parse xref table and verify every single offset points to "{n} 0 obj\n"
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

        // Check trailer /Size and /Count on object 2 (/Type /Pages)
        bool trailerSizeOk = xrefSection.Contains($"/Size {objCount} /Root 1 0 R", StringComparison.Ordinal);
        bool pagesCountOk = latin1.Contains($"/Type /Pages /Kids [", StringComparison.Ordinal) &&
                            latin1.Contains($"/Count {expectedPageCount} >>", StringComparison.Ordinal);

        Check($"PDF [{label}]: xref table has {objCount} 20-byte entries and every offset 1..{objCount - 1} points at its exact 'n 0 obj\\n'",
              firstObj == 0 && entry0Ok && badEntryFormat == 0 && badOffsets == 0 && trailerSizeOk && pagesCountOk,
              badOffsets == 0
                  ? $"verified {objCount - 1} objects, pages={expectedPageCount}"
                  : "bad offsets: " + string.Join(", ", badOffsetDetails));

        // 4. Verify every FlateDecode stream's /Length and ZLib decompression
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
    byte[] rasterPdf1 = PdfExporter.Create(new[]
    {
        new PdfPageImage(4, 3, bgra4x3),
    });
    VerifyPdfStructure("raster-1page", rasterPdf1, expectedPageCount: 1);

    byte[] rasterPdf3 = PdfExporter.Create(new[]
    {
        new PdfPageImage(4, 3, bgra4x3),
        new PdfPageImage(17, 13, bgra17x13),
        new PdfPageImage(1, 1, new byte[] { 255, 128, 64, 255 }),
    });
    VerifyPdfStructure("raster-3pages", rasterPdf3, expectedPageCount: 3);

    // 4b. Vector PDF via PdfExporter.CreateVector (empty page and rich multi-page with embedded TTF font)
    byte[] vectorPdfEmpty = PdfExporter.CreateVector(new[] { emptyPage });
    VerifyPdfStructure("vector-empty", vectorPdfEmpty, expectedPageCount: 1);

    byte[] vectorPdfRich = PdfExporter.CreateVector(new[] { emptyPage, richPage });
    VerifyPdfStructure("vector-rich-2pages", vectorPdfRich, expectedPageCount: 2);

    // Inspect the decompressed content stream of richPage in vectorPdfRich for SUSPECT behaviours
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

    string page2Content = decompressedStreams.FirstOrDefault(s => s.Contains("Hello & <world>", StringComparison.Ordinal)) ?? "";
    Check("Vector PDF content stream contains expected text, bold '2 Tr', and per-run colour switch",
          page2Content.Contains("(Hello & <world> \"quoted\" ) Tj", StringComparison.Ordinal) &&
          page2Content.Contains("2 Tr\n", StringComparison.Ordinal) &&
          page2Content.Contains("(coloured italic) Tj", StringComparison.Ordinal) &&
          page2Content.Contains("1 0.2 0.4 rg 1 0.2 0.4 RG", StringComparison.Ordinal));

    // SUSPECT: PdfExporter.CreateVector emits PdfVectorDot as a square rectangle ("re f") of side 2*r
    // rather than a circle, whereas HtmlSvgExporter.PageToSvg emits a <circle>.
    Check("SUSPECT: PdfExporter.CreateVector emits PdfVectorDot as an axis-aligned square ('re f') instead of a circle",
          page2Content.Contains("27.56 530.06 4.88 4.88 re f", StringComparison.Ordinal),
          "dot emitted with 're f'");

    // SUSPECT: PdfExporter.CreateVector ignores PdfVectorTextRun.Italic (the run with Italic=true
    // is emitted with the upright font "/F0 10.5 Tf (coloured italic) Tj" and an upright Tm matrix).
    Check("SUSPECT: PdfExporter.CreateVector ignores PdfVectorTextRun.Italic and emits upright text",
          page2Content.Contains("/F0 10.5 Tf (coloured italic) Tj", StringComparison.Ordinal));

    // SUSPECT: PdfExporter.EscapePdfText allows Latin-1/WinAnsi chars 128..255 (only replacing c > 255
    // with '?'), but line 429 encodes the content stream with 7-bit Encoding.ASCII.GetBytes, turning
    // every character in 128..255 (e.g. 'é', 'ü', 'ç') into '?'.
    var latin1Page = new PdfVectorPage(
        400, 300, 0, 0, "#FFFFFF",
        new List<PdfVectorPath>(),
        new List<PdfVectorDot>(),
        new List<PdfVectorImage>(),
        new List<PdfVectorText>
        {
            new(20f, 40f, 14f, "#000000", "Café résumé", "Helvetica", null, 0, 20, 40),
        });
    byte[] latin1Pdf = PdfExporter.CreateVector(new[] { latin1Page });
    string latin1PdfStr = Encoding.Latin1.GetString(latin1Pdf);
    var lm = Regex.Match(latin1PdfStr, @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n");
    string latin1Stream = "";
    if (lm.Success)
    {
        int len = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
        using var ms = new MemoryStream(latin1Pdf, lm.Index + lm.Length, len);
        using var zl = new ZLibStream(ms, CompressionMode.Decompress);
        using var outMs = new MemoryStream();
        zl.CopyTo(outMs);
        latin1Stream = Encoding.Latin1.GetString(outMs.ToArray());
    }
    Check("SUSPECT: PdfExporter.CreateVector encodes content stream with 7-bit ASCII, replacing WinAnsi chars 128..255 ('é') with '?'",
          latin1Stream.Contains("(Caf? r?sum?) Tj", StringComparison.Ordinal),
          $"stream snippet: {latin1Stream.Trim()}");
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
