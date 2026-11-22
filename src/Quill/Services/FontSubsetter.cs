using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace Quill.Services;

public record ResolvedFont(
    string FilePath,
    int FaceIndex,
    string PostScriptName,
    string FamilyName,
    bool IsSyntheticBold,
    bool IsSyntheticItalic);

public class FontSubsetInfo
{
    public byte[] FontBytes { get; set; } = Array.Empty<byte>();
    public string PostScriptName { get; set; } = "";
    public string FamilyName { get; set; } = "";
    public ushort UnitsPerEm { get; set; } = 2048;
    public short Ascent { get; set; } = 800;
    public short Descent { get; set; } = -200;
    public short CapHeight { get; set; } = 800;
    public int[] FontBBox { get; set; } = { -1000, -1000, 2000, 2000 };
    public short ItalicAngle { get; set; } = 0;
    public bool IsFixedPitch { get; set; }
    public bool IsItalic { get; set; }
    public bool IsSymbolic { get; set; }
    public bool IsSyntheticBold { get; set; }
    public bool IsSyntheticItalic { get; set; }
    public Dictionary<int, ushort> CodePointToGid { get; set; } = new();
    public Dictionary<ushort, int> GidToWidth { get; set; } = new();
    public Dictionary<ushort, string> GidToUnicodeHex { get; set; } = new();
}

public static class FontSubsetter
{
    // Family -> (Regular, Bold, Italic, BoldItalic)
    // Cambria uses cambria.ttc face 0; Cambria Math uses cambria.ttc face 1.
    private static readonly Dictionary<string, (string Reg, string? Bold, string? Italic, string? BoldItalic)> FontFamilies =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["Segoe UI"] = ("segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf"),
            ["segoeui"] = ("segoeui.ttf", "segoeuib.ttf", "segoeuii.ttf", "segoeuiz.ttf"),
            ["Arial"] = ("arial.ttf", "arialbd.ttf", "ariali.ttf", "arialbi.ttf"),
            ["Calibri"] = ("calibri.ttf", "calibrib.ttf", "calibrii.ttf", "calibriz.ttf"),
            ["Cambria"] = ("cambria.ttc", "cambriab.ttf", "cambriai.ttf", "cambriaz.ttf"),
            ["Cambria Math"] = ("cambria.ttc", null, null, null),
            ["Times New Roman"] = ("times.ttf", "timesbd.ttf", "timesi.ttf", "timesbi.ttf"),
            ["Courier New"] = ("cour.ttf", "courbd.ttf", "couri.ttf", "courbi.ttf"),
            ["Consolas"] = ("consola.ttf", "consolab.ttf", "consolai.ttf", "consolaz.ttf"),
            ["Lora"] = ("Lora-Regular.ttf", "Lora-Bold.ttf", "Lora-Italic.ttf", "Lora-BoldItalic.ttf"),
        };

    private static readonly Dictionary<string, string> FontNameToFileName = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Lora"] = "Lora-Regular.ttf",
        ["Calibri"] = "calibri.ttf",
        ["Arial"] = "arial.ttf",
        ["Cambria Math"] = "cambria.ttc",
        ["Cambria"] = "cambria.ttc",
        ["Times New Roman"] = "times.ttf",
        ["Courier New"] = "cour.ttf",
        ["Consolas"] = "consola.ttf",
        ["Segoe UI"] = "segoeui.ttf",
        ["segoeui"] = "segoeui.ttf"
    };

    internal static bool IsInvisibleKeepOnCopy(int codePoint) =>
        (codePoint >= 0x200B && codePoint <= 0x200F) ||
        (codePoint >= 0x2060 && codePoint <= 0x2064) ||
        codePoint == 0xFEFF ||
        (codePoint >= 0xFE00 && codePoint <= 0xFE0F) ||
        (codePoint >= 0xE0100 && codePoint <= 0xE01EF);

    internal static string ToUtf16Hex(int codePoint)
    {
        if (codePoint <= 0xFFFF)
        {
            return $"{codePoint:X4}";
        }
        string s = char.ConvertFromUtf32(codePoint);
        return $"{(int)s[0]:X4}{(int)s[1]:X4}";
    }

    public static string? ResolveFontPath(string fontFamily) =>
        ResolveFontPath(fontFamily, bold: false, italic: false);

    public static string? ResolveFontPath(string fontFamily, bool bold, bool italic)
    {
        var resolved = ResolveFont(fontFamily, bold, italic);
        return resolved?.FilePath;
    }

    public static ResolvedFont? ResolveFont(string fontFamily, bool bold = false, bool italic = false)
    {
        string[] fontDirs =
        {
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                         "Microsoft", "Windows", "Fonts")
        };

        if (FontFamilies.TryGetValue(fontFamily, out var spec))
        {
            string? targetFile = null;
            bool synthBold = false, synthItalic = false;

            if (bold && italic)
            {
                if (spec.BoldItalic != null) targetFile = spec.BoldItalic;
                else if (spec.Bold != null) { targetFile = spec.Bold; synthItalic = true; }
                else if (spec.Italic != null) { targetFile = spec.Italic; synthBold = true; }
                else { targetFile = spec.Reg; synthBold = true; synthItalic = true; }
            }
            else if (bold)
            {
                if (spec.Bold != null) targetFile = spec.Bold;
                else { targetFile = spec.Reg; synthBold = true; }
            }
            else if (italic)
            {
                if (spec.Italic != null) targetFile = spec.Italic;
                else { targetFile = spec.Reg; synthItalic = true; }
            }
            else
            {
                targetFile = spec.Reg;
            }

            string? foundPath = null;
            if (targetFile != null)
            {
                foreach (var dir in fontDirs)
                {
                    var p = Path.Combine(dir, targetFile);
                    if (File.Exists(p)) { foundPath = p; break; }
                }
            }

            // Fallback to regular if styled file not on disk
            if (foundPath == null && spec.Reg != null)
            {
                foreach (var dir in fontDirs)
                {
                    var p = Path.Combine(dir, spec.Reg);
                    if (File.Exists(p))
                    {
                        foundPath = p;
                        if (bold) synthBold = true;
                        if (italic) synthItalic = true;
                        break;
                    }
                }
            }

            if (foundPath != null)
            {
                int faceIdx = 0;
                string faceName = fontFamily;
                if (foundPath.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase))
                {
                    faceIdx = PickTtcFaceIndex(foundPath, fontFamily);
                }
                return new ResolvedFont(foundPath, faceIdx, faceName.Replace(" ", ""), fontFamily, synthBold, synthItalic);
            }
        }

        // Generic fallback search
        foreach (var dir in fontDirs)
        {
            if (FontNameToFileName.TryGetValue(fontFamily, out var fileName))
            {
                var p = Path.Combine(dir, fileName);
                if (File.Exists(p))
                {
                    int faceIdx = p.EndsWith(".ttc", StringComparison.OrdinalIgnoreCase) ? PickTtcFaceIndex(p, fontFamily) : 0;
                    return new ResolvedFont(p, faceIdx, fontFamily.Replace(" ", ""), fontFamily, bold, italic);
                }
            }

            var tryPath = Path.Combine(dir, fontFamily + ".ttf");
            if (File.Exists(tryPath)) return new ResolvedFont(tryPath, 0, fontFamily.Replace(" ", ""), fontFamily, bold, italic);
        }

        foreach (var dir in fontDirs)
        {
            try
            {
                foreach (var f in Directory.GetFiles(dir, "*.ttf"))
                {
                    var name = Path.GetFileNameWithoutExtension(f);
                    if (name.Contains(fontFamily, StringComparison.OrdinalIgnoreCase))
                    {
                        return new ResolvedFont(f, 0, fontFamily.Replace(" ", ""), fontFamily, bold, italic);
                    }
                }
            }
            catch { }
        }

        return null;
    }

    private static int PickTtcFaceIndex(string ttcPath, string requestedFamily)
    {
        try
        {
            using var fs = new FileStream(ttcPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var reader = new BigEndianReader(fs);
            string tag = reader.ReadTag();
            if (tag != "ttcf") return 0;
            reader.ReadUInt32(); // version
            uint numFonts = reader.ReadUInt32();
            var offsets = new uint[numFonts];
            for (int i = 0; i < numFonts; i++) offsets[i] = reader.ReadUInt32();

            for (int i = 0; i < numFonts; i++)
            {
                fs.Position = offsets[i];
                reader.ReadUInt32(); // sfnt
                ushort numTables = reader.ReadUInt16();
                reader.ReadUInt16(); reader.ReadUInt16(); reader.ReadUInt16();
                uint nameOffset = 0;
                for (int t = 0; t < numTables; t++)
                {
                    string tTag = reader.ReadTag();
                    reader.ReadUInt32();
                    uint tOff = reader.ReadUInt32();
                    reader.ReadUInt32();
                    if (tTag == "name") { nameOffset = tOff; break; }
                }

                if (nameOffset != 0)
                {
                    fs.Position = nameOffset;
                    reader.ReadUInt16(); // format
                    ushort count = reader.ReadUInt16();
                    ushort stringOffset = reader.ReadUInt16();
                    long storage = nameOffset + stringOffset;

                    for (int r = 0; r < count; r++)
                    {
                        fs.Position = nameOffset + 6 + r * 12;
                        ushort platformId = reader.ReadUInt16();
                        ushort encodingId = reader.ReadUInt16();
                        reader.ReadUInt16(); // lang
                        ushort nameId = reader.ReadUInt16();
                        ushort length = reader.ReadUInt16();
                        ushort offset = reader.ReadUInt16();

                        if (nameId is 1 or 4) // Family or Full name
                        {
                            fs.Position = storage + offset;
                            byte[] raw = new byte[length];
                            fs.ReadExactly(raw, 0, length);
                            string val = (platformId == 3 || platformId == 0)
                                ? Encoding.BigEndianUnicode.GetString(raw)
                                : Encoding.Latin1.GetString(raw);

                            if (string.Equals(val.Trim(), requestedFamily.Trim(), StringComparison.OrdinalIgnoreCase))
                                return i;
                        }
                    }
                }
            }
        }
        catch { }

        // Default: if Cambria Math requested, face 1, else 0
        return requestedFamily.Contains("Math", StringComparison.OrdinalIgnoreCase) ? 1 : 0;
    }

    /// <summary>
    /// Subsets the TTF font by keeping only used characters (plus glyph 0 and composite components).
    /// </summary>
    public static byte[]? SubsetFont(string fontFamily, HashSet<char> usedChars)
    {
        var resolved = ResolveFont(fontFamily, bold: false, italic: false);
        if (resolved == null) return null;

        var codePoints = new HashSet<int>();
        foreach (var c in usedChars) codePoints.Add(c);

        var subset = CreateSubset(resolved, codePoints);
        return subset?.FontBytes;
    }

    /// <summary>
    /// Gets glyph widths in PDF units (1000 units per EM).
    /// </summary>
    public static Dictionary<char, int> GetGlyphWidths(string fontFamily, HashSet<char> chars)
    {
        var widths = new Dictionary<char, int>();
        var resolved = ResolveFont(fontFamily, bold: false, italic: false);
        if (resolved == null)
        {
            foreach (var c in chars) widths[c] = IsInvisibleKeepOnCopy(c) ? 0 : 600;
            return widths;
        }

        try
        {
            var ttf = TrueTypeFont.Load(resolved.FilePath, resolved.FaceIndex);
            foreach (var c in chars)
            {
                if (IsInvisibleKeepOnCopy(c))
                {
                    widths[c] = 0;
                    continue;
                }
                ushort gid = ttf.GetGlyphId(c);
                widths[c] = ttf.GetPdfWidth(gid);
            }
        }
        catch
        {
            foreach (var c in chars) widths[c] = IsInvisibleKeepOnCopy(c) ? 0 : 600;
        }

        return widths;
    }

    public static FontSubsetInfo? CreateSubset(ResolvedFont resolved, IEnumerable<int> codePoints) =>
        CreateSubset(resolved, codePoints, null);

    internal static FontSubsetInfo? CreateSubset(ResolvedFont resolved, IEnumerable<int> codePoints, TrueTypeFont? preloadedTtf)
    {
        try
        {
            var ttf = preloadedTtf ?? TrueTypeFont.Load(resolved.FilePath, resolved.FaceIndex);
            if (!ttf.HasTrueTypeOutlines) return null;
            return ttf.BuildSubset(resolved, codePoints);
        }
        catch
        {
            return null;
        }
    }
}

internal class TrueTypeFont
{
    public uint SfntVersion { get; private set; } = 0x00010000;
    public ushort UnitsPerEm { get; private set; } = 2048;
    public short XMin { get; private set; } = -1000;
    public short YMin { get; private set; } = -1000;
    public short XMax { get; private set; } = 2000;
    public short YMax { get; private set; } = 2000;
    public short Ascender { get; private set; } = 800;
    public short Descender { get; private set; } = -200;
    public short LineGap { get; private set; } = 0;
    public ushort NumberOfHMetrics { get; private set; } = 0;
    public ushort NumGlyphs { get; private set; } = 0;
    public short IndexToLocFormat { get; private set; } = 1;
    public string PostScriptName { get; private set; } = "";
    public string FamilyName { get; private set; } = "";
    public short CapHeight { get; private set; } = 800;
    public short ItalicAngle { get; private set; } = 0;
    public bool IsFixedPitch { get; private set; }
    public bool IsItalic { get; private set; }
    public bool IsSymbolic { get; private set; }

    public bool HasTrueTypeOutlines =>
        SfntVersion != 0x4F54544Fu && // not 'OTTO' (CFF OpenType)
        _tables.ContainsKey("glyf") &&
        _tables.ContainsKey("loca") &&
        !_tables.ContainsKey("CFF ") &&
        !_tables.ContainsKey("CFF2");

    private readonly byte[] _rawFontData;
    private readonly Dictionary<string, (uint Offset, uint Length)> _tables = new(StringComparer.Ordinal);
    private (ushort Advance, short Lsb)[] _hmetrics;
    private uint[] _glyphOffsets;
    private readonly List<(int Start, int End, ushort Delta, ushort RangeOff, long Addr)> _cmapFmt4 = new();
    private readonly List<(uint Start, uint End, uint StartGid)> _cmapFmt12 = new();

    private TrueTypeFont(byte[] rawFontData)
    {
        _rawFontData = rawFontData;
        _hmetrics = Array.Empty<(ushort, short)>();
        _glyphOffsets = Array.Empty<uint>();
    }

    public static TrueTypeFont Load(string filePath, int faceIndex)
    {
        byte[] fileBytes = File.ReadAllBytes(filePath);
        var ttf = new TrueTypeFont(fileBytes);
        ttf.Parse(faceIndex);
        return ttf;
    }

    private void Parse(int faceIndex)
    {
        if (_rawFontData.Length < 12) return;
        uint fontStart = 0;
        string sig = ReadTag(_rawFontData, 0);
        if (sig == "ttcf")
        {
            uint numFonts = ReadU32(_rawFontData, 8);
            if (faceIndex < 0 || faceIndex >= numFonts) faceIndex = 0;
            if (12 + faceIndex * 4 + 4 > _rawFontData.Length) return;
            fontStart = ReadU32(_rawFontData, (int)(12 + faceIndex * 4));
        }
        if ((long)fontStart + 12 > _rawFontData.Length) return;

        SfntVersion = ReadU32(_rawFontData, (int)fontStart);
        ushort numTables = ReadU16(_rawFontData, (int)fontStart + 4);
        int tableDir = (int)fontStart + 12;
        for (int i = 0; i < numTables; i++)
        {
            int off = tableDir + i * 16;
            if (off + 16 > _rawFontData.Length) break;
            string tag = ReadTag(_rawFontData, off);
            uint tOff = ReadU32(_rawFontData, off + 8);
            uint tLen = ReadU32(_rawFontData, off + 12);
            _tables[tag] = (tOff, tLen);
        }

        ushort macStyle = 0;
        // head
        if (_tables.TryGetValue("head", out var headRec) && (long)headRec.Offset + 54 <= _rawFontData.Length)
        {
            int h = (int)headRec.Offset;
            UnitsPerEm = ReadU16(_rawFontData, h + 18);
            if (UnitsPerEm == 0) UnitsPerEm = 2048;
            XMin = ReadI16(_rawFontData, h + 36);
            YMin = ReadI16(_rawFontData, h + 38);
            XMax = ReadI16(_rawFontData, h + 40);
            YMax = ReadI16(_rawFontData, h + 42);
            macStyle = ReadU16(_rawFontData, h + 44);
            IndexToLocFormat = ReadI16(_rawFontData, h + 50);
        }

        // hhea
        if (_tables.TryGetValue("hhea", out var hheaRec) && (long)hheaRec.Offset + 36 <= _rawFontData.Length)
        {
            int hh = (int)hheaRec.Offset;
            Ascender = ReadI16(_rawFontData, hh + 4);
            Descender = ReadI16(_rawFontData, hh + 6);
            LineGap = ReadI16(_rawFontData, hh + 8);
            NumberOfHMetrics = ReadU16(_rawFontData, hh + 34);
        }

        // maxp
        if (_tables.TryGetValue("maxp", out var maxpRec) && (long)maxpRec.Offset + 6 <= _rawFontData.Length)
        {
            NumGlyphs = ReadU16(_rawFontData, (int)maxpRec.Offset + 4);
        }

        // hmtx
        var hmetricsList = new (ushort Advance, short Lsb)[NumGlyphs];
        if (_tables.TryGetValue("hmtx", out var hmtxRec) && NumberOfHMetrics > 0)
        {
            int hOff = (int)hmtxRec.Offset;
            ushort lastAdvance = 0;
            for (int i = 0; i < NumGlyphs; i++)
            {
                if (i < NumberOfHMetrics && hOff + i * 4 + 4 <= _rawFontData.Length)
                {
                    ushort adv = ReadU16(_rawFontData, hOff + i * 4);
                    short lsb = ReadI16(_rawFontData, hOff + i * 4 + 2);
                    lastAdvance = adv;
                    hmetricsList[i] = (adv, lsb);
                }
                else if (hOff + NumberOfHMetrics * 4 + (i - NumberOfHMetrics) * 2 + 2 <= _rawFontData.Length)
                {
                    // Fallback to (numberOfHMetrics - 1)
                    short lsb = ReadI16(_rawFontData, hOff + NumberOfHMetrics * 4 + (i - NumberOfHMetrics) * 2);
                    hmetricsList[i] = (lastAdvance, lsb);
                }
                else
                {
                    hmetricsList[i] = (lastAdvance, 0);
                }
            }
        }
        _hmetrics = hmetricsList;

        // loca
        var glyphOffsetsList = new uint[NumGlyphs + 1];
        if (_tables.TryGetValue("loca", out var locaRec))
        {
            int lOff = (int)locaRec.Offset;
            for (int i = 0; i <= NumGlyphs; i++)
            {
                if (IndexToLocFormat == 0 && lOff + i * 2 + 2 <= _rawFontData.Length)
                    glyphOffsetsList[i] = (uint)(ReadU16(_rawFontData, lOff + i * 2) * 2);
                else if (IndexToLocFormat != 0 && lOff + i * 4 + 4 <= _rawFontData.Length)
                    glyphOffsetsList[i] = ReadU32(_rawFontData, lOff + i * 4);
            }
        }
        _glyphOffsets = glyphOffsetsList;

        // cmap
        bool hasUnicodeCmap = false;
        bool hasSymbolCmap = false;
        if (_tables.TryGetValue("cmap", out var cmapRec) && (long)cmapRec.Offset + 4 <= _rawFontData.Length)
        {
            int cOff = (int)cmapRec.Offset;
            ushort subTables = ReadU16(_rawFontData, cOff + 2);
            for (int i = 0; i < subTables; i++)
            {
                if (cOff + 4 + i * 8 + 8 > _rawFontData.Length) break;
                ushort plat = ReadU16(_rawFontData, cOff + 4 + i * 8);
                ushort enc = ReadU16(_rawFontData, cOff + 6 + i * 8);
                uint subOff = ReadU32(_rawFontData, cOff + 8 + i * 8);
                int sPos = (int)(cOff + subOff);
                if (sPos + 2 > _rawFontData.Length) continue;
                ushort fmt = ReadU16(_rawFontData, sPos);

                if (plat == 3 && enc == 0) hasSymbolCmap = true;
                if (plat == 0 || (plat == 3 && (enc == 1 || enc == 10))) hasUnicodeCmap = true;

                if (fmt == 4 && (plat == 0 || (plat == 3 && enc == 1)) && _cmapFmt4.Count == 0 && sPos + 14 <= _rawFontData.Length)
                {
                    ushort segCount = (ushort)(ReadU16(_rawFontData, sPos + 6) / 2);
                    int endCountPos = sPos + 14;
                    int startCountPos = endCountPos + segCount * 2 + 2;
                    int idDeltaPos = startCountPos + segCount * 2;
                    int idRangeOffsetPos = idDeltaPos + segCount * 2;
                    if (idRangeOffsetPos + segCount * 2 <= _rawFontData.Length)
                    {
                        for (int s = 0; s < segCount; s++)
                        {
                            ushort endC = ReadU16(_rawFontData, endCountPos + s * 2);
                            ushort startC = ReadU16(_rawFontData, startCountPos + s * 2);
                            short delta = (short)ReadU16(_rawFontData, idDeltaPos + s * 2);
                            ushort rangeOff = ReadU16(_rawFontData, idRangeOffsetPos + s * 2);
                            long addr = idRangeOffsetPos + s * 2;
                            _cmapFmt4.Add((startC, endC, (ushort)delta, rangeOff, addr));
                        }
                    }
                }
                else if (fmt == 12 && (plat == 0 || (plat == 3 && enc == 10)) && _cmapFmt12.Count == 0 && sPos + 16 <= _rawFontData.Length)
                {
                    uint nGroups = ReadU32(_rawFontData, sPos + 12);
                    for (int g = 0; g < nGroups; g++)
                    {
                        if (sPos + 16 + g * 12 + 12 > _rawFontData.Length) break;
                        uint sC = ReadU32(_rawFontData, sPos + 16 + g * 12);
                        uint eC = ReadU32(_rawFontData, sPos + 20 + g * 12);
                        uint sG = ReadU32(_rawFontData, sPos + 24 + g * 12);
                        _cmapFmt12.Add((sC, eC, sG));
                    }
                }
            }
        }
        IsSymbolic = hasSymbolCmap && !hasUnicodeCmap;

        // name
        if (_tables.TryGetValue("name", out var nameRec) && (long)nameRec.Offset + 6 <= _rawFontData.Length)
        {
            int nOff = (int)nameRec.Offset;
            ushort count = ReadU16(_rawFontData, nOff + 2);
            ushort strOff = ReadU16(_rawFontData, nOff + 4);
            int storage = nOff + strOff;
            for (int r = 0; r < count; r++)
            {
                int recPos = nOff + 6 + r * 12;
                if (recPos + 12 > _rawFontData.Length) break;
                ushort plat = ReadU16(_rawFontData, recPos);
                ushort enc = ReadU16(_rawFontData, recPos + 2);
                ushort nameId = ReadU16(_rawFontData, recPos + 6);
                ushort len = ReadU16(_rawFontData, recPos + 8);
                ushort off = ReadU16(_rawFontData, recPos + 10);

                if (nameId is 1 or 6 && (long)storage + off + len <= _rawFontData.Length)
                {
                    byte[] raw = new byte[len];
                    Array.Copy(_rawFontData, storage + off, raw, 0, len);
                    string val = (plat == 3 || plat == 0)
                        ? Encoding.BigEndianUnicode.GetString(raw)
                        : Encoding.Latin1.GetString(raw);
                    string trimmed = val.Trim();

                    if (nameId == 6 && !string.IsNullOrEmpty(trimmed) && (plat == 3 || string.IsNullOrEmpty(PostScriptName)))
                        PostScriptName = trimmed;
                    if (nameId == 1 && !string.IsNullOrEmpty(trimmed) && (plat == 3 || string.IsNullOrEmpty(FamilyName)))
                        FamilyName = trimmed;
                }
            }
        }

        // OS/2
        ushort fsSelection = 0;
        if (_tables.TryGetValue("OS/2", out var os2Rec) && (long)os2Rec.Offset + 64 <= _rawFontData.Length)
        {
            fsSelection = ReadU16(_rawFontData, (int)os2Rec.Offset + 62);
            if (os2Rec.Length >= 90 && (long)os2Rec.Offset + 90 <= _rawFontData.Length)
                CapHeight = ReadI16(_rawFontData, (int)os2Rec.Offset + 88);
        }

        // post
        if (_tables.TryGetValue("post", out var postRec) && (long)postRec.Offset + 8 <= _rawFontData.Length)
        {
            short mantissa = ReadI16(_rawFontData, (int)postRec.Offset + 4);
            ItalicAngle = mantissa;
            if (postRec.Length >= 16 && (long)postRec.Offset + 16 <= _rawFontData.Length)
                IsFixedPitch = ReadU32(_rawFontData, (int)postRec.Offset + 12) != 0;
        }

        IsItalic = ItalicAngle != 0 || (macStyle & 2) != 0 || (fsSelection & 1) != 0;

        if (string.IsNullOrEmpty(PostScriptName)) PostScriptName = FamilyName.Replace(" ", "");
        if (string.IsNullOrEmpty(PostScriptName)) PostScriptName = "CustomFont";
    }

    public ushort GetGlyphId(int codePoint)
    {
        if (codePoint > 0xFFFF && _cmapFmt12.Count > 0)
        {
            uint cp = (uint)codePoint;
            foreach (var g in _cmapFmt12)
            {
                if (cp >= g.Start && cp <= g.End)
                    return (ushort)(g.StartGid + (cp - g.Start));
            }
            return 0;
        }

        if (codePoint <= 0xFFFF && _cmapFmt4.Count > 0)
        {
            ushort code = (ushort)codePoint;
            foreach (var seg in _cmapFmt4)
            {
                if (code >= seg.Start && code <= seg.End)
                {
                    if (seg.RangeOff == 0)
                    {
                        return (ushort)((code + seg.Delta) & 0xFFFF);
                    }
                    long glyphIdAddr = seg.Addr + seg.RangeOff + (code - seg.Start) * 2;
                    if (glyphIdAddr + 2 <= _rawFontData.Length)
                    {
                        ushort rawGid = ReadU16(_rawFontData, (int)glyphIdAddr);
                        if (rawGid != 0) return (ushort)((rawGid + seg.Delta) & 0xFFFF);
                    }
                    return 0;
                }
            }
        }

        // Check Format 12 if Format 4 did not match or for code points > 0xFFFF
        if (_cmapFmt12.Count > 0)
        {
            uint cp = (uint)codePoint;
            foreach (var g in _cmapFmt12)
            {
                if (cp >= g.Start && cp <= g.End)
                    return (ushort)(g.StartGid + (cp - g.Start));
            }
        }

        return 0;
    }

    public ushort GetAdvanceWidth(ushort glyphId)
    {
        if (glyphId < NumberOfHMetrics && glyphId < _hmetrics.Length)
            return _hmetrics[glyphId].Advance;
        if (NumberOfHMetrics > 0 && _hmetrics.Length >= NumberOfHMetrics)
            return _hmetrics[NumberOfHMetrics - 1].Advance;
        return 1000;
    }

    public short GetLsb(ushort glyphId)
    {
        if (glyphId < _hmetrics.Length)
            return _hmetrics[glyphId].Lsb;
        return 0;
    }

    public int GetPdfWidth(ushort glyphId)
    {
        ushort adv = GetAdvanceWidth(glyphId);
        return (int)Math.Round((double)adv * 1000.0 / UnitsPerEm);
    }

    public HashSet<ushort> GetCompositeComponents(ushort glyphId)
    {
        var components = new HashSet<ushort>();
        if (!_tables.TryGetValue("glyf", out var glyfRec)) return components;
        if (glyphId >= _glyphOffsets.Length - 1) return components;

        uint off = _glyphOffsets[glyphId];
        uint nextOff = _glyphOffsets[glyphId + 1];
        if (nextOff <= off) return components; // empty

        int gStart = (int)(glyfRec.Offset + off);
        if (gStart + 2 > _rawFontData.Length) return components;
        short numContours = ReadI16(_rawFontData, gStart);
        if (numContours >= 0) return components; // simple

        const ushort ARG_1_AND_2_ARE_WORDS = 0x0001;
        const ushort WE_HAVE_A_SCALE = 0x0008;
        const ushort MORE_COMPONENTS = 0x0020;
        const ushort WE_HAVE_AN_X_AND_Y_SCALE = 0x0040;
        const ushort WE_HAVE_A_TWO_BY_TWO = 0x0080;

        int pos = gStart + 10;
        bool more = true;
        while (more && pos + 4 <= gStart + (int)(nextOff - off))
        {
            ushort flags = ReadU16(_rawFontData, pos);
            ushort compGid = ReadU16(_rawFontData, pos + 2);
            components.Add(compGid);
            pos += 4;
            if ((flags & ARG_1_AND_2_ARE_WORDS) != 0) pos += 4;
            else pos += 2;
            if ((flags & WE_HAVE_A_SCALE) != 0) pos += 2;
            else if ((flags & WE_HAVE_AN_X_AND_Y_SCALE) != 0) pos += 4;
            else if ((flags & WE_HAVE_A_TWO_BY_TWO) != 0) pos += 8;
            more = (flags & MORE_COMPONENTS) != 0;
        }

        return components;
    }

    public FontSubsetInfo? BuildSubset(ResolvedFont resolved, IEnumerable<int> requestedCodePoints)
    {
        if (!HasTrueTypeOutlines) return null;

        // 1. Gather distinct valid Unicode code points and required source glyph IDs (0 is always included)
        var distinctCodePoints = new List<int>();
        var seenCps = new HashSet<int>();
        foreach (var cp in requestedCodePoints)
        {
            if (cp < 0 || cp > 0x10FFFF || (cp >= 0xD800 && cp <= 0xDFFF)) continue;
            if (seenCps.Add(cp)) distinctCodePoints.Add(cp);
        }
        distinctCodePoints.Sort();

        var requiredGids = new HashSet<ushort> { 0 };
        var cpToOldGid = new Dictionary<int, ushort>();
        var cpsByOldGid = new Dictionary<ushort, List<int>>();
        var invisibleCps = new List<int>();

        foreach (var cp in distinctCodePoints)
        {
            if (FontSubsetter.IsInvisibleKeepOnCopy(cp))
            {
                invisibleCps.Add(cp);
                continue;
            }
            ushort gid = GetGlyphId(cp);
            cpToOldGid[cp] = gid;
            requiredGids.Add(gid);
            if (gid != 0)
            {
                if (!cpsByOldGid.TryGetValue(gid, out var list))
                {
                    list = new List<int>();
                    cpsByOldGid[gid] = list;
                }
                list.Add(cp);
            }
        }

        // 2. Closure over composite components
        var queue = new Queue<ushort>(requiredGids);
        while (queue.Count > 0)
        {
            ushort gid = queue.Dequeue();
            foreach (var compGid in GetCompositeComponents(gid))
            {
                if (requiredGids.Add(compGid))
                {
                    queue.Enqueue(compGid);
                }
            }
        }

        // 3. Renumber glyphs: 0 stays 0. Each non-zero code point gets its own subset GID
        //    (duplicating the outline when multiple code points share one source glyph, e.g. U+0020 and U+00A0),
        //    so ToUnicode never collides on shared spaces.
        var oldToNew = new Dictionary<ushort, ushort> { [0] = 0 };
        var newToOld = new List<ushort?> { (ushort)0 };
        var cpToNewGid = new Dictionary<int, ushort>();

        foreach (var cp in distinctCodePoints)
        {
            if (!FontSubsetter.IsInvisibleKeepOnCopy(cp) && cpToOldGid[cp] == 0)
                cpToNewGid[cp] = 0;
        }

        foreach (var oldGid in requiredGids.Where(g => g != 0).OrderBy(g => g))
        {
            ushort canonicalGid = (ushort)newToOld.Count;
            oldToNew[oldGid] = canonicalGid;
            newToOld.Add(oldGid);

            if (cpsByOldGid.TryGetValue(oldGid, out var cps))
            {
                cpToNewGid[cps[0]] = canonicalGid;
                for (int k = 1; k < cps.Count; k++)
                {
                    ushort extraGid = (ushort)newToOld.Count;
                    newToOld.Add(oldGid);
                    cpToNewGid[cps[k]] = extraGid;
                }
            }
        }

        // Synthesize one empty zero-advance subset GID per distinct invisible-kept-on-copy code point.
        foreach (var invCp in invisibleCps)
        {
            ushort invGid = (ushort)newToOld.Count;
            newToOld.Add(null);
            cpToNewGid[invCp] = invGid;
        }

        ushort subsetGlyphCount = (ushort)newToOld.Count;

        // 4. Build glyf and loca tables (32-bit loca)
        _tables.TryGetValue("glyf", out var glyfRec);
        using var newGlyfMs = new MemoryStream();
        uint[] newLoca = new uint[subsetGlyphCount + 1];

        for (int i = 0; i < subsetGlyphCount; i++)
        {
            newLoca[i] = (uint)newGlyfMs.Position;
            if (newToOld[i] is ushort oldGid && oldGid < _glyphOffsets.Length - 1)
            {
                uint gOff = _glyphOffsets[oldGid];
                uint gLen = _glyphOffsets[oldGid + 1] - gOff;
                if (gLen > 0 && glyfRec.Offset + gOff + gLen <= _rawFontData.Length)
                {
                    byte[] gBytes = new byte[gLen];
                    Array.Copy(_rawFontData, (int)(glyfRec.Offset + gOff), gBytes, 0, (int)gLen);

                    short numContours = ReadI16(gBytes, 0);
                    if (numContours < 0) // Composite: rewrite component indices
                    {
                        const ushort ARG_1_AND_2_ARE_WORDS = 0x0001;
                        const ushort WE_HAVE_A_SCALE = 0x0008;
                        const ushort MORE_COMPONENTS = 0x0020;
                        const ushort WE_HAVE_AN_X_AND_Y_SCALE = 0x0040;
                        const ushort WE_HAVE_A_TWO_BY_TWO = 0x0080;

                        int pos = 10;
                        bool more = true;
                        while (more && pos + 4 <= gBytes.Length)
                        {
                            ushort flags = ReadU16(gBytes, pos);
                            ushort compOldGid = ReadU16(gBytes, pos + 2);
                            ushort compNewGid = oldToNew.TryGetValue(compOldGid, out var nGid) ? nGid : (ushort)0;
                            gBytes[pos + 2] = (byte)(compNewGid >> 8);
                            gBytes[pos + 3] = (byte)(compNewGid & 0xFF);
                            pos += 4;
                            if ((flags & ARG_1_AND_2_ARE_WORDS) != 0) pos += 4;
                            else pos += 2;
                            if ((flags & WE_HAVE_A_SCALE) != 0) pos += 2;
                            else if ((flags & WE_HAVE_AN_X_AND_Y_SCALE) != 0) pos += 4;
                            else if ((flags & WE_HAVE_A_TWO_BY_TWO) != 0) pos += 8;
                            more = (flags & MORE_COMPONENTS) != 0;
                        }
                    }

                    newGlyfMs.Write(gBytes, 0, gBytes.Length);
                    if (newGlyfMs.Position % 2 != 0) newGlyfMs.WriteByte(0); // 2-byte align
                }
            }
        }
        newLoca[subsetGlyphCount] = (uint)newGlyfMs.Position;
        byte[] glyfTableBytes = newGlyfMs.ToArray();

        // 32-bit loca table bytes
        byte[] locaTableBytes = new byte[(subsetGlyphCount + 1) * 4];
        for (int i = 0; i <= subsetGlyphCount; i++)
        {
            WriteU32(locaTableBytes, i * 4, newLoca[i]);
        }

        // 5. Build hmtx table
        byte[] hmtxTableBytes = new byte[subsetGlyphCount * 4];
        for (int i = 0; i < subsetGlyphCount; i++)
        {
            ushort adv = 0;
            short lsb = 0;
            if (newToOld[i] is ushort oldGid)
            {
                adv = GetAdvanceWidth(oldGid);
                lsb = GetLsb(oldGid);
            }
            WriteU16(hmtxTableBytes, i * 4, adv);
            WriteI16(hmtxTableBytes, i * 4 + 2, lsb);
        }

        // 6. Build maxp table
        byte[] maxpTableBytes = new byte[32];
        if (_tables.TryGetValue("maxp", out var origMaxp) && origMaxp.Length >= 32)
        {
            Array.Copy(_rawFontData, (int)origMaxp.Offset, maxpTableBytes, 0, 32);
        }
        else
        {
            WriteU32(maxpTableBytes, 0, 0x00010000);
        }
        WriteU16(maxpTableBytes, 4, subsetGlyphCount); // numGlyphs

        // 7. Build hhea table
        byte[] hheaTableBytes = new byte[36];
        if (_tables.TryGetValue("hhea", out var origHhea) && origHhea.Length >= 36)
        {
            Array.Copy(_rawFontData, (int)origHhea.Offset, hheaTableBytes, 0, 36);
        }
        else
        {
            WriteU32(hheaTableBytes, 0, 0x00010000);
            WriteI16(hheaTableBytes, 4, Ascender);
            WriteI16(hheaTableBytes, 6, Descender);
        }
        WriteU16(hheaTableBytes, 34, subsetGlyphCount); // numberOfHMetrics

        // 8. Build head table
        byte[] headTableBytes = new byte[54];
        if (_tables.TryGetValue("head", out var origHead) && origHead.Length >= 54)
        {
            Array.Copy(_rawFontData, (int)origHead.Offset, headTableBytes, 0, 54);
        }
        else
        {
            WriteU32(headTableBytes, 0, 0x00010000);
            WriteU16(headTableBytes, 18, UnitsPerEm);
        }
        WriteU32(headTableBytes, 8, 0); // checkSumAdjustment = 0 initially
        WriteI16(headTableBytes, 50, 1); // indexToLocFormat = 1 (32-bit offsets)

        // 9. Build cmap table (Format 4 Unicode BMP + optional Format 12)
        byte[] cmapTableBytes = BuildCmapTable(distinctCodePoints, cpToNewGid);

        // 10. Assemble font tables in alphabetical order
        var finalTables = new (string Tag, byte[] Data)[]
        {
            ("cmap", cmapTableBytes),
            ("glyf", glyfTableBytes),
            ("head", headTableBytes),
            ("hhea", hheaTableBytes),
            ("hmtx", hmtxTableBytes),
            ("loca", locaTableBytes),
            ("maxp", maxpTableBytes)
        }.OrderBy(t => t.Tag, StringComparer.Ordinal).ToArray();

        ushort numTablesOut = (ushort)finalTables.Length;
        int pPow = 1, log2 = 0;
        while ((pPow << 1) <= numTablesOut) { pPow <<= 1; log2++; }
        ushort searchRange = (ushort)(pPow * 16);
        ushort entrySelector = (ushort)log2;
        ushort rangeShift = (ushort)(numTablesOut * 16 - searchRange);

        using var fontMs = new MemoryStream();
        using var bw = new BigEndianWriter(fontMs);
        bw.WriteUInt32(0x00010000); // sfntVersion
        bw.WriteUInt16(numTablesOut);
        bw.WriteUInt16(searchRange);
        bw.WriteUInt16(entrySelector);
        bw.WriteUInt16(rangeShift);

        // Directory placeholder
        int dirStart = (int)fontMs.Position;
        for (int i = 0; i < numTablesOut; i++)
        {
            bw.WriteTag(finalTables[i].Tag);
            bw.WriteUInt32(0); // checksum
            bw.WriteUInt32(0); // offset
            bw.WriteUInt32((uint)finalTables[i].Data.Length);
        }

        var tableRecords = new (uint Offset, uint Length, uint CheckSum)[numTablesOut];
        int headTableIndex = -1;

        for (int i = 0; i < numTablesOut; i++)
        {
            // Align to 4 bytes
            while (fontMs.Position % 4 != 0) fontMs.WriteByte(0);
            uint tOff = (uint)fontMs.Position;
            byte[] data = finalTables[i].Data;
            fontMs.Write(data, 0, data.Length);
            uint tLen = (uint)data.Length;
            uint chk = CalcTableChecksum(data, finalTables[i].Tag == "head");
            tableRecords[i] = (tOff, tLen, chk);
            if (finalTables[i].Tag == "head") headTableIndex = i;
        }

        // Write directory entries
        for (int i = 0; i < numTablesOut; i++)
        {
            fontMs.Position = dirStart + i * 16 + 4;
            bw.WriteUInt32(tableRecords[i].CheckSum);
            bw.WriteUInt32(tableRecords[i].Offset);
            bw.WriteUInt32(tableRecords[i].Length);
        }

        // Align whole font to 4 bytes
        fontMs.Position = fontMs.Length;
        while (fontMs.Position % 4 != 0) fontMs.WriteByte(0);
        byte[] completeFont = fontMs.ToArray();

        // Compute head.checkSumAdjustment
        uint fontChk = CalcTableChecksum(completeFont, isHead: false);
        uint adjustment = 0xB1B0AFBAu - fontChk;
        if (headTableIndex >= 0)
        {
            uint hOff = tableRecords[headTableIndex].Offset;
            WriteU32(completeFont, (int)hOff + 8, adjustment);
        }

        // 11. Populate FontSubsetInfo
        var info = new FontSubsetInfo
        {
            FontBytes = completeFont,
            PostScriptName = !string.IsNullOrEmpty(PostScriptName) ? PostScriptName : resolved.PostScriptName,
            FamilyName = !string.IsNullOrEmpty(FamilyName) ? FamilyName : resolved.FamilyName,
            UnitsPerEm = UnitsPerEm,
            Ascent = (short)Math.Round((double)Ascender * 1000 / UnitsPerEm),
            Descent = (short)Math.Round((double)Descender * 1000 / UnitsPerEm),
            CapHeight = (short)Math.Round((double)CapHeight * 1000 / UnitsPerEm),
            FontBBox = new[]
            {
                (int)Math.Round((double)XMin * 1000 / UnitsPerEm),
                (int)Math.Round((double)YMin * 1000 / UnitsPerEm),
                (int)Math.Round((double)XMax * 1000 / UnitsPerEm),
                (int)Math.Round((double)YMax * 1000 / UnitsPerEm)
            },
            ItalicAngle = ItalicAngle,
            IsFixedPitch = IsFixedPitch,
            IsItalic = IsItalic,
            IsSymbolic = IsSymbolic,
            IsSyntheticBold = resolved.IsSyntheticBold,
            IsSyntheticItalic = resolved.IsSyntheticItalic
        };

        for (int i = 0; i < subsetGlyphCount; i++)
        {
            info.GidToWidth[(ushort)i] = newToOld[i] is ushort oldGid ? GetPdfWidth(oldGid) : 0;
        }

        foreach (var cp in distinctCodePoints)
        {
            ushort newGid = cpToNewGid[cp];
            info.CodePointToGid[cp] = newGid;
            if (FontSubsetter.IsInvisibleKeepOnCopy(cp) || cpToOldGid[cp] != 0)
            {
                info.GidToUnicodeHex[newGid] = FontSubsetter.ToUtf16Hex(cp);
            }
        }

        return info;
    }

    private static byte[] BuildCmapTable(
        IEnumerable<int> codePoints,
        Dictionary<int, ushort> cpToNewGid)
    {
        var bmpChars = new List<(ushort Code, ushort Gid)>();
        var suppChars = new List<(uint Code, ushort Gid)>();

        foreach (var cp in codePoints.Distinct().OrderBy(c => c))
        {
            ushort newGid = cpToNewGid[cp];
            if (cp <= 0xFFFF)
                bmpChars.Add(((ushort)cp, newGid));
            else
                suppChars.Add(((uint)cp, newGid));
        }

        // Format 4: 1 segment per BMP char + 0xFFFF sentinel
        ushort segCount = (ushort)(bmpChars.Count + 1);
        int pPow = 1, log2 = 0;
        while ((pPow << 1) <= segCount) { pPow <<= 1; log2++; }
        ushort searchRange = (ushort)(pPow * 2);
        ushort entrySelector = (ushort)log2;
        ushort rangeShift = (ushort)(segCount * 2 - searchRange);

        ushort fmt4Len = (ushort)(16 + segCount * 8);
        byte[] fmt4 = new byte[fmt4Len];
        WriteU16(fmt4, 0, 4); // format
        WriteU16(fmt4, 2, fmt4Len);
        WriteU16(fmt4, 4, 0); // language
        WriteU16(fmt4, 6, (ushort)(segCount * 2));
        WriteU16(fmt4, 8, searchRange);
        WriteU16(fmt4, 10, entrySelector);
        WriteU16(fmt4, 12, rangeShift);

        int endCodesPos = 14;
        int startCodesPos = endCodesPos + segCount * 2 + 2;
        int idDeltasPos = startCodesPos + segCount * 2;
        int idRangeOffsPos = idDeltasPos + segCount * 2;

        for (int i = 0; i < bmpChars.Count; i++)
        {
            ushort c = bmpChars[i].Code;
            ushort g = bmpChars[i].Gid;
            WriteU16(fmt4, endCodesPos + i * 2, c);
            WriteU16(fmt4, startCodesPos + i * 2, c);
            short delta = (short)(g - c);
            WriteI16(fmt4, idDeltasPos + i * 2, delta);
            WriteU16(fmt4, idRangeOffsPos + i * 2, 0);
        }
        // Sentinel 0xFFFF
        WriteU16(fmt4, endCodesPos + bmpChars.Count * 2, 0xFFFF);
        WriteU16(fmt4, startCodesPos + bmpChars.Count * 2, 0xFFFF);
        WriteI16(fmt4, idDeltasPos + bmpChars.Count * 2, 1);
        WriteU16(fmt4, idRangeOffsPos + bmpChars.Count * 2, 0);

        // Subtable header: 1 or 2 subtables
        bool hasSupp = suppChars.Count > 0;
        ushort numSubTables = (ushort)(hasSupp ? 2 : 1);

        using var ms = new MemoryStream();
        using var bw = new BigEndianWriter(ms);
        bw.WriteUInt16(0); // version
        bw.WriteUInt16(numSubTables);

        uint dirEnd = (uint)(4 + numSubTables * 8);
        uint fmt4Offset = dirEnd;

        // Subtable 0: Platform 3 (Windows), Encoding 1 (Unicode BMP) -> Format 4
        bw.WriteUInt16(3);
        bw.WriteUInt16(1);
        bw.WriteUInt32(fmt4Offset);

        uint fmt12Offset = fmt4Offset + (uint)fmt4.Length;
        if (hasSupp)
        {
            // Subtable 1: Platform 3 (Windows), Encoding 10 (Full Unicode) -> Format 12
            bw.WriteUInt16(3);
            bw.WriteUInt16(10);
            bw.WriteUInt32(fmt12Offset);
        }

        ms.Write(fmt4, 0, fmt4.Length);

        if (hasSupp)
        {
            uint nGroups = (uint)suppChars.Count;
            uint fmt12Len = 16 + nGroups * 12;
            byte[] fmt12 = new byte[fmt12Len];
            WriteU16(fmt12, 0, 12);
            WriteU16(fmt12, 2, 0);
            WriteU32(fmt12, 4, fmt12Len);
            WriteU32(fmt12, 8, 0);
            WriteU32(fmt12, 12, nGroups);

            for (int i = 0; i < suppChars.Count; i++)
            {
                uint c = suppChars[i].Code;
                ushort g = suppChars[i].Gid;
                WriteU32(fmt12, 16 + i * 12, c);
                WriteU32(fmt12, 20 + i * 12, c);
                WriteU32(fmt12, 24 + i * 12, g);
            }
            ms.Write(fmt12, 0, fmt12.Length);
        }

        return ms.ToArray();
    }

    private static uint CalcTableChecksum(byte[] data, bool isHead)
    {
        uint sum = 0;
        int alignedEnd = data.Length & ~3;
        for (int i = 0; i < alignedEnd; i += 4)
        {
            if (isHead && i == 8) continue; // skip checkSumAdjustment
            sum += ReadU32(data, i);
        }
        int rem = data.Length & 3;
        if (rem > 0)
        {
            uint tail = 0;
            for (int i = 0; i < 4; i++)
            {
                tail <<= 8;
                if (i < rem) tail |= data[alignedEnd + i];
            }
            sum += tail;
        }
        return sum;
    }

    private static ushort ReadU16(byte[] b, int off) =>
        (ushort)((b[off] << 8) | b[off + 1]);
    private static short ReadI16(byte[] b, int off) => (short)ReadU16(b, off);
    private static uint ReadU32(byte[] b, int off) =>
        ((uint)b[off] << 24) | ((uint)b[off + 1] << 16) | ((uint)b[off + 2] << 8) | b[off + 3];
    private static string ReadTag(byte[] b, int off) =>
        Encoding.ASCII.GetString(b, off, 4);

    private static void WriteU16(byte[] b, int off, ushort v)
    {
        b[off] = (byte)(v >> 8);
        b[off + 1] = (byte)(v & 0xFF);
    }
    private static void WriteI16(byte[] b, int off, short v) => WriteU16(b, off, (ushort)v);
    private static void WriteU32(byte[] b, int off, uint v)
    {
        b[off] = (byte)(v >> 24);
        b[off + 1] = (byte)((v >> 16) & 0xFF);
        b[off + 2] = (byte)((v >> 8) & 0xFF);
        b[off + 3] = (byte)(v & 0xFF);
    }
}

internal class BigEndianWriter : IDisposable
{
    private readonly Stream _stream;
    public BigEndianWriter(Stream stream) { _stream = stream; }

    public void WriteUInt16(ushort v)
    {
        _stream.WriteByte((byte)(v >> 8));
        _stream.WriteByte((byte)(v & 0xFF));
    }
    public void WriteInt16(short v) => WriteUInt16((ushort)v);

    public void WriteUInt32(uint v)
    {
        _stream.WriteByte((byte)(v >> 24));
        _stream.WriteByte((byte)((v >> 16) & 0xFF));
        _stream.WriteByte((byte)((v >> 8) & 0xFF));
        _stream.WriteByte((byte)(v & 0xFF));
    }

    public void WriteTag(string tag)
    {
        byte[] b = Encoding.ASCII.GetBytes(tag.PadRight(4)[..4]);
        _stream.Write(b, 0, 4);
    }

    public void Dispose() { }
}

internal class BigEndianReader : IDisposable
{
    private readonly Stream _stream;
    public BigEndianReader(Stream stream) { _stream = stream; }

    public ushort ReadUInt16()
    {
        int b1 = _stream.ReadByte();
        int b2 = _stream.ReadByte();
        if (b1 == -1 || b2 == -1) throw new EndOfStreamException();
        return (ushort)((b1 << 8) | b2);
    }

    public short ReadInt16() => (short)ReadUInt16();

    public uint ReadUInt32()
    {
        int b1 = _stream.ReadByte();
        int b2 = _stream.ReadByte();
        int b3 = _stream.ReadByte();
        int b4 = _stream.ReadByte();
        if (b1 == -1 || b2 == -1 || b3 == -1 || b4 == -1) throw new EndOfStreamException();
        return (uint)((b1 << 24) | (b2 << 16) | (b3 << 8) | b4);
    }

    public string ReadTag()
    {
        byte[] bytes = new byte[4];
        _stream.ReadExactly(bytes, 0, 4);
        return Encoding.ASCII.GetString(bytes);
    }

    public void Dispose() => _stream.Dispose();
}
