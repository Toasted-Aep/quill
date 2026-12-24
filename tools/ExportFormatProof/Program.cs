using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Windows.Data.Pdf;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using Quill.Services;

if (args.Length > 0 && args[0] == "--render-worker")
{
    using var stdin = Console.OpenStandardInput();
    using var stdout = Console.OpenStandardOutput();
    byte[] lenBuf = new byte[4];
    byte[] hdr = new byte[20];
    while (true)
    {
        int read = 0;
        while (read < 4)
        {
            int n = stdin.Read(lenBuf, read, 4 - read);
            if (n == 0) return 0;
            read += n;
        }
        int len = BinaryPrimitives.ReadInt32LittleEndian(lenBuf);
        if (len <= 0) return 0;
        byte[] pdf = new byte[len];
        int off = 0;
        while (off < len)
        {
            int n = stdin.Read(pdf, off, len - off);
            if (n == 0) return 0;
            off += n;
        }
        using var pdfMs = new MemoryStream(pdf);
        using var pdfRas = pdfMs.AsRandomAccessStream();
        var doc = await PdfDocument.LoadFromStreamAsync(pdfRas);
        using var page = doc.GetPage(0);
        using var ms = new InMemoryRandomAccessStream();
        await page.RenderToStreamAsync(ms, new PdfPageRenderOptions
        {
            DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * 2)),
            DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * 2))
        });
        GC.KeepAlive(doc);
        GC.KeepAlive(page);
        var dec = await BitmapDecoder.CreateAsync(ms);
        var pixelData = await dec.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8,
            BitmapAlphaMode.Premultiplied,
            new BitmapTransform(),
            ExifOrientationMode.IgnoreExifOrientation,
            ColorManagementMode.DoNotColorManage);
        byte[] px = pixelData.DetachPixelData();
        int w = (int)dec.PixelWidth;
        int h = (int)dec.PixelHeight;
        int maxX = -1, ink = 0;
        for (int y = 0; y < h; y++)
        {
            for (int x = 0; x < w; x++)
            {
                int idx = (y * w + x) * 4;
                if (px[idx] < 240 || px[idx + 1] < 240 || px[idx + 2] < 240)
                {
                    ink++;
                    if (x > maxX) maxX = x;
                }
            }
        }
        GC.KeepAlive(doc);
        GC.KeepAlive(page);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(0, 4), w);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(4, 4), h);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(8, 4), maxX);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(12, 4), ink);
        BinaryPrimitives.WriteInt32LittleEndian(hdr.AsSpan(16, 4), px.Length);
        stdout.Write(hdr, 0, 20);
        stdout.Write(px, 0, px.Length);
        stdout.Flush();
        GC.Collect();
        GC.WaitForPendingFinalizers();
        GC.Collect();
    }
}

int failures = 0;
int skipped = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

void Skip(string label, string detail = "")
{
    log.Add($"SKIPPED {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    skipped++;
}

void SafeStep(string label, Action body)
{
    try
    {
        body();
    }
    catch (Exception ex)
    {
        Check(label, false, $"Exception {ex.GetType().Name}: {ex.Message}");
    }
}

async Task SafeStepAsync(string label, Func<Task> body)
{
    try
    {
        await body();
    }
    catch (Exception ex)
    {
        Check(label, false, $"Exception {ex.GetType().Name}: {ex.Message}");
    }
}

string? explicitSamplePath = null;
for (int ai = 0; ai < args.Length; ai++)
{
    if (args[ai] == "--sample" && ai + 1 < args.Length)
    {
        explicitSamplePath = Path.GetFullPath(args[ai + 1]);
        ai++;
    }
}

// ---------------------------------------------------------------------------
// 0. Strict %TEMP% isolation for any test outputs written to disk
// ---------------------------------------------------------------------------
string tempBase = Path.GetFullPath(Path.GetTempPath());
string scratch = Path.GetFullPath(Path.Combine(tempBase, "quill-export-format-proof", Guid.NewGuid().ToString("N")));

Process? renderWorker = null;
int renderWorkerCount = 0;

void StopRenderWorker()
{
    if (renderWorker == null) return;
    try { renderWorker.StandardInput.Close(); } catch { }
    try { if (!renderWorker.WaitForExit(2000)) renderWorker.Kill(); } catch { }
    renderWorker.Dispose();
    renderWorker = null;
    renderWorkerCount = 0;
}

void EnsureRenderWorker()
{
    if (renderWorker != null && !renderWorker.HasExited && renderWorkerCount < 100) return;
    StopRenderWorker();
    string procPath = Environment.ProcessPath!;
    string entryDll = Assembly.GetEntryAssembly()!.Location;
    var psi = new ProcessStartInfo
    {
        FileName = procPath,
        Arguments = Path.GetFileName(procPath).Equals("dotnet.exe", StringComparison.OrdinalIgnoreCase)
            ? $"\"{entryDll}\" --render-worker"
            : "--render-worker",
        UseShellExecute = false,
        RedirectStandardInput = true,
        RedirectStandardOutput = true,
        CreateNoWindow = true,
    };
    renderWorker = Process.Start(psi) ?? throw new InvalidOperationException("Failed to start render worker");
}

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
            GC.KeepAlive(doc);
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

    // Close mutant m27 & own11: Pin EVERY family x style -> file row of the font map
    var expectedFontRows = new (string Family, bool Bold, bool Italic, string FileName, int FaceIdx, bool SynthBold, bool SynthItalic)[]
    {
        ("Segoe UI", false, false, "segoeui.ttf", 0, false, false),
        ("Segoe UI", true, false, "segoeuib.ttf", 0, false, false),
        ("Segoe UI", false, true, "segoeuii.ttf", 0, false, false),
        ("Segoe UI", true, true, "segoeuiz.ttf", 0, false, false),
        ("segoeui", false, false, "segoeui.ttf", 0, false, false),
        ("segoeui", true, false, "segoeuib.ttf", 0, false, false),
        ("segoeui", false, true, "segoeuii.ttf", 0, false, false),
        ("segoeui", true, true, "segoeuiz.ttf", 0, false, false),
        ("Arial", false, false, "arial.ttf", 0, false, false),
        ("Arial", true, false, "arialbd.ttf", 0, false, false),
        ("Arial", false, true, "ariali.ttf", 0, false, false),
        ("Arial", true, true, "arialbi.ttf", 0, false, false),
        ("Calibri", false, false, "calibri.ttf", 0, false, false),
        ("Calibri", true, false, "calibrib.ttf", 0, false, false),
        ("Calibri", false, true, "calibrii.ttf", 0, false, false),
        ("Calibri", true, true, "calibriz.ttf", 0, false, false),
        ("Cambria", false, false, "cambria.ttc", 0, false, false),
        ("Cambria", true, false, "cambriab.ttf", 0, false, false),
        ("Cambria", false, true, "cambriai.ttf", 0, false, false),
        ("Cambria", true, true, "cambriaz.ttf", 0, false, false),
        ("Cambria Math", false, false, "cambria.ttc", 1, false, false),
        ("Cambria Math", true, false, "cambria.ttc", 1, true, false),
        ("Cambria Math", false, true, "cambria.ttc", 1, false, true),
        ("Cambria Math", true, true, "cambria.ttc", 1, true, true),
        ("Times New Roman", false, false, "times.ttf", 0, false, false),
        ("Times New Roman", true, false, "timesbd.ttf", 0, false, false),
        ("Times New Roman", false, true, "timesi.ttf", 0, false, false),
        ("Times New Roman", true, true, "timesbi.ttf", 0, false, false),
        ("Courier New", false, false, "cour.ttf", 0, false, false),
        ("Courier New", true, false, "courbd.ttf", 0, false, false),
        ("Courier New", false, true, "couri.ttf", 0, false, false),
        ("Courier New", true, true, "courbi.ttf", 0, false, false),
        ("Consolas", false, false, "consola.ttf", 0, false, false),
        ("Consolas", true, false, "consolab.ttf", 0, false, false),
        ("Consolas", false, true, "consolai.ttf", 0, false, false),
        ("Consolas", true, true, "consolaz.ttf", 0, false, false),
    };
    var mapMismatches = new List<string>();
    foreach (var row in expectedFontRows)
    {
        var rf = FontSubsetter.ResolveFont(row.Family, row.Bold, row.Italic);
        string gotFile = rf != null ? Path.GetFileName(rf.FilePath) : "NULL";
        if (rf == null || !File.Exists(rf.FilePath) ||
            !string.Equals(gotFile, row.FileName, StringComparison.OrdinalIgnoreCase) ||
            rf.FaceIndex != row.FaceIdx ||
            rf.IsSyntheticBold != row.SynthBold ||
            rf.IsSyntheticItalic != row.SynthItalic)
        {
            mapMismatches.Add($"{row.Family}(B={row.Bold},I={row.Italic})->got({gotFile}#{rf?.FaceIndex},sB={rf?.IsSyntheticBold},sI={rf?.IsSyntheticItalic})");
        }
    }
    Check($"All {expectedFontRows.Length} family x style font map rows resolve to exact expected file, face, and synthetic flags (closes m27, own11)",
          mapMismatches.Count == 0,
          mapMismatches.Count == 0 ? $"{expectedFontRows.Length}/{expectedFontRows.Length} exact" : string.Join("; ", mapMismatches.Take(5)));

    // Lora check: must NOT pass vacuously when Lora is absent; print SKIPPED and count separately
    string winFontsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Fonts");
    string userFontsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
    bool loraInstalled = File.Exists(Path.Combine(winFontsDir, "Lora-Regular.ttf")) ||
                         File.Exists(Path.Combine(userFontsDir, "Lora-Regular.ttf"));
    if (loraInstalled)
    {
        var loraReg = FontSubsetter.ResolveFont("Lora", false, false);
        Check("Lora resolves to Lora-Regular.ttf",
              loraReg != null && string.Equals(Path.GetFileName(loraReg.FilePath), "Lora-Regular.ttf", StringComparison.OrdinalIgnoreCase),
              $"resolved=\"{loraReg?.FilePath}\"");
    }
    else
    {
        Skip("Lora font mapping (Lora-Regular.ttf)", "Lora TTF files not installed on this PC");
    }

    // CFF .otf check: CreateSubset on a CFF .otf returns null (no empty-table stub)
    string[] otfFiles = Directory.Exists(winFontsDir) ? Directory.GetFiles(winFontsDir, "*.otf") : Array.Empty<string>();
    if (otfFiles.Length > 0)
    {
        var otfRes = new ResolvedFont(otfFiles[0], 0, "OtfTest", "OtfTest", false, false);
        var otfSub = FontSubsetter.CreateSubset(otfRes, new[] { (int)'A', (int)'B' });
        Check($"FontSubsetter.CreateSubset returns null for CFF .otf ({Path.GetFileName(otfFiles[0])})",
              otfSub == null,
              $"returned={(otfSub == null ? "null" : $"{otfSub.FontBytes.Length} B")}");
    }
    else
    {
        Skip("CFF .otf CreateSubset returns null", "No .otf files found in Windows\\Fonts");
    }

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

    if (ttfBytes != null) SafeStep("Subset TTF raw validation & width checks", () =>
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
    });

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

    // Close mutant m23: Translucency threshold p.Alpha < 0.99f triggers a graphics state (path with Alpha = 0.985f).
    // Its own since 74.6: until then every opacity but 1 was written as the highlighter's 0.35.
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
    Check("PdfExporter.CreateVector applies translucency /GA985 gs for alpha = 0.985f (< 0.99f) (closes m23)",
          transSoloContent.Contains("/GA985 gs\n", StringComparison.Ordinal),
          "found '/GA985 gs'");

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
    // 6. Independent Deep Vector PDF + Subset TTF + Per-Active-Font Verification
    // ===========================================================================
    // Standalone raw TrueType/TTC parser (independent of FontSubsetter) for comparing embedded subsets against source fonts
    static bool TryReadU16(byte[] b, int o, out ushort v)
    {
        if (o < 0 || o + 2 > b.Length) { v = 0; return false; }
        v = BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o, 2));
        return true;
    }
    static bool TryReadU32(byte[] b, int o, out uint v)
    {
        if (o < 0 || o + 4 > b.Length) { v = 0; return false; }
        v = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o, 4));
        return true;
    }
    static ushort ReadU16(byte[] b, int o) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(o, 2));
    static short ReadI16(byte[] b, int o) => BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(o, 2));
    static uint ReadU32(byte[] b, int o) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(o, 4));

    static (Dictionary<string, (uint Chk, uint Off, uint Len)> Tables, ushort UnitsPerEm, ushort NumGlyphs, ushort NumHMetrics, uint[] Loca, ushort[] Advances, short[] Lsbs, Dictionary<int, ushort> Cmap, string PsName, byte[] GlyfBytes, uint GlyfOff, List<string> Issues) ParseRawTtf(byte[] bytes, int faceIdx = 0)
    {
        var issues = new List<string>();
        var emptyTables = new Dictionary<string, (uint Chk, uint Off, uint Len)>(StringComparer.Ordinal);
        (Dictionary<string, (uint, uint, uint)>, ushort, ushort, ushort, uint[], ushort[], short[], Dictionary<int, ushort>, string, byte[], uint, List<string>) FailTtf() =>
            (emptyTables, 0, 0, 0, Array.Empty<uint>(), Array.Empty<ushort>(), Array.Empty<short>(), new Dictionary<int, ushort>(), "", Array.Empty<byte>(), 0, issues);

        if (bytes.Length < 12) { issues.Add($"ttf too short ({bytes.Length})"); return FailTtf(); }
        uint fStart = 0;
        bool isTtc = Encoding.ASCII.GetString(bytes, 0, 4) == "ttcf";
        if (isTtc)
        {
            if (!TryReadU32(bytes, 8, out uint nFaces) || nFaces == 0) { issues.Add("bad ttcf nFaces"); return FailTtf(); }
            if (faceIdx < 0 || faceIdx >= nFaces) faceIdx = 0;
            if (!TryReadU32(bytes, 12 + faceIdx * 4, out fStart)) { issues.Add("ttcf offset oob"); return FailTtf(); }
        }
        if ((ulong)fStart + 12 > (ulong)bytes.Length) { issues.Add($"font header oob ({fStart})"); return FailTtf(); }

        uint sfnt = ReadU32(bytes, (int)fStart);
        if (sfnt != 0x00010000u) issues.Add($"sfnt=0x{sfnt:X8}");
        ushort nt = ReadU16(bytes, (int)fStart + 4);
        if ((ulong)fStart + 12 + (ulong)nt * 16 > (ulong)bytes.Length)
        {
            issues.Add($"table directory oob (nt={nt})");
            return FailTtf();
        }

        var tables = new Dictionary<string, (uint Chk, uint Off, uint Len)>(StringComparer.Ordinal);
        var tagOrder = new List<string>();
        for (int i = 0; i < nt; i++)
        {
            int r = (int)fStart + 12 + i * 16;
            string tag = Encoding.ASCII.GetString(bytes, r, 4);
            uint chk = ReadU32(bytes, r + 4);
            uint off = ReadU32(bytes, r + 8);
            uint len = ReadU32(bytes, r + 12);
            tagOrder.Add(tag);
            if ((ulong)off + len > (ulong)bytes.Length)
            {
                issues.Add($"{tag} oob (off={off},len={len},file={bytes.Length})");
                continue;
            }
            tables[tag] = (chk, off, len);
        }

        if (faceIdx == 0 && !isTtc)
        {
            var sorted = tagOrder.OrderBy(t => t, StringComparer.Ordinal).ToList();
            if (!tagOrder.SequenceEqual(sorted)) issues.Add("unsorted tables");
            uint wsum = 0;
            for (int p = 0; p < (bytes.Length & ~3); p += 4) wsum += ReadU32(bytes, p);
            if (bytes.Length % 4 != 0 || wsum != 0xB1B0AFBAu) issues.Add($"wholeSum=0x{wsum:X8}");
            foreach (var kv in tables)
            {
                if (kv.Value.Off % 4 != 0) issues.Add($"{kv.Key} unaligned");
                uint calc = 0;
                uint alEnd = kv.Value.Off + (kv.Value.Len & ~3u);
                for (uint p = kv.Value.Off; p < alEnd; p += 4)
                {
                    if (kv.Key == "head" && p == kv.Value.Off + 8) continue;
                    calc += ReadU32(bytes, (int)p);
                }
                uint rem = kv.Value.Len & 3u;
                if (rem > 0)
                {
                    uint tail = 0;
                    for (uint i = 0; i < 4; i++) { tail <<= 8; if (i < rem) tail |= bytes[alEnd + i]; }
                    calc += tail;
                }
                if (calc != kv.Value.Chk) issues.Add($"{kv.Key} chk mismatch");
            }
        }

        if (!tables.TryGetValue("head", out var headRec) || headRec.Len < 54 ||
            !tables.TryGetValue("maxp", out var maxpRec) || maxpRec.Len < 6 ||
            !tables.TryGetValue("hhea", out var hheaRec) || hheaRec.Len < 36 ||
            !tables.TryGetValue("loca", out var locaRec) ||
            !tables.TryGetValue("glyf", out var glyfRec) ||
            !tables.TryGetValue("hmtx", out var hmtxRec) ||
            !tables.TryGetValue("cmap", out var cmapRec) || cmapRec.Len < 4)
        {
            issues.Add("missing or truncated required table");
            return FailTtf();
        }

        ushort upm = ReadU16(bytes, (int)headRec.Off + 18);
        if (upm == 0) issues.Add("UnitsPerEm=0");
        short locFmt = ReadI16(bytes, (int)headRec.Off + 50);
        ushort numGlyphs = ReadU16(bytes, (int)maxpRec.Off + 4);
        ushort numHMetrics = ReadU16(bytes, (int)hheaRec.Off + 34);

        var loca = new uint[numGlyphs + 1];
        uint lOff = locaRec.Off;
        uint lLen = locaRec.Len;
        uint gOff = glyfRec.Off;
        uint gLen = glyfRec.Len;
        uint entrySize = locFmt == 0 ? 2u : 4u;
        if ((ulong)(numGlyphs + 1) * entrySize > lLen)
        {
            issues.Add($"loca truncated (len={lLen}, need={(numGlyphs + 1) * entrySize})");
        }
        else
        {
            for (int i = 0; i <= numGlyphs; i++)
                loca[i] = locFmt == 0 ? (uint)ReadU16(bytes, (int)lOff + i * 2) * 2 : ReadU32(bytes, (int)lOff + i * 4);
            for (int i = 0; i < numGlyphs; i++)
                if (loca[i] > loca[i + 1]) issues.Add($"loca[{i}]>{loca[i + 1]}");
            if (loca[numGlyphs] > gLen) issues.Add($"locaEnd={loca[numGlyphs]}>glyfLen={gLen}");
        }

        var advances = new ushort[numGlyphs];
        var lsbs = new short[numGlyphs];
        uint hOff = hmtxRec.Off;
        uint hLen = hmtxRec.Len;
        ushort lastAdv = 0;
        for (int i = 0; i < numGlyphs; i++)
        {
            if (i < numHMetrics)
            {
                if ((ulong)i * 4 + 4 > hLen) { issues.Add($"hmtx truncated at {i}"); break; }
                lastAdv = ReadU16(bytes, (int)hOff + i * 4);
                advances[i] = lastAdv;
                lsbs[i] = ReadI16(bytes, (int)hOff + i * 4 + 2);
            }
            else
            {
                advances[i] = lastAdv;
                ulong lsbRel = (ulong)numHMetrics * 4 + (ulong)(i - numHMetrics) * 2;
                if (lsbRel + 2 > hLen) { issues.Add($"hmtx lsb truncated at {i}"); break; }
                lsbs[i] = ReadI16(bytes, (int)(hOff + lsbRel));
            }
        }

        var cmap = new Dictionary<int, ushort>();
        uint cOff = cmapRec.Off;
        uint cLen = cmapRec.Len;
        ushort subCnt = ReadU16(bytes, (int)cOff + 2);
        bool fmt4Done = false, fmt12Done = false;
        for (int i = 0; i < subCnt; i++)
        {
            if ((ulong)(4 + i * 8 + 8) > cLen) { issues.Add("cmap directory oob"); break; }
            ushort plat = ReadU16(bytes, (int)cOff + 4 + i * 8);
            ushort enc = ReadU16(bytes, (int)cOff + 6 + i * 8);
            uint subOff = ReadU32(bytes, (int)cOff + 8 + i * 8);
            if (subOff + 2 > cLen) { issues.Add("cmap subtable oob"); continue; }
            int sPos = (int)(cOff + subOff);
            ushort fmt = ReadU16(bytes, sPos);
            if (fmt == 4 && (plat == 0 || (plat == 3 && enc == 1)) && !fmt4Done)
            {
                fmt4Done = true;
                if (sPos + 14 > bytes.Length) { issues.Add("cmap fmt4 header oob"); continue; }
                ushort segCount = (ushort)(ReadU16(bytes, sPos + 6) / 2);
                int endP = sPos + 14;
                int startP = endP + segCount * 2 + 2;
                int deltaP = startP + segCount * 2;
                int rangeP = deltaP + segCount * 2;
                if (rangeP + segCount * 2 > bytes.Length) { issues.Add("cmap fmt4 arrays oob"); continue; }
                if (segCount == 0 || ReadU16(bytes, endP + (segCount - 1) * 2) != 0xFFFF || ReadU16(bytes, startP + (segCount - 1) * 2) != 0xFFFF)
                    issues.Add("cmap fmt4 missing 0xFFFF sentinel");
                for (int s = 0; s < segCount; s++)
                {
                    ushort ec = ReadU16(bytes, endP + s * 2);
                    ushort sc = ReadU16(bytes, startP + s * 2);
                    short delta = ReadI16(bytes, deltaP + s * 2);
                    ushort ro = ReadU16(bytes, rangeP + s * 2);
                    if (sc == 0xFFFF && ec == 0xFFFF) continue;
                    for (int cp = sc; cp <= ec; cp++)
                    {
                        ushort gid = 0;
                        if (ro == 0) gid = (ushort)((cp + delta) & 0xFFFF);
                        else
                        {
                            int addr = rangeP + s * 2 + ro + (cp - sc) * 2;
                            if (!TryReadU16(bytes, addr, out ushort raw)) { issues.Add("cmap fmt4 glyphIdArray oob"); break; }
                            if (raw != 0) gid = (ushort)((raw + delta) & 0xFFFF);
                        }
                        if (gid != 0) cmap[cp] = gid;
                    }
                }
            }
            else if (fmt == 12 && (plat == 0 || (plat == 3 && enc == 10)) && !fmt12Done)
            {
                fmt12Done = true;
                if (sPos + 16 > bytes.Length) { issues.Add("cmap fmt12 header oob"); continue; }
                uint nGroups = ReadU32(bytes, sPos + 12);
                for (uint g = 0; g < nGroups; g++)
                {
                    long gPos = sPos + 16L + g * 12L;
                    if (gPos + 12 > bytes.Length) { issues.Add("cmap fmt12 group oob"); break; }
                    uint sc = ReadU32(bytes, (int)gPos);
                    uint ec = ReadU32(bytes, (int)gPos + 4);
                    uint sg = ReadU32(bytes, (int)gPos + 8);
                    for (uint cp = sc; cp <= ec; cp++)
                    {
                        ushort gid = (ushort)(sg + (cp - sc));
                        if (gid != 0) cmap[(int)cp] = gid;
                    }
                }
            }
        }

        string psName = "";
        if (tables.TryGetValue("name", out var nameRec) && nameRec.Len >= 6)
        {
            int nOff = (int)nameRec.Off;
            ushort nCnt = ReadU16(bytes, nOff + 2);
            ushort strOff = ReadU16(bytes, nOff + 4);
            for (int r = 0; r < nCnt; r++)
            {
                int rp = nOff + 6 + r * 12;
                if (rp + 12 > nOff + (int)nameRec.Len) break;
                ushort plat = ReadU16(bytes, rp);
                ushort nid = ReadU16(bytes, rp + 6);
                ushort len = ReadU16(bytes, rp + 8);
                ushort off = ReadU16(bytes, rp + 10);
                if (nid == 6 && (long)nOff + strOff + off + len <= bytes.Length)
                {
                    string v = (plat == 3 || plat == 0)
                        ? Encoding.BigEndianUnicode.GetString(bytes, nOff + strOff + off, len)
                        : Encoding.Latin1.GetString(bytes, nOff + strOff + off, len);
                    if (plat == 3 || string.IsNullOrEmpty(psName)) psName = v.Trim();
                }
            }
        }

        byte[] glyfBytes = (ulong)gOff + gLen <= (ulong)bytes.Length ? bytes[(int)gOff..(int)(gOff + gLen)] : Array.Empty<byte>();
        return (tables, upm, numGlyphs, numHMetrics, loca, advances, lsbs, cmap, psName, glyfBytes, gOff, issues);
    }

    // Build source font lookup by PostScript name AND (FileName, FaceIdx) from all mapped Windows font files
    var sourceFontLookup = new Dictionary<string, (byte[] Bytes, int FaceIdx, string FileName)>(StringComparer.Ordinal);
    var sourceFontParsedCache = new Dictionary<string, (Dictionary<string, (uint Chk, uint Off, uint Len)> Tables, ushort UnitsPerEm, ushort NumGlyphs, ushort NumHMetrics, uint[] Loca, ushort[] Advances, short[] Lsbs, Dictionary<int, ushort> Cmap, string PsName, byte[] GlyfBytes, uint GlyfOff, List<string> Issues)>(StringComparer.Ordinal);
    var sourceFontByFileFace = new Dictionary<(string FileName, int FaceIdx), (Dictionary<string, (uint Chk, uint Off, uint Len)> Tables, ushort UnitsPerEm, ushort NumGlyphs, ushort NumHMetrics, uint[] Loca, ushort[] Advances, short[] Lsbs, Dictionary<int, ushort> Cmap, string PsName, byte[] GlyfBytes, uint GlyfOff, List<string> Issues)>();
    foreach (var row in expectedFontRows.DistinctBy(r => (r.FileName.ToLowerInvariant(), r.FaceIdx)))
    {
        string path = Path.Combine(winFontsDir, row.FileName);
        if (!File.Exists(path)) continue;
        byte[] raw = File.ReadAllBytes(path);
        var parsed = ParseRawTtf(raw, row.FaceIdx);
        sourceFontLookup[parsed.PsName] = (raw, row.FaceIdx, row.FileName);
        sourceFontParsedCache[parsed.PsName] = parsed;
        sourceFontByFileFace[(row.FileName.ToLowerInvariant(), row.FaceIdx)] = parsed;
    }

    static List<(int Flags, ushort CompGid, int TailBytesLen, byte[] TailBytes)> ParseCompositeRecords(byte[] glyf, uint start, uint end)
    {
        var comps = new List<(int, ushort, int, byte[])>();
        if (end > (uint)glyf.Length || start + 10 > end) return comps;
        int pos = (int)start + 10;
        bool more = true;
        while (more && pos + 4 <= (int)end)
        {
            ushort flags = BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(pos, 2));
            ushort cgid = BinaryPrimitives.ReadUInt16BigEndian(glyf.AsSpan(pos + 2, 2));
            int tailStart = pos + 4;
            int tailLen = (flags & 1) != 0 ? 4 : 2;
            if ((flags & 8) != 0) tailLen += 2;
            else if ((flags & 64) != 0) tailLen += 4;
            else if ((flags & 128) != 0) tailLen += 8;
            if (tailStart + tailLen > (int)end) break;
            byte[] tail = glyf[tailStart..(tailStart + tailLen)];
            comps.Add((flags, cgid, tailLen, tail));
            pos = tailStart + tailLen;
            more = (flags & 32) != 0;
        }
        return comps;
    }

    static bool IsTargetInvisibleCp(int cp) =>
        (cp >= 0x200B && cp <= 0x200F) ||
        (cp >= 0x2060 && cp <= 0x2064) ||
        cp == 0xFEFF ||
        (cp >= 0xFE00 && cp <= 0xFE0F) ||
        (cp >= 0xE0100 && cp <= 0xE01EF);

    static List<int> GetAllTargetInvisibleCps()
    {
        var list = new List<int>(267);
        for (int cp = 0x200B; cp <= 0x200F; cp++) list.Add(cp);
        for (int cp = 0x2060; cp <= 0x2064; cp++) list.Add(cp);
        list.Add(0xFEFF);
        for (int cp = 0xFE00; cp <= 0xFE0F; cp++) list.Add(cp);
        for (int cp = 0xE0100; cp <= 0xE01EF; cp++) list.Add(cp);
        return list;
    }

    (List<string> DecodedPages, List<string> Type0BaseFonts, int CompositeGlyphsChecked, int TotalSubsetsChecked, bool AnyBfcharOver100, bool AnyNotdefMapped, bool AllHaveDw1000, List<string> DeepIssues)
        InspectVectorPdfDeep(byte[] pdf)
    {
        var issues = new List<string>();
        var decodedPages = new List<string>();
        var baseFonts = new List<string>();
        int compositeChecked = 0;
        int totalSubsets = 0;
        bool anyBfcharOver100 = false;
        bool anyNotdefMapped = false;
        bool allHaveDw1000 = true;

        try
        {
            if (pdf.Length < 32) { issues.Add($"pdf too short ({pdf.Length})"); return (decodedPages, baseFonts, 0, 0, false, false, false, issues); }
            string latin1 = Encoding.Latin1.GetString(pdf);
            if (!latin1.StartsWith("%PDF-1.4\n", StringComparison.Ordinal)) issues.Add("missing %PDF-1.4 header");

            var mStart = Regex.Match(latin1, @"startxref\n(\d+)\n%%EOF\n\z");
            if (!mStart.Success) { issues.Add("missing startxref"); return (decodedPages, baseFonts, 0, 0, false, false, false, issues); }
            if (!long.TryParse(mStart.Groups[1].Value, CultureInfo.InvariantCulture, out long xrefPos) ||
                xrefPos <= 0 || xrefPos >= pdf.Length ||
                !latin1.AsSpan((int)xrefPos).StartsWith("xref\n".AsSpan(), StringComparison.Ordinal))
            {
                issues.Add($"bad startxref offset {mStart.Groups[1].Value}");
                return (decodedPages, baseFonts, 0, 0, false, false, false, issues);
            }

            // Extract and validate xref entries
            string xrefSection = latin1[(int)xrefPos..];
            var xrefLines = xrefSection.Split('\n');
            if (xrefLines.Length < 3) { issues.Add("truncated xref"); return (decodedPages, baseFonts, 0, 0, false, false, false, issues); }
            var xrefHdr = xrefLines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (xrefHdr.Length < 2 ||
                !int.TryParse(xrefHdr[0], CultureInfo.InvariantCulture, out int firstObj) || firstObj != 0 ||
                !int.TryParse(xrefHdr[1], CultureInfo.InvariantCulture, out int objCount) || objCount < 1 ||
                xrefLines.Length < 2 + objCount)
            {
                issues.Add("malformed xref header");
                return (decodedPages, baseFonts, 0, 0, false, false, false, issues);
            }
            if (xrefLines[2] != "0000000000 65535 f ") issues.Add("bad xref entry 0");
            if (!xrefSection.Contains($"/Size {objCount} /Root 1 0 R", StringComparison.Ordinal)) issues.Add("bad trailer /Size or /Root");

            var objOffsets = new Dictionary<int, int>();
            for (int n = 1; n < objCount; n++)
            {
                string entryLine = xrefLines[2 + n];
                if (entryLine.Length != 19 || !entryLine.EndsWith(" 00000 n ", StringComparison.Ordinal) ||
                    !int.TryParse(entryLine[..10], CultureInfo.InvariantCulture, out int off) ||
                    off <= 0 || off >= xrefPos)
                {
                    issues.Add($"bad xref entry {n}");
                    continue;
                }
                string expPrefix = $"{n} 0 obj\n";
                if (off + expPrefix.Length > xrefPos || !latin1.AsSpan(off, expPrefix.Length).SequenceEqual(expPrefix.AsSpan()))
                {
                    issues.Add($"xref[{n}]={off} does not point at '{n} 0 obj'");
                    continue;
                }
                objOffsets[n] = off;
            }

            var sortedObjs = objOffsets.OrderBy(kv => kv.Value).ToList();
            var objs = new Dictionary<int, (string Dict, byte[]? Stream)>();
            for (int i = 0; i < sortedObjs.Count; i++)
            {
                int oid = sortedObjs[i].Key;
                int off = sortedObjs[i].Value;
                int endBound = i + 1 < sortedObjs.Count ? sortedObjs[i + 1].Value : (int)xrefPos;
                if (endBound < off || endBound > xrefPos) { issues.Add($"obj {oid} invalid bounds"); continue; }
                string chunk = latin1[off..endBound];
                var sm = Regex.Match(chunk, @"<<(.*?)>>\nstream\n", RegexOptions.Singleline);
                if (sm.Success)
                {
                    string dict = sm.Groups[1].Value;
                    var lenM = Regex.Match(dict, @"/Length (\d+)");
                    if (!lenM.Success || !int.TryParse(lenM.Groups[1].Value, CultureInfo.InvariantCulture, out int sLen) || sLen < 0)
                    {
                        issues.Add($"obj {oid}: bad /Length");
                        continue;
                    }
                    int dataStart = off + sm.Index + sm.Length;
                    if ((long)dataStart + sLen + 10 > endBound ||
                        !latin1.AsSpan(dataStart + sLen, 10).SequenceEqual("\nendstream".AsSpan()))
                    {
                        issues.Add($"obj {oid}: stream /Length {sLen} framing mismatch");
                        continue;
                    }
                    byte[] dec;
                    if (dict.Contains("/FlateDecode", StringComparison.Ordinal))
                    {
                        try
                        {
                            using var ms = new MemoryStream(pdf, dataStart, sLen);
                            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
                            using var outMs = new MemoryStream();
                            zl.CopyTo(outMs);
                            dec = outMs.ToArray();
                        }
                        catch (Exception ex)
                        {
                            issues.Add($"obj {oid}: FlateDecode failed ({ex.GetType().Name})");
                            continue;
                        }
                    }
                    else
                    {
                        dec = pdf[dataStart..(dataStart + sLen)];
                    }
                    objs[oid] = (dict, dec);
                }
                else
                {
                    int endObj = chunk.IndexOf("endobj", StringComparison.Ordinal);
                    if (endObj < 0) { issues.Add($"obj {oid}: missing endobj"); continue; }
                    objs[oid] = (chunk[..endObj], null);
                }
            }

            // Parse all Type0 fonts
            var type0Info = new Dictionary<int, (string BaseFont, int Flags, Dictionary<ushort, string> ToUnicode, ushort NumGlyphs)>();
            var seenTags = new HashSet<string>(StringComparer.Ordinal);

            foreach (var (oid, (body, _)) in objs)
            {
                if (!body.Contains("/Subtype /Type0", StringComparison.Ordinal)) continue;
                var bfM = Regex.Match(body, @"/BaseFont /(\S+)");
                if (!bfM.Success) { issues.Add($"Type0 obj {oid}: missing /BaseFont"); continue; }
                string bf = bfM.Groups[1].Value;
                baseFonts.Add(bf);
                if (!Regex.IsMatch(bf, @"^[A-Z]{6}\+.+")) issues.Add($"bad subset tag on {bf}");
                else if (!seenTags.Add(bf[..6])) issues.Add($"duplicate subset tag {bf[..6]}");

                var cidM = Regex.Match(body, @"/DescendantFonts \[(\d+) 0 R\]");
                var toUniM = Regex.Match(body, @"/ToUnicode (\d+) 0 R");
                if (!cidM.Success || !toUniM.Success ||
                    !int.TryParse(cidM.Groups[1].Value, CultureInfo.InvariantCulture, out int cidId) ||
                    !int.TryParse(toUniM.Groups[1].Value, CultureInfo.InvariantCulture, out int toUniId) ||
                    !objs.TryGetValue(cidId, out var cidObj) || !objs.TryGetValue(toUniId, out var toUniObj))
                {
                    issues.Add($"{bf}: missing DescendantFonts or ToUnicode object");
                    continue;
                }

                string cidBody = cidObj.Dict;
                if (!cidBody.Contains("/DW 1000", StringComparison.Ordinal)) allHaveDw1000 = false;
                string cidBf = Regex.Match(cidBody, @"/BaseFont /(\S+)").Groups[1].Value;
                if (cidBf != bf) issues.Add($"CID BaseFont {cidBf} != Type0 {bf}");

                var fdM = Regex.Match(cidBody, @"/FontDescriptor (\d+) 0 R");
                if (!fdM.Success || !int.TryParse(fdM.Groups[1].Value, CultureInfo.InvariantCulture, out int fdId) ||
                    !objs.TryGetValue(fdId, out var fdObj))
                {
                    issues.Add($"{bf}: missing FontDescriptor");
                    continue;
                }
                string fdBody = fdObj.Dict;
                string fdName = Regex.Match(fdBody, @"/FontName /(\S+)").Groups[1].Value;
                if (fdName != bf) issues.Add($"FD FontName {fdName} != Type0 {bf}");

                var flagsM = Regex.Match(fdBody, @"/Flags (-?\d+)");
                var stemVM = Regex.Match(fdBody, @"/StemV (-?\d+)");
                var ff2M = Regex.Match(fdBody, @"/FontFile2 (\d+) 0 R");
                if (!flagsM.Success || !int.TryParse(flagsM.Groups[1].Value, CultureInfo.InvariantCulture, out int flags))
                {
                    issues.Add($"{bf}: missing /Flags");
                    continue;
                }
                if (!stemVM.Success || !int.TryParse(stemVM.Groups[1].Value, CultureInfo.InvariantCulture, out int stemV) || stemV <= 0)
                    issues.Add($"{bf}: invalid /StemV ({stemVM.Groups[1].Value})");
                if (!ff2M.Success || !int.TryParse(ff2M.Groups[1].Value, CultureInfo.InvariantCulture, out int ff2Id) ||
                    !objs.TryGetValue(ff2Id, out var ff2Obj))
                {
                    issues.Add($"{bf}: missing FontFile2");
                    continue;
                }

                byte[] ttfBytes = ff2Obj.Stream ?? Array.Empty<byte>();
                var len1M = Regex.Match(ff2Obj.Dict, @"/Length1 (\d+)");
                if (!len1M.Success || !int.TryParse(len1M.Groups[1].Value, CultureInfo.InvariantCulture, out int len1) || len1 != ttfBytes.Length)
                    issues.Add($"{bf}: Length1 {len1M.Groups[1].Value} != {ttfBytes.Length}");

                var sub = ParseRawTtf(ttfBytes, 0);
                foreach (var iss in sub.Issues) issues.Add($"{bf}: {iss}");

                // Verify /W matches sub.Advances scaled by UnitsPerEm
                var wMatch = Regex.Match(cidBody, @"/W \[ 0 \[ ([^\]]*) \] \]");
                if (!wMatch.Success) issues.Add($"{bf}: missing /W");
                else
                {
                    var wArr = wMatch.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        .Select(x => int.TryParse(x, CultureInfo.InvariantCulture, out int v) ? v : -1).ToArray();
                    if (wArr.Length != sub.NumGlyphs || wArr.Length != sub.Advances.Length)
                        issues.Add($"{bf}: /W len {wArr.Length} != {sub.NumGlyphs}");
                    else if (sub.UnitsPerEm > 0)
                    {
                        for (int g = 0; g < sub.NumGlyphs; g++)
                        {
                            int expW = (int)Math.Round((double)sub.Advances[g] * 1000.0 / sub.UnitsPerEm);
                            if (wArr[g] != expW) { issues.Add($"{bf}: /W[{g}]={wArr[g]} != {expW}"); break; }
                        }
                    }
                }

                // Compare subset glyph outlines and advances against source font (all slices bounds-checked)
                string rawPs = bf.Length > 7 && bf[6] == '+' ? bf[7..] : bf;
                if (sourceFontParsedCache.TryGetValue(rawPs, out var src))
                {
                    foreach (var (cp, subGid) in sub.Cmap)
                    {
                        if (subGid >= sub.NumGlyphs || subGid + 1 >= sub.Loca.Length || subGid >= sub.Advances.Length)
                        {
                            issues.Add($"{bf}: subGid {subGid} oob (numGlyphs={sub.NumGlyphs})");
                            continue;
                        }
                        if (IsTargetInvisibleCp(cp))
                        {
                            if (subGid == 0) issues.Add($"{bf} U+{cp:X4}: invisible mapped to GID 0");
                            if (sub.Advances[subGid] != 0 || sub.Lsbs[subGid] != 0)
                                issues.Add($"{bf} U+{cp:X4}: invisible hmtx non-zero ({sub.Advances[subGid]},{sub.Lsbs[subGid]})");
                            uint invS = sub.Loca[subGid], invE = sub.Loca[subGid + 1];
                            if (invS > invE || invE > (uint)sub.GlyfBytes.Length)
                                issues.Add($"{bf} U+{cp:X4}: invisible loca slice [{invS}..{invE}] oob");
                            else if (invS != invE)
                                issues.Add($"{bf} U+{cp:X4}: invisible non-empty glyf ({invE - invS} B)");
                            continue;
                        }
                        if (!src.Cmap.TryGetValue(cp, out ushort srcGid)) { issues.Add($"{bf}: cp U+{cp:X4} missing in src"); continue; }
                        if (srcGid + 1 >= src.Loca.Length || srcGid >= src.Advances.Length) { issues.Add($"{bf}: srcGid {srcGid} oob"); continue; }

                        if (sub.Advances[subGid] != src.Advances[srcGid] || sub.Lsbs[subGid] != src.Lsbs[srcGid])
                            issues.Add($"{bf} U+{cp:X4}: hmtx mismatch sub=({sub.Advances[subGid]},{sub.Lsbs[subGid]}) vs src=({src.Advances[srcGid]},{src.Lsbs[srcGid]})");

                        uint subS = sub.Loca[subGid], subE = sub.Loca[subGid + 1];
                        uint srcS = src.Loca[srcGid], srcE = src.Loca[srcGid + 1];
                        if (subS > subE || subE > (uint)sub.GlyfBytes.Length)
                        {
                            issues.Add($"{bf} U+{cp:X4}: subset loca slice [{subS}..{subE}] oob (glyfLen={sub.GlyfBytes.Length})");
                            continue;
                        }
                        if (srcS > srcE || srcE > (uint)src.GlyfBytes.Length)
                        {
                            issues.Add($"{bf} U+{cp:X4}: src loca slice [{srcS}..{srcE}] oob");
                            continue;
                        }
                        byte[] subG = sub.GlyfBytes[(int)subS..(int)subE];
                        byte[] srcG = src.GlyfBytes[(int)srcS..(int)srcE];

                        if (srcG.Length == 0)
                        {
                            if (subG.Length != 0) issues.Add($"{bf} U+{cp:X4}: non-empty glyf for empty src");
                        }
                        else if (srcG.Length < 2)
                        {
                            issues.Add($"{bf} U+{cp:X4}: truncated src glyf len={srcG.Length}");
                        }
                        else
                        {
                            short nc = ReadI16(srcG, 0);
                            if (nc >= 0)
                            {
                                bool exact = (subG.Length == srcG.Length || (subG.Length == srcG.Length + 1 && (srcG.Length % 2 == 1) && subG[^1] == 0)) &&
                                             subG.AsSpan(0, srcG.Length).SequenceEqual(srcG);
                                if (!exact) issues.Add($"{bf} U+{cp:X4}: simple glyf bytes differ (subLen={subG.Length}, srcLen={srcG.Length})");
                            }
                            else
                            {
                                compositeChecked++;
                                if (subG.Length < 10 || srcG.Length < 10 || !subG.AsSpan(0, 10).SequenceEqual(srcG.AsSpan(0, 10)))
                                {
                                    issues.Add($"{bf} U+{cp:X4}: composite header mismatch");
                                }
                                else
                                {
                                    var subComps = ParseCompositeRecords(sub.GlyfBytes, subS, subE);
                                    var srcComps = ParseCompositeRecords(src.GlyfBytes, srcS, srcE);
                                    if (subComps.Count != srcComps.Count) issues.Add($"{bf} U+{cp:X4}: composite count {subComps.Count} != {srcComps.Count}");
                                    else
                                    {
                                        for (int ci = 0; ci < subComps.Count; ci++)
                                        {
                                            if (subComps[ci].Flags != srcComps[ci].Flags || !subComps[ci].TailBytes.SequenceEqual(srcComps[ci].TailBytes))
                                                issues.Add($"{bf} U+{cp:X4}: composite[{ci}] flags/args mismatch");
                                            ushort cSub = subComps[ci].CompGid;
                                            ushort cSrc = srcComps[ci].CompGid;
                                            if (cSub >= sub.NumGlyphs || cSub + 1 >= sub.Loca.Length || cSub >= sub.Advances.Length)
                                            {
                                                issues.Add($"{bf} U+{cp:X4}: compGid {cSub} >= subNumGlyphs {sub.NumGlyphs}");
                                            }
                                            else if (cSrc + 1 >= src.Loca.Length || cSrc >= src.Advances.Length)
                                            {
                                                issues.Add($"{bf} U+{cp:X4}: src compGid {cSrc} oob");
                                            }
                                            else
                                            {
                                                if (sub.Advances[cSub] != src.Advances[cSrc])
                                                    issues.Add($"{bf} U+{cp:X4}: comp {cSub}->{cSrc} adv mismatch");
                                                uint cs0 = sub.Loca[cSub], cs1 = sub.Loca[cSub + 1];
                                                uint ss0 = src.Loca[cSrc], ss1 = src.Loca[cSrc + 1];
                                                if (cs0 > cs1 || cs1 > (uint)sub.GlyfBytes.Length || ss0 > ss1 || ss1 > (uint)src.GlyfBytes.Length)
                                                {
                                                    issues.Add($"{bf} U+{cp:X4}: comp loca slice oob [{cs0}..{cs1}]");
                                                }
                                                else
                                                {
                                                    byte[] cSubG = sub.GlyfBytes[(int)cs0..(int)cs1];
                                                    byte[] cSrcG = src.GlyfBytes[(int)ss0..(int)ss1];
                                                    if (cSrcG.Length >= 2 && ReadI16(cSrcG, 0) >= 0)
                                                    {
                                                        bool cOk = (cSubG.Length == cSrcG.Length || (cSubG.Length == cSrcG.Length + 1 && (cSrcG.Length % 2 == 1) && cSubG[^1] == 0)) &&
                                                                   cSubG.AsSpan(0, cSrcG.Length).SequenceEqual(cSrcG);
                                                        if (!cOk) issues.Add($"{bf} U+{cp:X4}: comp {cSub}->{cSrc} glyf mismatch");
                                                    }
                                                }
                                            }
                                        }
                                    }
                                }
                            }
                        }
                    }
                }

                // Parse /ToUnicode stream
                string touniStr = Encoding.Latin1.GetString(toUniObj.Stream ?? Array.Empty<byte>());
                var touniMap = new Dictionary<ushort, string>();
                foreach (Match bsm in Regex.Matches(touniStr, @"(\d+)\s+beginbfchar\n(.*?)\nendbfchar", RegexOptions.Singleline))
                {
                    int declared = int.Parse(bsm.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (declared > 100) anyBfcharOver100 = true;
                    var entries = Regex.Matches(bsm.Groups[2].Value, @"<([0-9A-Fa-f]{4})>\s+<([0-9A-Fa-f]+)>");
                    if (entries.Count != declared) issues.Add($"{bf}: bfchar declared {declared} != {entries.Count}");
                    foreach (Match bfm in entries)
                    {
                        ushort gid = ushort.Parse(bfm.Groups[1].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                        if (gid == 0) anyNotdefMapped = true;
                        string hexT = bfm.Groups[2].Value;
                        if (hexT.Length % 4 != 0) { issues.Add($"{bf}: odd ToUnicode hex len {hexT.Length}"); continue; }
                        var uSb = new StringBuilder();
                        for (int h = 0; h < hexT.Length; h += 4)
                            uSb.Append((char)int.Parse(hexT.Substring(h, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                        touniMap[gid] = uSb.ToString();
                    }
                }
                type0Info[oid] = (bf, flags, touniMap, sub.NumGlyphs);
            }
            totalSubsets = type0Info.Count;

            // Decode every Page's content stream PER ACTIVE FONT (/Fx)
            foreach (var (oid, (body, _)) in objs.OrderBy(kv => kv.Key))
            {
                if (!body.Contains("/Type /Page ", StringComparison.Ordinal)) continue;
                var contM = Regex.Match(body, @"/Contents (\d+) 0 R");
                var fontDictM = Regex.Match(body, @"/Font << (.*?)>>");
                if (!contM.Success || !fontDictM.Success) continue;
                if (!int.TryParse(contM.Groups[1].Value, CultureInfo.InvariantCulture, out int contId) ||
                    !objs.TryGetValue(contId, out var contObj))
                {
                    issues.Add($"Page obj {oid}: missing content stream");
                    continue;
                }

                var resMap = new Dictionary<string, int>(StringComparer.Ordinal);
                foreach (Match fm in Regex.Matches(fontDictM.Groups[1].Value, @"/(\w+) (\d+) 0 R"))
                    resMap[fm.Groups[1].Value] = int.Parse(fm.Groups[2].Value, CultureInfo.InvariantCulture);

                string cStream = Encoding.Latin1.GetString(contObj.Stream ?? Array.Empty<byte>());
                int curFontOid = -1;
                var pageText = new StringBuilder();
                foreach (Match tok in Regex.Matches(cStream, @"/Span\s*<<\s*/ActualText\s*<FEFF([0-9A-Fa-f]*)>\s*>>\s*BDC\s*\(\)\s*Tj\s*EMC|/(\w+)\s+[0-9\.\-]+\s+Tf|<([0-9A-Fa-f]+)>\s*Tj|\(((?:\\.|[^\\)])*)\)\s*Tj|ET\b"))
                {
                    if (tok.Groups[1].Success)
                    {
                        string actHex = tok.Groups[1].Value;
                        if (actHex.Length % 4 != 0) { issues.Add($"odd ActualText hex len {actHex.Length}"); continue; }
                        for (int h = 0; h < actHex.Length; h += 4)
                            pageText.Append((char)int.Parse(actHex.Substring(h, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture));
                    }
                    else if (tok.Groups[2].Success)
                    {
                        curFontOid = resMap.TryGetValue(tok.Groups[2].Value, out int fo) ? fo : -1;
                    }
                    else if (tok.Groups[3].Success)
                    {
                        if (!type0Info.TryGetValue(curFontOid, out var fi)) { issues.Add($"Tj hex under unknown font {curFontOid}"); continue; }
                        string hx = tok.Groups[3].Value;
                        if (hx.Length % 4 != 0) { issues.Add($"odd hex Tj length {hx.Length}"); continue; }
                        for (int h = 0; h < hx.Length; h += 4)
                        {
                            ushort gid = ushort.Parse(hx.Substring(h, 4), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
                            if (gid >= fi.NumGlyphs) issues.Add($"GID {gid} >= numGlyphs {fi.NumGlyphs} in {fi.BaseFont}");
                            if (fi.ToUnicode.TryGetValue(gid, out var ch)) pageText.Append(ch);
                        }
                    }
                    else if (tok.Groups[4].Success)
                    {
                        // Helvetica F0 fallback: single-pass PDF literal unescape
                        string rawEsc = tok.Groups[4].Value;
                        for (int ui = 0; ui < rawEsc.Length; ui++)
                        {
                            if (rawEsc[ui] == '\\' && ui + 1 < rawEsc.Length) pageText.Append(rawEsc[++ui]);
                            else pageText.Append(rawEsc[ui]);
                        }
                    }
                    else
                    {
                        pageText.Append('\n');
                    }
                }
                decodedPages.Add(pageText.ToString());
            }
        }
        catch (Exception ex)
        {
            issues.Add($"InspectVectorPdfDeep {ex.GetType().Name}: {ex.Message}");
        }

        return (decodedPages, baseFonts, compositeChecked, totalSubsets, anyBfcharOver100, anyNotdefMapped, allHaveDw1000, issues);
    }

    SafeStep("Deep PDF+TTF subset check on vector-unicode-turkish-italian", () =>
    {
        var uniDeep = InspectVectorPdfDeep(unicodePdf);
        Check("Deep PDF+TTF subset check on vector-unicode-turkish-italian: 0 outline/loca/hmtx/composite/W/checksum/tag issues",
              uniDeep.DeepIssues.Count == 0 && uniDeep.TotalSubsetsChecked == testFonts.Length * 3 && uniDeep.CompositeGlyphsChecked > 0,
              $"subsets={uniDeep.TotalSubsetsChecked}, composites={uniDeep.CompositeGlyphsChecked}, issues=[{string.Join("; ", uniDeep.DeepIssues.Take(5))}]");
        Check("All CIDFontType2 objects emit /DW 1000 and all beginbfchar blocks <= 100",
              uniDeep.AllHaveDw1000 && !uniDeep.AnyBfcharOver100 && !uniDeep.AnyNotdefMapped);

        // Kill arg03-ttfcache-noface: Cambria (face 0) + Cambria Math (face 1) in same export must both embed their distinct PostScript names
        bool hasCambria = uniDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+Cambria$"));
        bool hasCambriaMath = uniDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+CambriaMath$"));
        Check("Cambria (face 0) and Cambria Math (face 1) in one export embed distinct Cambria and CambriaMath subsets (kills arg03)",
              hasCambria && hasCambriaMath,
              $"hasCambria={hasCambria}, hasCambriaMath={hasCambriaMath}");

        string fullRecovered = string.Join("\n", uniDeep.DecodedPages);
        bool trPreserved = fullRecovered.Contains("Sağlık, ışık, İğdır, ŞĞÜÖÇ, çiçek, göz") &&
                           fullRecovered.Contains("perché, città, è, È, à, é, ì, ò, ù");
        Check("Per-active-font (/Fx) ToUnicode round-trip reconstructs exact Turkish & Italian text across all 24 subsets",
              trPreserved,
              $"decodedLen={fullRecovered.Length}");

        // Verify .notdef (GID 0) is never mapped in any /ToUnicode CMap per Adobe Tech Note #5411
        Check(".notdef (GID 0) is not mapped in /ToUnicode CMaps per Adobe Tech Note #5411",
              !uniDeep.AnyNotdefMapped);
    });

    // Kill own09-bfchar100: > 100 unique chars (220 unique chars) forces 3 beginbfchar chunks (100, 100, 20)
    SafeStep("ToUnicode CMap chunks > 100 unique glyphs strictly at <= 100 per beginbfchar block (kills own09)", () =>
    {
        var unique220Sb = new StringBuilder();
        for (int u = 0x0021; u <= 0x007E; u++) unique220Sb.Append((char)u);
        for (int u = 0x00A1; u <= 0x011F; u++) unique220Sb.Append((char)u);
        var bigCmapPage = new PdfVectorPage(
            800, 200, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText> { new(20f, 40f, 12f, "#000000", unique220Sb.ToString(), "Segoe UI") });
        byte[] bigCmapPdf = PdfExporter.CreateVector(new[] { bigCmapPage });
        var bigDeep = InspectVectorPdfDeep(bigCmapPdf);
        Check("ToUnicode CMap chunks > 100 unique glyphs strictly at <= 100 per beginbfchar block (kills own09)",
              !bigDeep.AnyBfcharOver100 && bigDeep.DeepIssues.Count == 0,
              $"issues=[{string.Join("; ", bigDeep.DeepIssues.Take(3))}]");
    });

    // Kill own15-notdeftouni: real missing glyph (U+FFF0) produces GID 0 (.notdef) and GID 0 stays absent from /ToUnicode
    SafeStep("Missing glyph (U+FFF0) uses GID 0 (.notdef) and GID 0 is excluded from /ToUnicode (kills own15)", () =>
    {
        var notdefPage = new PdfVectorPage(
            400, 200, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText> { new(20f, 40f, 14f, "#000000", "x\uFFF0y", "Segoe UI") });
        byte[] notdefPdf = PdfExporter.CreateVector(new[] { notdefPage });
        var notdefDeep = InspectVectorPdfDeep(notdefPdf);
        string notdefDecoded = string.Join("", notdefDeep.DecodedPages).Trim();
        Check("Missing glyph (U+FFF0) uses GID 0 (.notdef) and GID 0 is excluded from /ToUnicode (kills own15)",
              !notdefDeep.AnyNotdefMapped && notdefDecoded == "xy" && notdefDeep.DeepIssues.Count == 0,
              $"decoded=\"{notdefDecoded}\", anyNotdefMapped={notdefDeep.AnyNotdefMapped}");
    });

    // Minor 3: Space (U+0020) + NBSP (U+00A0) both paste back exactly on all 5 Windows fonts
    SafeStep("Space (U+0020) and NBSP (U+00A0) in \"A B\\u00A0C\" both preserve exact Unicode across all 5 shared-glyph fonts", () =>
    {
        string[] spaceNbspFonts = { "Arial", "Calibri", "Times New Roman", "Courier New", "Consolas" };
        int spaceNbspOk = 0;
        var spaceNbspDetails = new List<string>();
        foreach (var snFont in spaceNbspFonts)
        {
            var snPage = new PdfVectorPage(
                400, 120, 0, 0, "#FFFFFF",
                new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
                new List<PdfVectorText> { new(20f, 40f, 14f, "#000000", "A B\u00A0C", snFont) });
            byte[] snPdf = PdfExporter.CreateVector(new[] { snPage });
            var snDeep = InspectVectorPdfDeep(snPdf);
            string dec = string.Join("", snDeep.DecodedPages).Trim();
            if (snDeep.TotalSubsetsChecked == 1 && dec == "A B\u00A0C" && snDeep.DeepIssues.Count == 0) spaceNbspOk++;
            else spaceNbspDetails.Add($"{snFont}->(sub={snDeep.TotalSubsetsChecked})\"{dec.Replace("\u00A0", "\\u00A0")}\"");
        }
        Check("Space (U+0020) and NBSP (U+00A0) in \"A B\\u00A0C\" both preserve exact Unicode across all 5 shared-glyph fonts",
              spaceNbspOk == spaceNbspFonts.Length,
              spaceNbspOk == spaceNbspFonts.Length ? "5/5 exact" : string.Join(", ", spaceNbspDetails));
    });

    // Table row "Tab" & control chars < U+0020: Tab expands to 4 spaces (no .notdef box), controls skipped (no box, no throw)
    await SafeStepAsync("Tab expands to 4 spaces and control chars < U+0020 emit no .notdef box (Segoe UI + Helvetica fallback)", async () =>
    {
        var tabPage = new PdfVectorPage(
            500, 180, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(20f, 40f, 14f, "#000000", "A\tB\0\x07\u001FC", "Segoe UI"),
                new(20f, 70f, 14f, "#000000", "A\tB\0\x07\u001FC", "NonExistentFont_Tab"),
            });
        byte[] tabPdf = PdfExporter.CreateVector(new[] { tabPage });
        var tabDeep = InspectVectorPdfDeep(tabPdf);
        string tabDec = string.Join("\n", tabDeep.DecodedPages).Trim();
        bool tabHasNotdef = false;
        string tabContentStream = "";
        foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(tabPdf), @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int l = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            using var ms = new MemoryStream(tabPdf, m.Index + m.Length, l);
            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
            using var om = new MemoryStream();
            zl.CopyTo(om);
            string s = Encoding.Latin1.GetString(om.ToArray());
            if (s.Contains("BT ", StringComparison.Ordinal)) tabContentStream = s;
        }
        foreach (Match tj in Regex.Matches(tabContentStream, @"<([0-9A-Fa-f]+)>\s*Tj"))
        {
            string hx = tj.Groups[1].Value;
            for (int h = 0; h < hx.Length; h += 4)
                if (hx.Substring(h, 4) == "0000") tabHasNotdef = true;
        }
        WriteTempBytes("test-tab.pdf", tabPdf);
        bool tabRenders = await VerifyPdfRendersNonBlankAsync(Path.Combine(scratch, "test-tab.pdf"));
        Check("Tab expands to 4 spaces and control chars < U+0020 emit no .notdef box (Segoe UI + Helvetica fallback)",
              !tabHasNotdef && tabDec.Contains("A    BC") && tabDec.Split('\n').Length == 2 && tabRenders && tabDeep.DeepIssues.Count == 0,
              $"decoded={tabDec.Replace("\n", " | ")}, has0000={tabHasNotdef}");
    });

    // Minor 5: Pass 1 and Pass 2 skip the same whitespace-only runs (solo NBSP embeds 0 Type0 fonts AND emits 0 BT/Tj operators) - kills arg09
    SafeStep("Whitespace-only lines (solo NBSP / tabs) are skipped identically in Pass 1 and Pass 2 (0 Type0 fonts and 0 BT/Tj)", () =>
    {
        var soloNbspPage = new PdfVectorPage(
            300, 120, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText> { new(20f, 40f, 14f, "#000000", "\u00A0", "Segoe UI"), new(20f, 60f, 14f, "#000000", " \t ", "Arial") });
        byte[] soloNbspPdf = PdfExporter.CreateVector(new[] { soloNbspPage });
        var soloNbspDeep = InspectVectorPdfDeep(soloNbspPdf);
        bool anyTextOps = false;
        foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(soloNbspPdf), @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int l = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            using var ms = new MemoryStream(soloNbspPdf, m.Index + m.Length, l);
            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
            using var om = new MemoryStream();
            zl.CopyTo(om);
            string decStream = Encoding.Latin1.GetString(om.ToArray());
            if (decStream.Contains("BT ", StringComparison.Ordinal) || decStream.Contains(" Tj", StringComparison.Ordinal))
                anyTextOps = true;
        }
        bool emptyDecoded = soloNbspDeep.DecodedPages.All(p => p.Length == 0);
        Check("Whitespace-only lines (solo NBSP / tabs) are skipped identically in Pass 1 and Pass 2 (0 Type0 fonts and 0 BT/Tj, kills arg09)",
              soloNbspDeep.TotalSubsetsChecked == 0 && soloNbspDeep.DeepIssues.Count == 0 && emptyDecoded && !anyTextOps,
              $"subsets={soloNbspDeep.TotalSubsetsChecked}, emptyDecoded={emptyDecoded}, anyTextOps={anyTextOps}");
    });

    // Minor 7: Unique 6-letter subset tags, style-correct /FontName, /Flags, no redundant Tm, synth-bold stroke width update
    SafeStep("Line starting with oblique emits single Tm; differing-size synthetic-bold runs update stroke width; /Flags reflects FixedPitch+Italic", () =>
    {
        var synthCheckPage = new PdfVectorPage(
            500, 200, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(20f, 40f, 16f, "#000000", "ObliqueStart", "Cambria Math",
                    new List<PdfVectorTextRun> { new("ObliqueStart", 16f, "Cambria Math", false, true) }),
                new(20f, 80f, 16f, "#000000", "Bold16 Bold24", "Cambria Math",
                    new List<PdfVectorTextRun>
                    {
                        new("Bold16 ", 16f, "Cambria Math", true, false),
                        new("Bold24", 24f, "Cambria Math", true, false),
                    }),
                new(20f, 120f, 12f, "#000000", "MonoItalic", "Consolas",
                    new List<PdfVectorTextRun> { new("MonoItalic", 12f, "Consolas", false, true) }),
            });
        byte[] synthCheckPdf = PdfExporter.CreateVector(new[] { synthCheckPage });
        var synthCheckDeep = InspectVectorPdfDeep(synthCheckPdf);
        string synthCheckContent = "";
        foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(synthCheckPdf), @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int l = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            using var ms = new MemoryStream(synthCheckPdf, m.Index + m.Length, l);
            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
            using var om = new MemoryStream();
            zl.CopyTo(om);
            string s = Encoding.Latin1.GetString(om.ToArray());
            if (s.Contains("BT ", StringComparison.Ordinal)) synthCheckContent = s;
        }
        var btBlocks = Regex.Matches(synthCheckContent, @"BT .*?ET", RegexOptions.Singleline);
        int tmCountObliqueStart = btBlocks.Count > 0 ? Regex.Matches(btBlocks[0].Value, @"\bTm\b").Count : -1;
        int tmCountBoldLine = btBlocks.Count > 1 ? Regex.Matches(btBlocks[1].Value, @"\bTm\b").Count : -1;
        bool hasBothBoldWidths = btBlocks.Count > 1 && btBlocks[1].Value.Contains("0.36 w", StringComparison.Ordinal) && btBlocks[1].Value.Contains("0.54 w", StringComparison.Ordinal);
        bool flagsOk = Encoding.Latin1.GetString(synthCheckPdf).Contains("/Flags 97 ", StringComparison.Ordinal); // Consolas-Italic = 32|1|64 = 97
        Check("Line starting with oblique emits single Tm; differing-size synthetic-bold runs update stroke width; /Flags reflects FixedPitch+Italic",
              tmCountObliqueStart == 1 && tmCountBoldLine == 1 && hasBothBoldWidths && flagsOk && synthCheckDeep.DeepIssues.Count == 0,
              $"tmCount={tmCountObliqueStart}, tmBold={tmCountBoldLine}, bothWidths={hasBothBoldWidths}, flags97={flagsOk}");
    });

    // Major 1: Per-export font caching check + CreateSubset preloadedTtf contract (kills arg21)
    SafeStep("CreateVector caches font files per export & CreateSubset honors preloadedTtf (kills arg21)", () =>
    {
        var cacheLines = new List<PdfVectorText>();
        string[] threeFams = { "Segoe UI", "Arial", "Cambria" };
        for (int li = 0; li < 200; li++)
        {
            string fam = threeFams[li % 3];
            cacheLines.Add(new PdfVectorText(20f, 20f + li * 16f, 12f, "#000000", $"Line {li}: Sağlık ve perché", fam));
        }
        var cachePage = new PdfVectorPage(800, 3400, 0, 0, "#FFFFFF", new(), new(), new(), cacheLines);
        _ = PdfExporter.CreateVector(new[] { cachePage });
        Check("CreateVector caches font files per export (200 lines x 3 fonts triggers exactly 3 TrueTypeFont loads)",
              PdfExporter.LastExportFontLoadCount == 3,
              $"loads={PdfExporter.LastExportFontLoadCount}");

        var preloadedSegoe = TrueTypeFont.Load(segoeUiRegularPath, 0);
        var unbackedResolved = new ResolvedFont(Path.Combine(scratch, "unbacked-preload-should-not-read-disk.ttf"), 0, "SegoeUI", "Segoe UI", false, false);
        var preloadedSub = FontSubsetter.CreateSubset(unbackedResolved, new[] { (int)'A', (int)'B', (int)'ğ' }, preloadedSegoe);
        var preloadedParsed = preloadedSub != null ? ParseRawTtf(preloadedSub.FontBytes, 0) : default;
        Check("FontSubsetter.CreateSubset uses preloadedTtf without re-reading disk and produces valid subset TTF bytes (kills arg21)",
              preloadedSub != null && preloadedParsed.Issues != null && preloadedParsed.Issues.Count == 0 &&
              preloadedParsed.Cmap.ContainsKey('A') && preloadedParsed.Cmap.ContainsKey('B') && preloadedParsed.Cmap.ContainsKey('ğ'),
              preloadedSub == null ? "returned null" : $"bytes={preloadedSub.FontBytes.Length}, issues={preloadedParsed.Issues?.Count ?? -1}");
    });

    // ===========================================================================
    // 7. Surrogate Pair Unicode Support (Characters > 0xFFFF) & CreateSubset surrogate filter (kills arg22)
    // ===========================================================================
    SafeStep("ToUnicode CMap surrogate pair & CreateSubset surrogate filter", () =>
    {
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

        // Kill arg22-surr-filter-subset: passing lone surrogate code points directly to CreateSubset must exclude 0xD800..0xDFFF from produced TTF cmap bytes
        var segoeRes = FontSubsetter.ResolveFont("Segoe UI")!;
        var surrFilterSub = FontSubsetter.CreateSubset(segoeRes, new[] { (int)'A', 0xD800, 0xDC00, 0xDFFF });
        bool hasSurrogateCmapSegment = false;
        bool hasSurrogateInDict = false;
        int fmt4SegCount = -1;
        if (surrFilterSub != null)
        {
            hasSurrogateInDict = surrFilterSub.CodePointToGid.ContainsKey(0xD800) ||
                                 surrFilterSub.CodePointToGid.ContainsKey(0xDC00) ||
                                 surrFilterSub.CodePointToGid.ContainsKey(0xDFFF);
            var parsedSub = ParseRawTtf(surrFilterSub.FontBytes, 0);
            if (parsedSub.Tables.TryGetValue("cmap", out var cmapTbl))
            {
                byte[] fb = surrFilterSub.FontBytes;
                uint cOff = cmapTbl.Off;
                ushort subCnt = ReadU16(fb, (int)cOff + 2);
                for (int i = 0; i < subCnt; i++)
                {
                    int sPos = (int)(cOff + ReadU32(fb, (int)cOff + 8 + i * 8));
                    if (ReadU16(fb, sPos) == 4)
                    {
                        fmt4SegCount = ReadU16(fb, sPos + 6) / 2;
                        int endP = sPos + 14;
                        int startP = endP + fmt4SegCount * 2 + 2;
                        for (int s = 0; s < fmt4SegCount; s++)
                        {
                            ushort ec = ReadU16(fb, endP + s * 2);
                            ushort sc = ReadU16(fb, startP + s * 2);
                            if (sc == 0xFFFF && ec == 0xFFFF) continue;
                            if (ec >= 0xD800 && sc <= 0xDFFF) hasSurrogateCmapSegment = true;
                        }
                    }
                }
            }
        }
        Check("FontSubsetter.CreateSubset excludes surrogate code points 0xD800..0xDFFF from TTF cmap table bytes (kills arg22)",
              surrFilterSub != null && !hasSurrogateCmapSegment && !hasSurrogateInDict && fmt4SegCount == 2,
              $"hasSeg={hasSurrogateCmapSegment}, hasDict={hasSurrogateInDict}, segCount={fmt4SegCount}");
    });

    // ===========================================================================
    // 8. Style-Matched Character Fallback to Segoe UI & Fuzz Robustness
    // ===========================================================================
    SafeStep("Style-matched character fallback & lone surrogates (kills arg05)", () =>
    {
        var fbPage = new PdfVectorPage(
            500, 240, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(20f, 40f, 14f, "#000000", "Reg: \u0237", "Courier New",
                    new List<PdfVectorTextRun> { new("Reg: \u0237", 14f, "Courier New", false, false) }),
                new(20f, 70f, 14f, "#000000", "Bold: \u0237", "Courier New",
                    new List<PdfVectorTextRun> { new("Bold: \u0237", 14f, "Courier New", true, false) }),
                new(20f, 100f, 14f, "#000000", "Ital: \u0237", "Courier New",
                    new List<PdfVectorTextRun> { new("Ital: \u0237", 14f, "Courier New", false, true) }),
                new(20f, 130f, 14f, "#000000", "BI: \u0237", "Courier New",
                    new List<PdfVectorTextRun> { new("BI: \u0237", 14f, "Courier New", true, true) }),
            });
        byte[] fbPdf = PdfExporter.CreateVector(new[] { fbPage });
        var fbDeep = InspectVectorPdfDeep(fbPdf);
        bool hasFbReg = fbDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+SegoeUI$"));
        bool hasFbBold = fbDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+SegoeUI-Bold$"));
        bool hasFbItal = fbDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+SegoeUI-Italic$"));
        bool hasFbBi = fbDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+SegoeUI-BoldItalic$"));
        Check("Missing glyph (U+0237 in Courier New) falls back to style-matched Segoe UI (Regular/Bold/Italic/BoldItalic)",
              PdfExporter.LastExportFallbackCount == 4 && hasFbReg && hasFbBold && hasFbItal && hasFbBi && fbDeep.DeepIssues.Count == 0,
              $"fallbacks={PdfExporter.LastExportFallbackCount}, fonts=[{string.Join(",", fbDeep.Type0BaseFonts)}]");

        // Lone surrogate robustness check: Segoe UI emits U+FFFD directly, Arial (lacks U+FFFD) falls back to Segoe UI U+FFFD (kills arg05), Helvetica skips cleanly
        var loneSurrPage = new PdfVectorPage(
            300, 180, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(10f, 20f, 12f, "#000000", "A\uD800B\uDC00C", "Segoe UI"),
                new(10f, 50f, 12f, "#000000", "P\uD800Q\uDC00R", "Arial"),
                new(10f, 80f, 12f, "#000000", "X\uD800Y\uDFFFZ", "NonExistentFont_Surr"),
            });
        byte[] loneSurrPdf = PdfExporter.CreateVector(new[] { loneSurrPage });
        int loneFallbacks = PdfExporter.LastExportFallbackCount;
        var loneDeep = InspectVectorPdfDeep(loneSurrPdf);
        string loneDecoded = string.Join("\n", loneDeep.DecodedPages).Trim();
        bool arialFellBackToSegoe = loneDeep.Type0BaseFonts.Any(n => Regex.IsMatch(n, @"^[A-Z]{6}\+SegoeUI$")) && loneFallbacks >= 2;
        Check("Lone surrogates emit U+FFFD in Segoe UI, fall back to Segoe UI U+FFFD in Arial (kills arg05), skip in Helvetica, and never throw",
              loneDecoded.Contains("A\uFFFDB\uFFFDC") &&
              loneDecoded.Contains("P\uFFFDQ\uFFFDR") &&
              loneDecoded.Contains("XYZ") &&
              arialFellBackToSegoe &&
              loneDeep.DeepIssues.Count == 0,
              $"fallbacks={loneFallbacks}, decoded=\"{loneDecoded.Replace("\uFFFD", "\\uFFFD").Replace("\n", " | ")}\"");
    });

    // ===========================================================================
    // 8b. Invisible-kept-on-copy characters (Owner ruling 2026-11-17)
    //     U+200B..U+200F, U+2060..U+2064, U+FEFF, U+FE00..U+FE0F, U+E0100..U+E01EF
    // ===========================================================================
    async Task<(int Width, int Height, int MaxX, int Ink, byte[] Bgra)> RenderPdfPagePixelsAsync(byte[] pdfBytes, string _tempName)
    {
        EnsureRenderWorker();
        var stdin = renderWorker!.StandardInput.BaseStream;
        var stdout = renderWorker.StandardOutput.BaseStream;
        byte[] lenBuf = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(lenBuf, pdfBytes.Length);
        await stdin.WriteAsync(lenBuf);
        await stdin.WriteAsync(pdfBytes);
        await stdin.FlushAsync();

        byte[] hdr = new byte[20];
        int hRead = 0;
        while (hRead < 20)
        {
            int n = await stdout.ReadAsync(hdr.AsMemory(hRead, 20 - hRead));
            if (n == 0) throw new EndOfStreamException("Render worker exited unexpectedly");
            hRead += n;
        }
        int w = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(0, 4));
        int h = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(4, 4));
        int maxX = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(8, 4));
        int ink = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(12, 4));
        int pxLen = BinaryPrimitives.ReadInt32LittleEndian(hdr.AsSpan(16, 4));
        byte[] px = new byte[pxLen];
        int pOff = 0;
        while (pOff < pxLen)
        {
            int n = await stdout.ReadAsync(px.AsMemory(pOff, pxLen - pOff));
            if (n == 0) throw new EndOfStreamException("Render worker exited unexpectedly");
            pOff += n;
        }
        renderWorkerCount++;
        return (w, h, maxX, ink, px);
    }

    byte[] MakeSingleLineVectorPdf(string text, string font, bool bold = false, bool italic = false, double angle = 0) =>
        PdfExporter.CreateVector(new[]
        {
            new PdfVectorPage(240, 80, 0, 0, "#FFFFFF",
                new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
                new List<PdfVectorText>
                {
                    new(20f, 40f, 16f, "#000000", text, font,
                        new List<PdfVectorTextRun> { new(text, 16f, font, bold, italic) },
                        Angle: angle, CentreX: 120, CentreY: 40)
                })
        });

    await SafeStepAsync("All 267 invisible-kept-on-copy code points: zero ink, zero advance, exact extraction, no extra fallback across all 8 fonts + Helvetica", async () =>
    {
        var allInvs = GetAllTargetInvisibleCps();
        var invFonts = testFonts.Concat(new[] { "NonExistentFont_Inv" }).ToArray();

        int wsBad = allInvs.Count(cp => string.IsNullOrWhiteSpace(char.ConvertFromUtf32(cp)));
        int deepBad = 0;
        var deepDetails = new List<string>();

        // 1. Deep PDF/TTF + ToUnicode/ActualText round-trip for every single one of the 267 code points x 9 fonts
        foreach (var font in invFonts)
        {
            bool isHelv = font.StartsWith("NonExistent", StringComparison.Ordinal);
            int expectedSubsets = isHelv ? 0 : 1;
            foreach (int cp in allInvs)
            {
                string s = char.ConvertFromUtf32(cp);
                foreach (var (text, exp) in new[] { ("A" + s + "B", "A" + s + "B"), (s, s) })
                {
                    byte[] pdf = MakeSingleLineVectorPdf(text, font);
                    int fbCount = PdfExporter.LastExportFallbackCount;
                    var deep = InspectVectorPdfDeep(pdf);
                    string dec = string.Join("", deep.DecodedPages).TrimEnd('\n');
                    if (deep.DeepIssues.Count > 0 || deep.TotalSubsetsChecked != expectedSubsets || fbCount != 0 || dec != exp)
                    {
                        deepBad++;
                        if (deepDetails.Count < 8)
                            deepDetails.Add($"{font} U+{cp:X4}: issues={deep.DeepIssues.Count} subs={deep.TotalSubsetsChecked} fb={fbCount} decLen={dec.Length}/expLen={exp.Length}");
                    }
                }
            }
        }
        Check($"All {allInvs.Count} invisible code points x {invFonts.Length} fonts ({allInvs.Count * invFonts.Length * 2} exports) pass deep TTF/ToUnicode/ActualText round-trip with 0 extra fallback subsets",
              wsBad == 0 && deepBad == 0,
              $"wsBad={wsBad}, bad={deepBad}" + (deepDetails.Count > 0 ? " | " + string.Join("; ", deepDetails) : ""));

        // 2. Windows.Data.Pdf pixel proof: zero ink on solo AND byte-for-byte identical BGRA pixels ("A"+inv+"B" == "AB")
        var bmpPlusBoundary = allInvs.Where(cp => cp <= 0xFFFF).Concat(new[] { 0xE0100, 0xE0177, 0xE01EF }).ToList();
        var suppBatches = new List<string>();
        for (int off = 0xE0100; off <= 0xE01EF; off += 60)
        {
            var bSb = new StringBuilder();
            for (int cp = off; cp < off + 60 && cp <= 0xE01EF; cp++) bSb.Append(char.ConvertFromUtf32(cp));
            suppBatches.Add(bSb.ToString());
        }

        int renderBad = 0;
        var renderDetails = new List<string>();
        foreach (var font in invFonts)
        {
            var basePx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("AB", font), $"inv-base-{font.Replace(" ", "_")}.pdf");
            if (basePx.Ink == 0)
            {
                renderBad++;
                renderDetails.Add($"{font}: baseline AB rendered blank");
                continue;
            }

            foreach (int cp in bmpPlusBoundary)
            {
                string s = char.ConvertFromUtf32(cp);
                var abPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("A" + s + "B", font), "inv-ab.pdf");
                var soloPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf(s, font), "inv-solo.pdf");
                if (soloPx.Ink != 0 || abPx.MaxX != basePx.MaxX || abPx.Ink != basePx.Ink || !abPx.Bgra.AsSpan().SequenceEqual(basePx.Bgra))
                {
                    renderBad++;
                    if (renderDetails.Count < 8)
                        renderDetails.Add($"{font} U+{cp:X4}: soloInk={soloPx.Ink}, ab=({abPx.MaxX},{abPx.Ink}) vs base=({basePx.MaxX},{basePx.Ink})");
                }
            }

            for (int bi = 0; bi < suppBatches.Count; bi++)
            {
                string batch = suppBatches[bi];
                var abPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("A" + batch + "B", font), "inv-batch-ab.pdf");
                var soloPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf(batch, font), "inv-batch-solo.pdf");
                if (soloPx.Ink != 0 || abPx.MaxX != basePx.MaxX || abPx.Ink != basePx.Ink || !abPx.Bgra.AsSpan().SequenceEqual(basePx.Bgra))
                {
                    renderBad++;
                    if (renderDetails.Count < 8)
                        renderDetails.Add($"{font} suppBatch[{bi}]: soloInk={soloPx.Ink}, ab=({abPx.MaxX},{abPx.Ink}) vs base=({basePx.MaxX},{basePx.Ink})");
                }
            }
        }
        Check($"Windows.Data.Pdf pixel proof across all {invFonts.Length} fonts (27 BMP + 3 supp individual + 4 supp batches covering all 267 code points): solo ink == 0 and A+inv+B BGRA == AB",
              renderBad == 0,
              $"bad={renderBad}" + (renderDetails.Count > 0 ? " | " + string.Join("; ", renderDetails) : ""));
    });

    await SafeStepAsync("Invisible character scenarios: ZWJ emoji, VS present/missing, solo invisibles, leading U+FEFF, Turkish U+200B, and rotated lines", async () =>
    {
        // 1. ZWJ inside emoji / symbol sequence
        string[] zwjSymbolFonts = { "Segoe UI", "Arial", "Times New Roman", "Courier New", "Consolas" };
        int zwjOk = 0;
        foreach (var f in zwjSymbolFonts)
        {
            var baseSym = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("\u2665\u2665", f), "zwj-base.pdf");
            byte[] zwjPdf = MakeSingleLineVectorPdf("\u2665\u200D\u2665", f);
            int fb = PdfExporter.LastExportFallbackCount;
            var deep = InspectVectorPdfDeep(zwjPdf);
            var zwjPx = await RenderPdfPagePixelsAsync(zwjPdf, "zwj-test.pdf");
            string dec = string.Join("", deep.DecodedPages).TrimEnd('\n');
            if (baseSym.Ink > 0 && fb == 0 && deep.DeepIssues.Count == 0 && deep.TotalSubsetsChecked == 1 && dec == "\u2665\u200D\u2665" &&
                zwjPx.Bgra.AsSpan().SequenceEqual(baseSym.Bgra))
                zwjOk++;
        }
        // Real surrogate-pair emoji ZWJ sequence (U+1F468 U+200D U+1F4BB) -> no throw, U+200D kept with 0 advance/ink
        byte[] emojiZwjSegoe = MakeSingleLineVectorPdf("\U0001F468\u200D\U0001F4BB", "Segoe UI");
        var emojiDeepSegoe = InspectVectorPdfDeep(emojiZwjSegoe);
        string emojiDecSegoe = string.Join("", emojiDeepSegoe.DecodedPages).TrimEnd('\n');
        byte[] emojiZwjHelv = MakeSingleLineVectorPdf("\U0001F468\u200D\U0001F4BB", "NonExistentFont_Emoji");
        var emojiDeepHelv = InspectVectorPdfDeep(emojiZwjHelv);
        string emojiDecHelv = string.Join("", emojiDeepHelv.DecodedPages).TrimEnd('\n');
        Check("ZWJ inside emoji/symbol sequences: zero ink/advance, no extra subset, exact ZWJ extraction, no throw",
              zwjOk == zwjSymbolFonts.Length && emojiDeepSegoe.DeepIssues.Count == 0 && emojiDecSegoe.Contains('\u200D') &&
              emojiDeepHelv.DeepIssues.Count == 0 && emojiDecHelv == "?\u200D?",
              $"zwjSym={zwjOk}/{zwjSymbolFonts.Length}, emojiHelv=\"{emojiDecHelv}\"");

        // 2. Variation selector after a char font HAS (Cambria Math U+1D400 + U+E0100, Segoe UI A + U+FE00) and after one it LACKS (Courier New U+0237 + U+FE00 fallback + Segoe UI U+FFF0 + U+FE00)
        var cmBasePx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("\U0001D400", "Cambria Math"), "vs-cm-base.pdf");
        byte[] cmVsPdf = MakeSingleLineVectorPdf("\U0001D400\U000E0100", "Cambria Math");
        var cmVsDeep = InspectVectorPdfDeep(cmVsPdf);
        var cmVsPx = await RenderPdfPagePixelsAsync(cmVsPdf, "vs-cm-test.pdf");
        bool cmVsOk = cmBasePx.Ink > 0 && PdfExporter.LastExportFallbackCount == 0 && cmVsDeep.DeepIssues.Count == 0 &&
                      cmVsDeep.TotalSubsetsChecked == 1 &&
                      string.Join("", cmVsDeep.DecodedPages).TrimEnd('\n') == "\U0001D400\U000E0100" &&
                      cmVsPx.Bgra.AsSpan().SequenceEqual(cmBasePx.Bgra);

        int fbVsOk = 0;
        foreach (var (b, i) in new[] { (false, false), (true, false), (false, true), (true, true) })
        {
            var baseFbPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("A\u0237B", "Courier New", b, i), "vs-fb-base.pdf");
            byte[] vsFbPdf = MakeSingleLineVectorPdf("A\u0237\uFE00B", "Courier New", b, i);
            int fb = PdfExporter.LastExportFallbackCount;
            var deep = InspectVectorPdfDeep(vsFbPdf);
            var vsFbPx = await RenderPdfPagePixelsAsync(vsFbPdf, "vs-fb-test.pdf");
            string dec = string.Join("", deep.DecodedPages).TrimEnd('\n');
            if (baseFbPx.Ink > 0 && fb == 1 && deep.DeepIssues.Count == 0 && deep.TotalSubsetsChecked == 2 &&
                dec == "A\u0237\uFE00B" && vsFbPx.Bgra.AsSpan().SequenceEqual(baseFbPx.Bgra))
                fbVsOk++;
        }
        var notdefBasePx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("\uFFF0", "Segoe UI"), "vs-nd-base.pdf");
        byte[] notdefVsPdf = MakeSingleLineVectorPdf("\uFFF0\uFE00", "Segoe UI");
        var notdefVsDeep = InspectVectorPdfDeep(notdefVsPdf);
        var notdefVsPx = await RenderPdfPagePixelsAsync(notdefVsPdf, "vs-nd-test.pdf");
        bool notdefVsOk = notdefBasePx.Ink > 0 && notdefVsDeep.DeepIssues.Count == 0 && !notdefVsDeep.AnyNotdefMapped &&
                          string.Join("", notdefVsDeep.DecodedPages).TrimEnd('\n') == "\uFE00" &&
                          notdefVsPx.Bgra.AsSpan().SequenceEqual(notdefBasePx.Bgra);
        Check("Variation selector after present glyph (U+1D400+U+E0100), fallback glyph (Courier New U+0237+U+FE00 x 4 styles), and missing .notdef (U+FFF0+U+FE00): zero ink/advance and exact extraction",
              cmVsOk && fbVsOk == 4 && notdefVsOk,
              $"cmVsOk={cmVsOk}, fbVsOk={fbVsOk}/4, notdefVsOk={notdefVsOk}");

        // 3. U+FEFF at start of box & U+200B between two Turkish words & solo-invisible strings
        int boxTrOk = 0;
        foreach (var f in testFonts.Concat(new[] { "NonExistentFont_Box" }))
        {
            var helloBase = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("Hello", f), "box-base.pdf");
            byte[] bomPdf = MakeSingleLineVectorPdf("\uFEFFHello", f);
            var bomDeep = InspectVectorPdfDeep(bomPdf);
            var bomPx = await RenderPdfPagePixelsAsync(bomPdf, "box-bom.pdf");
            bool bomOk = bomDeep.DeepIssues.Count == 0 &&
                         string.Join("", bomDeep.DecodedPages).TrimEnd('\n') == "\uFEFFHello" &&
                         bomPx.Bgra.AsSpan().SequenceEqual(helloBase.Bgra);

            bool isHelv = f.StartsWith("NonExistent", StringComparison.Ordinal);
            bool trOk = true;
            if (!isHelv)
            {
                var trBase = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("Sağlıkışık", f), "tr-base.pdf");
                byte[] trPdf = MakeSingleLineVectorPdf("Sağlık\u200Bışık", f);
                var trDeep = InspectVectorPdfDeep(trPdf);
                var trPx = await RenderPdfPagePixelsAsync(trPdf, "tr-inv.pdf");
                trOk = trDeep.DeepIssues.Count == 0 && PdfExporter.LastExportFallbackCount == 0 &&
                       string.Join("", trDeep.DecodedPages).TrimEnd('\n') == "Sağlık\u200Bışık" &&
                       trPx.Bgra.AsSpan().SequenceEqual(trBase.Bgra);
            }

            const string mixedInv = "\u200B\u200C\u200D\u200E\u200F\u2060\u2064\uFEFF\uFE00\uFE0F\U000E0100\U000E01EF";
            byte[] soloMixPdf = MakeSingleLineVectorPdf(mixedInv, f);
            var soloMixDeep = InspectVectorPdfDeep(soloMixPdf);
            var soloMixPx = await RenderPdfPagePixelsAsync(soloMixPdf, "solo-mix.pdf");
            bool soloOk = soloMixDeep.DeepIssues.Count == 0 && PdfExporter.LastExportFallbackCount == 0 &&
                          string.Join("", soloMixDeep.DecodedPages).TrimEnd('\n') == mixedInv &&
                          soloMixPx.Ink == 0 && soloMixPx.MaxX == -1;
            if (bomOk && trOk && soloOk) boxTrOk++;
        }
        Check("Leading U+FEFF, U+200B between Turkish words (Sağlık\\u200Bışık), and solo mixed invisibles: 0 ink, 0 advance, exact extraction across all fonts + Helvetica",
              boxTrOk == testFonts.Length + 1,
              $"passed={boxTrOk}/{testFonts.Length + 1}");

        // 4. Rotated line (including rotated multi-run synthetic oblique in Cambria Math)
        byte[] rotBasePdf = PdfExporter.CreateVector(new[]
        {
            new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", new(), new(), new(),
                new List<PdfVectorText>
                {
                    new(40f, 90f, 16f, "#000000", "Sağlıkışık", "Segoe UI", Angle: 30, CentreX: 160, CentreY: 100),
                    new(40f, 130f, 16f, "#000000", "Upright Slanted", "Cambria Math",
                        new List<PdfVectorTextRun>
                        {
                            new("Upright ", 16f, "Cambria Math", false, false),
                            new("Slanted", 16f, "Cambria Math", false, true),
                        },
                        Angle: 30, CentreX: 160, CentreY: 100),
                })
        });
        byte[] rotInvPdf = PdfExporter.CreateVector(new[]
        {
            new PdfVectorPage(320, 200, 0, 0, "#FFFFFF", new(), new(), new(),
                new List<PdfVectorText>
                {
                    new(40f, 90f, 16f, "#000000", "Sağlık\u200Bışık", "Segoe UI", Angle: 30, CentreX: 160, CentreY: 100),
                    new(40f, 130f, 16f, "#000000", "Upright\u200B \uFEFFSlanted\U000E0100", "Cambria Math",
                        new List<PdfVectorTextRun>
                        {
                            new("Upright\u200B ", 16f, "Cambria Math", false, false),
                            new("\uFEFFSlanted\U000E0100", 16f, "Cambria Math", false, true),
                        },
                        Angle: 30, CentreX: 160, CentreY: 100),
                })
        });
        var rotBasePx = await RenderPdfPagePixelsAsync(rotBasePdf, "rot-base.pdf");
        var rotInvPx = await RenderPdfPagePixelsAsync(rotInvPdf, "rot-inv.pdf");
        var rotInvDeep = InspectVectorPdfDeep(rotInvPdf);
        string rotDec = string.Join("", rotInvDeep.DecodedPages);
        Check("Rotated lines (Segoe UI Turkish U+200B + Cambria Math multi-run synthetic oblique with U+200B/U+FEFF/U+E0100): pixel-identical and exact extraction",
              rotInvDeep.DeepIssues.Count == 0 && PdfExporter.LastExportFallbackCount == 0 &&
              rotInvPx.Bgra.AsSpan().SequenceEqual(rotBasePx.Bgra) &&
              rotDec.Contains("Sağlık\u200Bışık") && rotDec.Contains("Upright\u200B \uFEFFSlanted\U000E0100"),
              $"pixelMatch={rotInvPx.Bgra.AsSpan().SequenceEqual(rotBasePx.Bgra)}, issues={rotInvDeep.DeepIssues.Count}");
    });

    // Harness round 3: kill na01-na06 (range widening boundaries), na08 + Minor 2 (GetGlyphWidths), na19 (Helvetica cumWidthPt -> oblique)
    await SafeStepAsync("Invisible range boundaries, GetGlyphWidths, and Helvetica-to-oblique cumWidthPt", async () =>
    {
        // 1. Boundary code points just outside each IsInvisibleKeepOnCopy range must stay drawn and keep non-zero width (kills na01-na06, r3a07, r3a08)
        int[] outsideBoundaries = { 0x200A, 0x2010, 0x205F, 0x2065, 0xFDFF, 0xFE10, 0xFEFE, 0xFF00, 0xE00FF, 0xE01F0 };
        var baseBoundaryPx = await RenderPdfPagePixelsAsync(MakeSingleLineVectorPdf("AB", "Segoe UI"), "bound-base.pdf");
        int boundBad = 0;
        var boundFails = new List<string>();
        foreach (int cp in outsideBoundaries)
        {
            string s = char.ConvertFromUtf32(cp);
            byte[] soloPdf = MakeSingleLineVectorPdf(s, "Segoe UI");
            var soloPx = await RenderPdfPagePixelsAsync(soloPdf, $"bound-solo-{cp:X}.pdf");
            byte[] abPdf = MakeSingleLineVectorPdf("A" + s + "B", "Segoe UI");
            var abPx = await RenderPdfPagePixelsAsync(abPdf, $"bound-ab-{cp:X}.pdf");
            var abDeep = InspectVectorPdfDeep(abPdf);
            var wMatch = Regex.Match(Encoding.Latin1.GetString(abPdf), @"/W\s*\[(.*?)\]\s*>>", RegexOptions.Singleline);
            bool widthPositive = wMatch.Success && Regex.Matches(wMatch.Groups[1].Value, @"\[([^\]]+)\]").Cast<Match>()
                .SelectMany(m => m.Groups[1].Value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
                .All(tok => int.TryParse(tok, NumberStyles.Integer, CultureInfo.InvariantCulture, out int w) && w > 0);
            bool pixelChanged = !abPx.Bgra.AsSpan().SequenceEqual(baseBoundaryPx.Bgra) && abPx.MaxX > baseBoundaryPx.MaxX;
            bool inkOk = (cp == 0x200A || cp == 0x205F) ? true : soloPx.Ink > 0;
            if (!widthPositive || !pixelChanged || !inkOk || abDeep.DeepIssues.Count > 0)
            {
                boundBad++;
                if (boundFails.Count < 4)
                    boundFails.Add($"U+{cp:X4}(wOk={widthPositive},px={pixelChanged},ink={soloPx.Ink},maxX={abPx.MaxX}/{baseBoundaryPx.MaxX})");
            }
        }
        Check("Code points just outside IsInvisibleKeepOnCopy ranges stay drawn and keep non-zero width (kills na01-na06)",
              boundBad == 0, $"bad={boundBad} | {string.Join("; ", boundFails)}");

        // 2. FontSubsetter.GetGlyphWidths returns 0 for invisibles on mapped TTFs, null/OTF fallbacks, and corrupt-font catch fallback (kills na08, r3a04 + verifies Minor 2 & Minor 3)
        var gwChars = new HashSet<char> { 'A', '\u200B', '\u200D', '\uFEFF', '\uFE00' };
        var gwConsolas = FontSubsetter.GetGlyphWidths("Consolas", gwChars);
        var gwMissing = FontSubsetter.GetGlyphWidths("NonExistentFont_XYZ", gwChars);
        var gwOtf = FontSubsetter.GetGlyphWidths("ROGFonts-Regular", gwChars);
        string userFontsDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft", "Windows", "Fonts");
        Directory.CreateDirectory(userFontsDir);
        string corruptFontName = $"_efp_corrupt_{Environment.ProcessId}_{Guid.NewGuid():N}";
        string corruptFontPath = Path.Combine(userFontsDir, corruptFontName + ".ttf");
        Dictionary<char, int> gwCorrupt;
        try
        {
            using (var lockStream = new FileStream(corruptFontPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                lockStream.Write(new byte[] { 0x00, 0x01, 0x02, 0x03 });
                lockStream.Flush();
                gwCorrupt = FontSubsetter.GetGlyphWidths(corruptFontName, gwChars);
            }
        }
        finally
        {
            try { if (File.Exists(corruptFontPath)) File.Delete(corruptFontPath); } catch { }
        }
        bool gwOk = gwConsolas['A'] > 0 && gwMissing['A'] == 600 && gwOtf['A'] == 600 && gwCorrupt['A'] == 600 &&
                    new[] { '\u200B', '\u200D', '\uFEFF', '\uFE00' }.All(c => gwConsolas[c] == 0 && gwMissing[c] == 0 && gwOtf[c] == 0 && gwCorrupt[c] == 0);
        Check("FontSubsetter.GetGlyphWidths returns 0 for invisible code points on mapped TTF, missing/OTF fonts, and corrupt-font catch fallback (kills na08, r3a04, Minor 2, Minor 3)",
              gwOk, $"consolas=({gwConsolas['A']},{gwConsolas['\u200B']}), missing=({gwMissing['A']},{gwMissing['\u200B']}), otf=({gwOtf['A']},{gwOtf['\u200B']}), corrupt=({gwCorrupt['A']},{gwCorrupt['\u200B']})");

        // 3. Helvetica fallback run followed on the same line by a synthetic-oblique run advances cumWidthPt (kills na19)
        byte[] helvOnlyPdf = PdfExporter.CreateVector(new[]
        {
            new PdfVectorPage(320, 80, 0, 0, "#FFFFFF", new(), new(), new(),
                new List<PdfVectorText>
                {
                    new(20f, 40f, 16f, "#000000", "Helv", "NonExistentFont_Helv",
                        new List<PdfVectorTextRun> { new("Helv", 16f, "NonExistentFont_Helv", false, false) })
                })
        });
        byte[] helvObliquePdf = PdfExporter.CreateVector(new[]
        {
            new PdfVectorPage(320, 80, 0, 0, "#FFFFFF", new(), new(), new(),
                new List<PdfVectorText>
                {
                    new(20f, 40f, 16f, "#000000", "HelvOblique", "NonExistentFont_Helv",
                        new List<PdfVectorTextRun>
                        {
                            new("Helv", 16f, "NonExistentFont_Helv", false, false),
                            new("Oblique", 16f, "Cambria Math", false, true),
                        })
                })
        });
        var helvOnlyPx = await RenderPdfPagePixelsAsync(helvOnlyPdf, "helv-only.pdf");
        var helvObliquePx = await RenderPdfPagePixelsAsync(helvObliquePdf, "helv-oblique.pdf");
        string helvObliqueStream = "";
        foreach (Match m in Regex.Matches(Encoding.Latin1.GetString(helvObliquePdf), @"<< /Length (\d+) /Filter /FlateDecode >>\nstream\n"))
        {
            int l = int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
            using var ms = new MemoryStream(helvObliquePdf, m.Index + m.Length, l);
            using var zl = new ZLibStream(ms, CompressionMode.Decompress);
            using var om = new MemoryStream();
            zl.CopyTo(om);
            string s = Encoding.Latin1.GetString(om.ToArray());
            if (s.Contains("BT ", StringComparison.Ordinal)) helvObliqueStream = s;
        }
        var tmMatches = Regex.Matches(helvObliqueStream, @"([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+([-\d.]+)\s+Tm");
        double secondTmX = tmMatches.Count >= 2 ? double.Parse(tmMatches[1].Groups[5].Value, CultureInfo.InvariantCulture) : -1;
        Check("Helvetica run followed by synthetic-oblique run advances cumWidthPt without overlapping (kills na19)",
              tmMatches.Count == 2 && secondTmX > 40.0 && helvObliquePx.MaxX > helvOnlyPx.MaxX + 20,
              $"tmCount={tmMatches.Count}, secondTmX={secondTmX:F2}, maxX={helvObliquePx.MaxX}/{helvOnlyPx.MaxX}");
    });

    // Real fuzz check: 2,000 random strings across mapped and unmapped fonts -> deep inspector + ToUnicode round-trip per font
    SafeStep("Fuzz check: 2,000 random strings (deep inspector + per-font ToUnicode round-trip)", () =>
    {
        const int fuzzSeed = 20261112;
        var fuzzRng = new Random(fuzzSeed);
        string[] fuzzFonts = { "Segoe UI", "Arial", "Calibri", "Cambria", "Cambria Math", "Times New Roman", "Courier New", "Consolas", "NonExistentFont", "ROGFonts-Regular" };
        char[] fuzzPool =
        {
            'A', 'z', ' ', '\t', '\0', '\x07', '\x1F', '\n', '\r', '\u00A0',
            'ğ', 'ş', 'İ', 'ı', 'è', 'à', '\u0301', '\u0308', '\u0237', '\uFFF0',
            '\u200B', '\u200C', '\u200D', '\u200E', '\u200F',
            '\u2060', '\u2062', '\u2064', '\uFEFF', '\uFE00', '\uFE0F',
            '\uD800', '\uDBFF', '\uDC00', '\uDFFF', // lone surrogates (when unpaired)
            '\uD835', '\uDC00', // math bold A surrogate pair when adjacent
            '\uD83D', '\uDE00', // emoji surrogate pair when adjacent
            '\uD801', '\uDF80', // U+10780 surrogate pair when adjacent
            '\uDB40', '\uDD00', // U+E0100 variation selector supplement when adjacent
            '(', ')', '\\', '<', '>'
        };

        var fontMapLookup = expectedFontRows
            .ToDictionary(r => (r.Family.ToUpperInvariant(), r.Bold, r.Italic), r => (FileName: r.FileName.ToLowerInvariant(), r.FaceIdx));

        string ExpectedFuzzPageText(string input, string family, bool bold, bool italic)
        {
            if (string.IsNullOrWhiteSpace(input)) return "";
            var primarySrc = default((Dictionary<string, (uint Chk, uint Off, uint Len)> Tables, ushort UnitsPerEm, ushort NumGlyphs, ushort NumHMetrics, uint[] Loca, ushort[] Advances, short[] Lsbs, Dictionary<int, ushort> Cmap, string PsName, byte[] GlyfBytes, uint GlyfOff, List<string> Issues));
            bool hasMapped = fontMapLookup.TryGetValue((family.ToUpperInvariant(), bold, italic), out var famKey) &&
                             sourceFontByFileFace.TryGetValue(famKey, out primarySrc);
            sourceFontByFileFace.TryGetValue(fontMapLookup[("SEGOE UI", bold, italic)], out var segoeFbSrc);

            var outSb = new StringBuilder();
            bool anyEmitted = false;
            for (int ci = 0; ci < input.Length; ci++)
            {
                int cp;
                bool isLone = false;
                if (char.IsHighSurrogate(input[ci]))
                {
                    if (ci + 1 < input.Length && char.IsLowSurrogate(input[ci + 1])) { cp = char.ConvertToUtf32(input, ci); ci++; }
                    else { isLone = true; cp = 0xFFFD; }
                }
                else if (char.IsLowSurrogate(input[ci])) { isLone = true; cp = 0xFFFD; }
                else cp = input[ci];

                if (cp == '\t')
                {
                    for (int s = 0; s < 4; s++)
                    {
                        anyEmitted = true;
                        if (!hasMapped || primarySrc.Cmap?.ContainsKey(0x0020) == true || segoeFbSrc.Cmap?.ContainsKey(0x0020) == true)
                            outSb.Append(' ');
                    }
                    continue;
                }
                if (cp < 0x0020) continue;

                if (!hasMapped)
                {
                    if (isLone) continue;
                    anyEmitted = true;
                    if (IsTargetInvisibleCp(cp)) outSb.Append(char.ConvertFromUtf32(cp));
                    else outSb.Append(cp > 255 ? '?' : (char)cp);
                }
                else
                {
                    anyEmitted = true;
                    if (IsTargetInvisibleCp(cp) || primarySrc.Cmap?.ContainsKey(cp) == true || segoeFbSrc.Cmap?.ContainsKey(cp) == true)
                        outSb.Append(char.ConvertFromUtf32(cp));
                }
            }
            return anyEmitted ? outSb.ToString() + "\n" : "";
        }

        static string FormatCodePoints(string s) => string.Join(" ", s.Select(c => $"U+{(int)c:X4}"));

        int fuzzBadPdfs = 0;
        int fuzzSubsetsVerified = 0;
        var fuzzFailureDetails = new List<string>();
        var sw = System.Diagnostics.Stopwatch.StartNew();

        for (int fi = 0; fi < 2000; fi++)
        {
            int len = fuzzRng.Next(0, 24);
            var sSb = new StringBuilder(len);
            for (int k = 0; k < len; k++)
            {
                if (k + 1 < len && fuzzRng.Next(8) == 0)
                {
                    sSb.Append(fuzzRng.Next(2) == 0 ? "\uD835\uDC00" : char.ConvertFromUtf32(0xE0100 + fuzzRng.Next(240)));
                    k++;
                }
                else
                {
                    sSb.Append(fuzzPool[fuzzRng.Next(fuzzPool.Length)]);
                }
            }
            string fStr = sSb.ToString();
            string fFam = fuzzFonts[fuzzRng.Next(fuzzFonts.Length)];
            bool fBold = fuzzRng.Next(2) == 0;
            bool fItal = fuzzRng.Next(2) == 0;
            var fPage = new PdfVectorPage(
                300, 120, 0, 0, "#FFFFFF",
                new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
                new List<PdfVectorText>
                {
                    new(10f, 30f, 12f, "#000000", fStr, fFam,
                        new List<PdfVectorTextRun> { new(fStr, 12f, fFam, fBold, fItal) })
                });

            try
            {
                byte[] fPdf = PdfExporter.CreateVector(new[] { fPage });
                var deep = InspectVectorPdfDeep(fPdf);
                fuzzSubsetsVerified += deep.TotalSubsetsChecked;
                string expectedPage = ExpectedFuzzPageText(fStr, fFam, fBold, fItal);
                string actualPage = deep.DecodedPages.Count == 1 ? deep.DecodedPages[0] : string.Join("\n", deep.DecodedPages);
                bool deepOk = deep.DeepIssues.Count == 0 && !deep.AnyBfcharOver100 && !deep.AnyNotdefMapped && deep.AllHaveDw1000;
                bool textOk = deep.DecodedPages.Count == 1 && actualPage == expectedPage;
                if (!deepOk || !textOk)
                {
                    fuzzBadPdfs++;
                    if (fuzzFailureDetails.Count < 5)
                    {
                        string reason = !deepOk
                            ? $"deepIssues=[{string.Join("; ", deep.DeepIssues.Take(2))}] dw1000={deep.AllHaveDw1000} bf100={deep.AnyBfcharOver100} notdef={deep.AnyNotdefMapped}"
                            : $"roundTrip exp=\"{expectedPage.Replace("\n", "\\n")}\" got=\"{actualPage.Replace("\n", "\\n")}\"";
                        fuzzFailureDetails.Add($"seed={fuzzSeed} idx={fi} font={fFam}(B={fBold},I={fItal}) cps=[{FormatCodePoints(fStr)}] -> {reason}");
                    }
                }
            }
            catch (Exception ex)
            {
                fuzzBadPdfs++;
                if (fuzzFailureDetails.Count < 5)
                    fuzzFailureDetails.Add($"seed={fuzzSeed} idx={fi} font={fFam} cps=[{FormatCodePoints(fStr)}] -> {ex.GetType().Name}: {ex.Message}");
            }
        }
        sw.Stop();
        Check($"Fuzz check (seed={fuzzSeed}): 2,000 random strings pass deep inspector + per-font ToUnicode round-trip",
              fuzzBadPdfs == 0,
              $"seed={fuzzSeed}, pdfs=2000, bad={fuzzBadPdfs}, subsetsVerified={fuzzSubsetsVerified}, elapsed={sw.Elapsed.TotalSeconds:0.00}s" +
              (fuzzFailureDetails.Count > 0 ? " | " + string.Join(" ; ", fuzzFailureDetails) : ""));
    });

    // ===========================================================================
    // 9. Windows.Data.Pdf.PdfDocument Acceptance & Rendering
    // ===========================================================================
    await SafeStepAsync("Windows.Data.Pdf.PdfDocument acceptance & rendering", async () =>
    {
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
    });

    // ===========================================================================
    // 10. Sample PDF (2 pages: Page 1 all 8 fonts, Page 2 tab / space+NBSP / bold fallback)
    //     Writes ONLY under %TEMP% unless explicit --sample <path> is given.
    // ===========================================================================
    await SafeStepAsync("Sample PDF (2 pages) passes deep TTF/ToUnicode checks and Windows.Data.Pdf rendering", async () =>
    {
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

        var samplePage1 = new PdfVectorPage(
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

        var samplePage2Lines = new List<PdfVectorText>
        {
            new(40f, 50f, 13f, "#111111", "Tab test (Segoe UI): A\tB\tC", "Segoe UI",
                new List<PdfVectorTextRun> { new("Tab test (Segoe UI): A\tB\tC", 13f, "Segoe UI", false, false) }),
            new(40f, 80f, 13f, "#111111", "Tab test (Consolas): Col1\tCol2\tEnd", "Consolas",
                new List<PdfVectorTextRun> { new("Tab test (Consolas): Col1\tCol2\tEnd", 13f, "Consolas", false, false) }),
            new(40f, 120f, 13f, "#111111", "Space + NBSP (Arial): A B\u00A0C", "Arial",
                new List<PdfVectorTextRun> { new("Space + NBSP (Arial): A B\u00A0C", 13f, "Arial", false, false) }),
            new(40f, 150f, 13f, "#111111", "Space + NBSP (Calibri): A B\u00A0C", "Calibri",
                new List<PdfVectorTextRun> { new("Space + NBSP (Calibri): A B\u00A0C", 13f, "Calibri", false, false) }),
            new(40f, 180f, 13f, "#111111", "Space + NBSP (Times New Roman): A B\u00A0C", "Times New Roman",
                new List<PdfVectorTextRun> { new("Space + NBSP (Times New Roman): A B\u00A0C", 13f, "Times New Roman", false, false) }),
            new(40f, 210f, 13f, "#111111", "Space + NBSP (Courier New): A B\u00A0C", "Courier New",
                new List<PdfVectorTextRun> { new("Space + NBSP (Courier New): A B\u00A0C", 13f, "Courier New", false, false) }),
            new(40f, 240f, 13f, "#111111", "Space + NBSP (Consolas): A B\u00A0C", "Consolas",
                new List<PdfVectorTextRun> { new("Space + NBSP (Consolas): A B\u00A0C", 13f, "Consolas", false, false) }),
            new(40f, 285f, 13f, "#991111", "Bold fallback (Courier New Bold -> SegoeUI-Bold): \u0237", "Courier New",
                new List<PdfVectorTextRun> { new("Bold fallback (Courier New Bold -> SegoeUI-Bold): \u0237", 13f, "Courier New", true, false, "#991111") }),
            new(40f, 315f, 13f, "#115599", "Italic fallback (Courier New Italic -> SegoeUI-Italic): \u0237", "Courier New",
                new List<PdfVectorTextRun> { new("Italic fallback (Courier New Italic -> SegoeUI-Italic): \u0237", 13f, "Courier New", false, true, "#115599") }),
            new(40f, 345f, 13f, "#111111", "Invisible kept-on-copy (Consolas): \uFEFFSağlık\u200Bışık \u2665\u200D\u2665 A\uFE00B \U000E0100", "Consolas",
                new List<PdfVectorTextRun> { new("Invisible kept-on-copy (Consolas): \uFEFFSağlık\u200Bışık \u2665\u200D\u2665 A\uFE00B \U000E0100", 13f, "Consolas", false, false) }),
        };

        var samplePage2 = new PdfVectorPage(
            850, 380, 0, 0, "#FAFAF8",
            new List<PdfVectorPath> { new(new List<(float, float)> { (30f, 30f), (820f, 30f) }, "#CCCCCC", 1.0f, false, 1.0f) },
            new List<PdfVectorDot>(),
            new List<PdfVectorImage>(),
            samplePage2Lines);

        byte[] samplePdfBytes = PdfExporter.CreateVector(new[] { samplePage1, samplePage2 });
        WriteTempBytes("pdf-unicode-sample.pdf", samplePdfBytes);
        string tempSamplePath = Path.Combine(scratch, "pdf-unicode-sample.pdf");
        var sampleDeep = InspectVectorPdfDeep(samplePdfBytes);
        bool sampleRenders = await VerifyPdfRendersNonBlankAsync(tempSamplePath);
        Check($"Sample PDF (2 pages, {samplePdfBytes.Length:N0} bytes) passes deep TTF/ToUnicode checks and Windows.Data.Pdf rendering",
              samplePdfBytes.Length > 0 && sampleDeep.DeepIssues.Count == 0 && sampleRenders && sampleDeep.DecodedPages.Count == 2,
              $"pages={sampleDeep.DecodedPages.Count}, issues=[{string.Join("; ", sampleDeep.DeepIssues.Take(3))}]");

        if (explicitSamplePath != null)
        {
            File.WriteAllBytes(explicitSamplePath, samplePdfBytes);
            Check($"Explicit --sample PDF written to {explicitSamplePath} ({samplePdfBytes.Length:N0} bytes)",
                  File.Exists(explicitSamplePath) && new FileInfo(explicitSamplePath).Length == samplePdfBytes.Length);
        }
    });

    // ===========================================================================
    // 11. Clickable Links in PDF, SVG, and HTML Exports
    // ===========================================================================
    await SafeStepAsync("74.6: a layer's opacity reaches the PDF and the SVG", async () =>
    {
        // two bars of ink and two lines of text; "a" is each one's opacity
        PdfVectorPage Page(float a, float hl = 0.35f) => new(240, 200, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>
            {
                new(new() { (20, 20), (200, 20) }, "#000000", 12, false, a),
                new(new() { (20, 50), (200, 50) }, "#000000", 12, false, 1f),
                new(new() { (20, 80), (200, 80) }, "#000000", 12, false, hl),
            },
            new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(20f, 130f, 30f, "#000000", "HHHH", "Segoe UI", Alpha: a),
                new(20f, 175f, 30f, "#000000", "HHHH", "Segoe UI"),
            });
        // The darkest pixel of a band of the page, 0 (black) to 255.
        static int Darkest((int Width, int Height, int MaxX, int Ink, byte[] Bgra) px, double top, double bottom)
        {
            int best = 255;
            for (int y = (int)(px.Height * top / 200); y < (int)(px.Height * bottom / 200); y++)
                for (int x = 0; x < px.Width; x++) best = Math.Min(best, px.Bgra[(y * px.Width + x) * 4 + 1]);
            return best;
        }
        byte[] full = PdfExporter.CreateVector(new[] { Page(1f) }), half = PdfExporter.CreateVector(new[] { Page(0.5f, 0.35f * 0.5f) });
        string fullText = Encoding.Latin1.GetString(full), halfText = Encoding.Latin1.GetString(half);
        Check("a page at 100% writes the resources it always wrote and no other graphics state",
              fullText.Contains("/ExtGState << /GHl 3 0 R >> /Font") && !fullText.Contains("/GA"));
        Check("a faded page declares each opacity it uses once",
              Regex.Matches(halfText, "/GA500 << /Type /ExtGState /CA 0.5 /ca 0.5 >>").Count == 1
              && Regex.Matches(halfText, "/GA175 << /Type /ExtGState /CA 0.175 /ca 0.175 >>").Count == 1);
        var f = await RenderPdfPagePixelsAsync(full, "fade-full.pdf");
        var h = await RenderPdfPagePixelsAsync(half, "fade-half.pdf");
        int[] F = { Darkest(f, 12, 28), Darkest(f, 42, 58), Darkest(f, 72, 88), Darkest(f, 100, 135), Darkest(f, 145, 180) };
        int[] H = { Darkest(h, 12, 28), Darkest(h, 42, 58), Darkest(h, 72, 88), Darkest(h, 100, 135), Darkest(h, 145, 180) };
        bool Near(int got, int want) => Math.Abs(got - want) <= 6;
        Check("rendered: the faded ink, highlighter and text are fainter, and what follows each is not",
              Near(F[0], 0) && Near(F[1], 0) && Near(F[2], 166) && F[3] < 40 && F[4] < 40
              && Near(H[0], 128) && Near(H[1], 0) && Near(H[2], 210) && H[3] is > 120 and < 150 && H[4] == F[4],
              $"full=[{string.Join(",", F)}] half=[{string.Join(",", H)}]");
        string svgFull = HtmlSvgExporter.PageToSvg(Page(1f)), svgHalf = HtmlSvgExporter.PageToSvg(Page(0.5f));
        Check("the SVG fades the one text box and the one bar, and a 100% page has no opacity on its text",
              Regex.Matches(svgHalf, "<text [^>]* opacity=\"0.5\"").Count == 1 && !Regex.IsMatch(svgFull, "<text [^>]* opacity=")
              && Regex.Matches(svgHalf, "stroke-opacity=\"0.5\"").Count == 1 && !svgFull.Contains("stroke-opacity=\"0.5\""));
    });

    await SafeStepAsync("Clickable links: PDF annotations, rotation QuadPoints, SVG/HTML anchors, and scheme safety", async () =>
    {
        static bool TryReadPdfLiteralString(string s, int openParenIndex, out string rawInside, out string unescaped, out int closeParenIndex, out bool allAscii7)
        {
            rawInside = "";
            unescaped = "";
            closeParenIndex = -1;
            allAscii7 = true;
            if (openParenIndex < 0 || openParenIndex >= s.Length || s[openParenIndex] != '(') return false;
            var rawSb = new StringBuilder();
            var valSb = new StringBuilder();
            int depth = 1;
            for (int idx = openParenIndex + 1; idx < s.Length; idx++)
            {
                char ch = s[idx];
                if (ch < 0x20 || ch > 0x7E) allAscii7 = false;
                if (ch == '\\')
                {
                    if (idx + 1 >= s.Length) return false;
                    char next = s[idx + 1];
                    if (next < 0x20 || next > 0x7E) allAscii7 = false;
                    rawSb.Append('\\').Append(next);
                    valSb.Append(next);
                    idx++;
                    continue;
                }
                if (ch == '(') { depth++; rawSb.Append(ch); valSb.Append(ch); continue; }
                if (ch == ')')
                {
                    depth--;
                    if (depth == 0)
                    {
                        rawInside = rawSb.ToString();
                        unescaped = valSb.ToString();
                        closeParenIndex = idx;
                        return true;
                    }
                    rawSb.Append(ch);
                    valSb.Append(ch);
                    continue;
                }
                rawSb.Append(ch);
                valSb.Append(ch);
            }
            return false;
        }

        static double[] ParseNumArray(string body, string key)
        {
            var m = Regex.Match(body, Regex.Escape(key) + @"\s*\[\s*([^\]]+)\]");
            if (!m.Success) return Array.Empty<double>();
            return m.Groups[1].Value
                .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(tok => double.Parse(tok, CultureInfo.InvariantCulture))
                .ToArray();
        }

        static (List<(int PageIdx, string RawUri, string Uri, bool AllAscii7, double[] Rect, double[] Quad, double[] Border, bool HasLinkSubtype, bool HasUriAction)> Annots,
                List<List<(double A, double B, double C, double D, double E, double F)>> PageTms,
                List<double[]> MediaBoxes,
                List<string> PageStreams)
            ParsePdfLinksAndText(byte[] pdf)
        {
            string latin1 = Encoding.Latin1.GetString(pdf);
            var objects = new Dictionary<int, (int Start, string Body)>();
            foreach (Match om in Regex.Matches(latin1, @"(\d+) 0 obj\n(.*?)\nendobj", RegexOptions.Singleline))
            {
                int id = int.Parse(om.Groups[1].Value, CultureInfo.InvariantCulture);
                objects[id] = (om.Index, om.Groups[2].Value);
            }

            var pageIds = new List<int>();
            if (objects.TryGetValue(2, out var pagesObj))
            {
                var km = Regex.Match(pagesObj.Body, @"/Kids\s*\[\s*([^\]]+)\]");
                if (km.Success)
                {
                    foreach (Match rm in Regex.Matches(km.Groups[1].Value, @"(\d+)\s+0\s+R"))
                        pageIds.Add(int.Parse(rm.Groups[1].Value, CultureInfo.InvariantCulture));
                }
            }

            var annots = new List<(int, string, string, bool, double[], double[], double[], bool, bool)>();
            var pageTms = new List<List<(double, double, double, double, double, double)>>();
            var mediaBoxes = new List<double[]>();
            var pageStreams = new List<string>();

            for (int pi = 0; pi < pageIds.Count; pi++)
            {
                string pBody = objects[pageIds[pi]].Body;
                mediaBoxes.Add(ParseNumArray(pBody, "/MediaBox"));

                // Decompress page content stream and collect Tm matrices
                var tms = new List<(double, double, double, double, double, double)>();
                string decStream = "";
                var cm = Regex.Match(pBody, @"/Contents\s+(\d+)\s+0\s+R");
                if (cm.Success)
                {
                    int cid = int.Parse(cm.Groups[1].Value, CultureInfo.InvariantCulture);
                    var (cStart, cBody) = objects[cid];
                    var lm = Regex.Match(cBody, @"/Length\s+(\d+)");
                    int sRel = cBody.IndexOf("stream\n", StringComparison.Ordinal);
                    if (lm.Success && sRel >= 0)
                    {
                        int slen = int.Parse(lm.Groups[1].Value, CultureInfo.InvariantCulture);
                        int absStart = cStart + $"{cid} 0 obj\n".Length + sRel + "stream\n".Length;
                        using var compMs = new MemoryStream(pdf, absStart, slen);
                        using var zl = new ZLibStream(compMs, CompressionMode.Decompress);
                        using var outMs = new MemoryStream();
                        zl.CopyTo(outMs);
                        decStream = Encoding.Latin1.GetString(outMs.ToArray());
                        foreach (Match tm in Regex.Matches(decStream,
                            @"(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+(-?\d+(?:\.\d+)?)\s+Tm"))
                        {
                            tms.Add((
                                double.Parse(tm.Groups[1].Value, CultureInfo.InvariantCulture),
                                double.Parse(tm.Groups[2].Value, CultureInfo.InvariantCulture),
                                double.Parse(tm.Groups[3].Value, CultureInfo.InvariantCulture),
                                double.Parse(tm.Groups[4].Value, CultureInfo.InvariantCulture),
                                double.Parse(tm.Groups[5].Value, CultureInfo.InvariantCulture),
                                double.Parse(tm.Groups[6].Value, CultureInfo.InvariantCulture)));
                        }
                    }
                }
                pageTms.Add(tms);
                pageStreams.Add(decStream);

                var am = Regex.Match(pBody, @"/Annots\s*\[\s*([^\]]+)\]");
                if (!am.Success) continue;
                foreach (Match refM in Regex.Matches(am.Groups[1].Value, @"(\d+)\s+0\s+R"))
                {
                    int aid = int.Parse(refM.Groups[1].Value, CultureInfo.InvariantCulture);
                    if (!objects.TryGetValue(aid, out var aObj)) continue;
                    string ab = aObj.Body;
                    bool hasLinkSubtype = ab.Contains("/Type /Annot", StringComparison.Ordinal) &&
                                          ab.Contains("/Subtype /Link", StringComparison.Ordinal);
                    bool hasUriAction = ab.Contains("/A <<", StringComparison.Ordinal) &&
                                        ab.Contains("/S /URI", StringComparison.Ordinal);
                    double[] rect = ParseNumArray(ab, "/Rect");
                    double[] quad = ParseNumArray(ab, "/QuadPoints");
                    double[] border = ParseNumArray(ab, "/Border");
                    string rawUri = "", uri = "";
                    bool ascii7 = false;
                    int uriIdx = ab.IndexOf("/URI (", StringComparison.Ordinal);
                    if (uriIdx >= 0)
                        TryReadPdfLiteralString(ab, uriIdx + 5, out rawUri, out uri, out _, out ascii7);
                    annots.Add((pi, rawUri, uri, ascii7, rect, quad, border, hasLinkSubtype, hasUriAction));
                }
            }
            return (annots, pageTms, mediaBoxes, pageStreams);
        }

        static List<(string? Href, string? XlinkHref, string Text)> ParseSvgAnchors(string svg)
        {
            XNamespace svgNs = "http://www.w3.org/2000/svg";
            XNamespace xlinkNs = "http://www.w3.org/1999/xlink";
            var doc = XDocument.Parse(svg, LoadOptions.PreserveWhitespace);
            return doc.Descendants(svgNs + "a")
                .Select(a => (a.Attribute("href")?.Value, a.Attribute(xlinkNs + "href")?.Value, a.Value))
                .ToList();
        }

        // 11a. One link (moved + scaled page with OffsetX/OffsetY) + text keeps its chosen colour
        var singleLinkPage = new PdfVectorPage(
            600, 300, 40, 25, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(120f, 100f, 20f, "#141413", "Visit Quill docs now", "Segoe UI",
                    new List<PdfVectorTextRun>
                    {
                        new("Visit ", 20f, "Segoe UI", false, false, null, null),
                        new("Quill docs", 20f, "Segoe UI", false, false, "#0B57D0", "https://example.com/quill"),
                        new(" now", 20f, "Segoe UI", false, false, null, null),
                    }),
            });
        byte[] singlePdf = PdfExporter.CreateVector(new[] { singleLinkPage });
        VerifyPdfStructure("links-single", singlePdf, expectedPageCount: 1);
        var singleParsed = ParsePdfLinksAndText(singlePdf);
        var singleDeep = InspectVectorPdfDeep(singlePdf);
        bool singleRectOverText = singleParsed.Annots.Count == 1 && singleParsed.PageTms[0].Count == 1 &&
            singleParsed.Annots[0].Rect.Length == 4 &&
            singleParsed.Annots[0].Rect[0] > singleParsed.PageTms[0][0].E && // starts after "Visit "
            singleParsed.Annots[0].Rect[2] > singleParsed.Annots[0].Rect[0] + 20.0 &&
            singleParsed.Annots[0].Rect[1] < singleParsed.PageTms[0][0].F && // below baseline
            singleParsed.Annots[0].Rect[3] > singleParsed.PageTms[0][0].F + 8.0; // above baseline
        // #0B57D0 -> 11/255=0.043137, 87/255=0.341176, 208/255=0.815686
        bool singleColourKept = singleParsed.PageStreams[0].Contains("0.043137 0.341176 0.815686 rg", StringComparison.Ordinal);
        Check("Links [11a]: single moved/scaled link creates 1 /Subtype /Link /Border [0 0 0] /S /URI annot over its exact text span and keeps run colour",
              singleDeep.DeepIssues.Count == 0 &&
              singleParsed.Annots.Count == 1 &&
              singleParsed.Annots[0].HasLinkSubtype &&
              singleParsed.Annots[0].HasUriAction &&
              singleParsed.Annots[0].Border.SequenceEqual(new[] { 0.0, 0.0, 0.0 }) &&
              singleParsed.Annots[0].Quad.Length == 0 &&
              singleParsed.Annots[0].Uri == "https://example.com/quill" &&
              singleRectOverText && singleColourKept,
              $"count={singleParsed.Annots.Count}, uri={singleParsed.Annots.FirstOrDefault().Uri}, rectOver={singleRectOverText}, colour={singleColourKept}");

        string singleSvg = HtmlSvgExporter.PageToSvg(singleLinkPage);
        string singleHtml = HtmlSvgExporter.BuildHtml("Single Link", new[] { singleLinkPage });
        var singleSvgAnchors = ParseSvgAnchors(singleSvg);
        var singleHtmlSvgMatch = Regex.Match(singleHtml, @"<svg\b.*?</svg>", RegexOptions.Singleline);
        var singleHtmlAnchors = singleHtmlSvgMatch.Success ? ParseSvgAnchors(singleHtmlSvgMatch.Value) : new();
        Check("Links [11a-svg/html]: single link emits <a href xlink:href> wrapping linked tspan and keeps fill colour",
              singleSvgAnchors.Count == 1 &&
              singleSvgAnchors[0].Href == "https://example.com/quill" &&
              singleSvgAnchors[0].XlinkHref == "https://example.com/quill" &&
              singleSvgAnchors[0].Text == "Quill docs" &&
              singleSvg.Contains("fill=\"#0B57D0\"", StringComparison.Ordinal) &&
              singleHtmlAnchors.Count == 1 &&
              singleHtmlAnchors[0].Href == "https://example.com/quill",
              $"svgAnchors={singleSvgAnchors.Count}, htmlAnchors={singleHtmlAnchors.Count}");

        // 11b. A link that wraps onto two visual lines -> 2 PDF annotations + 2 SVG/HTML anchors
        var wrappedLinkPage = new PdfVectorPage(
            400, 260, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(24f, 60f, 16f, "#141413", "Read the full", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Read the full", 16f, "Segoe UI", false, false, "#0B57D0", "https://example.com/wrapped") }),
                new(24f, 82f, 16f, "#141413", "architecture guide", "Segoe UI",
                    new List<PdfVectorTextRun> { new("architecture guide", 16f, "Segoe UI", false, false, "#0B57D0", "https://example.com/wrapped") }),
            });
        byte[] wrappedPdf = PdfExporter.CreateVector(new[] { wrappedLinkPage });
        VerifyPdfStructure("links-wrapped", wrappedPdf, expectedPageCount: 1);
        var wrappedParsed = ParsePdfLinksAndText(wrappedPdf);
        bool wrappedRectsOk = wrappedParsed.Annots.Count == 2 && wrappedParsed.PageTms[0].Count == 2 &&
            Math.Abs(wrappedParsed.Annots[0].Rect[0] - wrappedParsed.PageTms[0][0].E) < 0.05 &&
            wrappedParsed.Annots[0].Rect[1] < wrappedParsed.PageTms[0][0].F &&
            wrappedParsed.Annots[0].Rect[3] > wrappedParsed.PageTms[0][0].F &&
            Math.Abs(wrappedParsed.Annots[1].Rect[0] - wrappedParsed.PageTms[0][1].E) < 0.05 &&
            wrappedParsed.Annots[1].Rect[1] < wrappedParsed.PageTms[0][1].F &&
            wrappedParsed.Annots[1].Rect[3] > wrappedParsed.PageTms[0][1].F &&
            wrappedParsed.Annots[0].Rect[1] > wrappedParsed.Annots[1].Rect[3]; // line 0 sits strictly above line 1 in PDF y-up
        var wrappedSvgAnchors = ParseSvgAnchors(HtmlSvgExporter.PageToSvg(wrappedLinkPage));
        Check("Links [11b]: a link wrapped onto two lines emits 2 PDF annotations (each over its own line) and 2 SVG/HTML anchors",
              wrappedParsed.Annots.Count == 2 &&
              wrappedParsed.Annots.All(a => a.Uri == "https://example.com/wrapped" && a.HasLinkSubtype && a.HasUriAction) &&
              wrappedRectsOk &&
              wrappedSvgAnchors.Count == 2 &&
              wrappedSvgAnchors.All(a => a.Href == "https://example.com/wrapped" && a.XlinkHref == "https://example.com/wrapped"),
              $"pdfCount={wrappedParsed.Annots.Count}, rectsOk={wrappedRectsOk}, svgCount={wrappedSvgAnchors.Count}");

        // 11c. Rotated text box (30 deg and -45 deg, moved with OffsetX/OffsetY): /QuadPoints + bounding /Rect
        var rotatedLinkPage = new PdfVectorPage(
            640, 480, 20, 15, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(140f, 180f, 18f, "#141413", "Tilted link", "Segoe UI",
                    new List<PdfVectorTextRun>
                    {
                        new("Pre ", 18f, "Segoe UI", false, false, null, null),
                        new("Tilted link", 18f, "Segoe UI", false, false, "#0B57D0", "https://example.com/rot30"),
                    },
                    Angle: 30.0, CentreX: 220, CentreY: 185),
                new(300f, 300f, 16f, "#141413", "Counter link", "Segoe UI",
                    new List<PdfVectorTextRun>
                    {
                        new("Counter link", 16f, "Segoe UI", false, false, "#0B57D0", "https://example.com/rotm45"),
                    },
                    Angle: -45.0, CentreX: 350, CentreY: 300),
            });
        byte[] rotatedPdf = PdfExporter.CreateVector(new[] { rotatedLinkPage });
        VerifyPdfStructure("links-rotated", rotatedPdf, expectedPageCount: 1);
        var rotParsed = ParsePdfLinksAndText(rotatedPdf);
        bool rotQuadsOk = rotParsed.Annots.Count == 2 && rotParsed.PageTms[0].Count == 2;
        if (rotQuadsOk)
        {
            for (int ri = 0; ri < 2; ri++)
            {
                var a = rotParsed.Annots[ri];
                var tm = rotParsed.PageTms[0][ri];
                if (a.Quad.Length != 8 || a.Rect.Length != 4) { rotQuadsOk = false; break; }
                double[] xs = { a.Quad[0], a.Quad[2], a.Quad[4], a.Quad[6] };
                double[] ys = { a.Quad[1], a.Quad[3], a.Quad[5], a.Quad[7] };
                // /Rect must tightly bound the 4 /QuadPoints corners
                bool boundsMatch =
                    Math.Abs(a.Rect[0] - xs.Min()) < 0.03 &&
                    Math.Abs(a.Rect[1] - ys.Min()) < 0.03 &&
                    Math.Abs(a.Rect[2] - xs.Max()) < 0.03 &&
                    Math.Abs(a.Rect[3] - ys.Max()) < 0.03;
                // CCW orientation: cross(p1 - p0, p2 - p1) > 0
                double cross = (a.Quad[2] - a.Quad[0]) * (a.Quad[5] - a.Quad[3]) -
                               (a.Quad[3] - a.Quad[1]) * (a.Quad[4] - a.Quad[2]);
                double quadArea = Math.Abs(cross);
                double rectArea = (a.Rect[2] - a.Rect[0]) * (a.Rect[3] - a.Rect[1]);
                // Quad edge p0->p1 direction must match Tm baseline direction (tm.A, tm.B)
                double edgeDx = a.Quad[2] - a.Quad[0], edgeDy = a.Quad[3] - a.Quad[1];
                double edgeLen = Math.Sqrt(edgeDx * edgeDx + edgeDy * edgeDy);
                double dotDir = edgeLen > 0 ? (edgeDx * tm.A + edgeDy * tm.B) / edgeLen : 0;
                // Quad midpoint must lie on the rotated line passing through Tm origin (tm.E, tm.F)
                double midX = (xs[0] + xs[1] + xs[2] + xs[3]) / 4.0;
                double midY = (ys[0] + ys[1] + ys[2] + ys[3]) / 4.0;
                // Project (mid - tmOrigin) onto baseline (tm.A, tm.B) and ascent normal (tm.C, tm.D)
                double along = (midX - tm.E) * tm.A + (midY - tm.F) * tm.B;
                double perp = (midX - tm.E) * tm.C + (midY - tm.F) * tm.D;
                bool overText = along > 5.0 && perp > 0.0 && perp < 15.0;
                if (!(boundsMatch && cross > 10.0 && quadArea < rectArea && dotDir > 0.999 && overText))
                    rotQuadsOk = false;
            }
        }
        string rotSvg = HtmlSvgExporter.PageToSvg(rotatedLinkPage);
        var rotSvgAnchors = ParseSvgAnchors(rotSvg);
        Check("Links [11c]: rotated boxes emit CCW /QuadPoints aligned with Tm + tight bounding /Rect in PDF and rotated <a> in SVG",
              rotQuadsOk &&
              rotParsed.Annots[0].Uri == "https://example.com/rot30" &&
              rotParsed.Annots[1].Uri == "https://example.com/rotm45" &&
              rotSvgAnchors.Count == 2 &&
              rotSvg.Contains("transform=\"rotate(30 ", StringComparison.Ordinal) &&
              rotSvg.Contains("transform=\"rotate(-45 ", StringComparison.Ordinal),
              $"rotQuadsOk={rotQuadsOk}, svgAnchors={rotSvgAnchors.Count}");

        // 11d. Two links in one box (+ multi-run same link coalescing + table cell geometry)
        var multiLinkPage = new PdfVectorPage(
            700, 360, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>
            {
                // Table cell outline around (80, 140, 220, 44)
                new(new List<(float, float)> { (80f, 140f), (300f, 140f), (300f, 184f), (80f, 184f) }, "#CCCCCC", 1f, true, 1f),
            },
            new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(40f, 70f, 16f, "#141413", "See First and Second", "Segoe UI",
                    new List<PdfVectorTextRun>
                    {
                        new("See ", 16f, "Segoe UI", false, false, null, null),
                        new("First ", 16f, "Segoe UI", false, false, "#0B57D0", "https://first.example/a"),
                        new("Bold", 16f, "Segoe UI", true, false, "#0B57D0", "https://first.example/a"),
                        new(" and ", 16f, "Segoe UI", false, false, null, null),
                        new("Second", 16f, "Segoe UI", false, false, "#0B57D0", "mailto:second@example.org"),
                    }),
                // Table cell at (84, 168) inside cell rect (80..300, 140..184)
                new(84f, 168f, 14f, "#141413", "Cell ref", "Segoe UI",
                    new List<PdfVectorTextRun>
                    {
                        new("Cell ref", 14f, "Segoe UI", true, false, "#0B57D0", "http://cell.example/row1"),
                    }),
            });
        byte[] multiPdf = PdfExporter.CreateVector(new[] { multiLinkPage });
        VerifyPdfStructure("links-two-and-cell", multiPdf, expectedPageCount: 1);
        var multiParsed = ParsePdfLinksAndText(multiPdf);
        bool twoLinksDisjoint = multiParsed.Annots.Count == 3 &&
            multiParsed.Annots[0].Uri == "https://first.example/a" &&
            multiParsed.Annots[1].Uri == "mailto:second@example.org" &&
            multiParsed.Annots[2].Uri == "http://cell.example/row1" &&
            multiParsed.Annots[0].Rect[0] > multiParsed.PageTms[0][0].E + 10.0 && // after "See "
            multiParsed.Annots[1].Rect[0] > multiParsed.Annots[0].Rect[2] + 5.0;  // after " and "
        // Cell link rect must lie inside table cell (80..300, 140..184) in PDF coords (k = 0.75, hPt = 270)
        double cellPdfLeft = 80 * 0.75, cellPdfRight = 300 * 0.75;
        double cellPdfBot = 270 - 184 * 0.75, cellPdfTop = 270 - 140 * 0.75;
        bool cellRectInside = multiParsed.Annots.Count == 3 &&
            multiParsed.Annots[2].Rect[0] >= cellPdfLeft &&
            multiParsed.Annots[2].Rect[2] <= cellPdfRight &&
            multiParsed.Annots[2].Rect[1] >= cellPdfBot &&
            multiParsed.Annots[2].Rect[3] <= cellPdfTop;
        var multiSvgAnchors = ParseSvgAnchors(HtmlSvgExporter.PageToSvg(multiLinkPage));
        Check("Links [11d]: two links in one box (with coalesced bold run) + table cell link emit 3 exact annotations and 3 SVG anchors",
              twoLinksDisjoint && cellRectInside &&
              multiSvgAnchors.Count == 3 &&
              multiSvgAnchors[0].Href == "https://first.example/a" && multiSvgAnchors[0].Text == "First Bold" &&
              multiSvgAnchors[1].Href == "mailto:second@example.org" && multiSvgAnchors[1].Text == "Second" &&
              multiSvgAnchors[2].Href == "http://cell.example/row1" && multiSvgAnchors[2].Text == "Cell ref",
              $"pdfAnnots={multiParsed.Annots.Count}, disjoint={twoLinksDisjoint}, cellInside={cellRectInside}, svgAnchors={multiSvgAnchors.Count}");

        // 11e. Disallowed schemes (javascript:, file:, data:, vbscript:, mixed-case, control char) MUST NOT export as links
        var unsafePage = new PdfVectorPage(
            600, 260, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(30f, 50f, 15f, "#141413", "JS link", "Segoe UI",
                    new List<PdfVectorTextRun> { new("JS link", 15f, "Segoe UI", false, false, null, "javascript:alert(1)") }),
                new(30f, 80f, 15f, "#141413", "Mixed JS", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Mixed JS", 15f, "Segoe UI", false, false, null, "JaVaScRiPt:void(0)") }),
                new(30f, 110f, 15f, "#141413", "Tab JS", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Tab JS", 15f, "Segoe UI", false, false, null, "java\tscript:alert(1)") }),
                new(30f, 140f, 15f, "#141413", "File link", "Segoe UI",
                    new List<PdfVectorTextRun> { new("File link", 15f, "Segoe UI", false, false, null, "file:///C:/Windows/win.ini") }),
                new(30f, 170f, 15f, "#141413", "Data link", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Data link", 15f, "Segoe UI", false, false, null, "data:text/html,<script>alert(1)</script>") }),
                new(30f, 200f, 15f, "#141413", "VB link", "Segoe UI",
                    new List<PdfVectorTextRun> { new("VB link", 15f, "Segoe UI", false, false, null, "vbscript:msgbox(1)") }),
            });
        byte[] unsafePdf = PdfExporter.CreateVector(new[] { unsafePage });
        VerifyPdfStructure("links-unsafe-schemes", unsafePdf, expectedPageCount: 1);
        var unsafeParsed = ParsePdfLinksAndText(unsafePdf);
        var unsafeDeep = InspectVectorPdfDeep(unsafePdf);
        string unsafePdfLatin1 = Encoding.Latin1.GetString(unsafePdf);
        string unsafeSvg = HtmlSvgExporter.PageToSvg(unsafePage);
        string unsafeHtml = HtmlSvgExporter.BuildHtml("Unsafe Links", new[] { unsafePage });
        var unsafeSvgAnchors = ParseSvgAnchors(unsafeSvg);
        bool unsafePlainTextKept = unsafeDeep.DecodedPages.Count == 1 &&
            unsafeDeep.DecodedPages[0].Contains("JS link", StringComparison.Ordinal) &&
            unsafeDeep.DecodedPages[0].Contains("File link", StringComparison.Ordinal) &&
            unsafeDeep.DecodedPages[0].Contains("Data link", StringComparison.Ordinal);
        Check("Links [11e]: javascript:, file:, data:, vbscript:, mixed-case and control-char links are dropped in PDF/SVG/HTML while keeping plain text",
              unsafeParsed.Annots.Count == 0 &&
              !unsafePdfLatin1.Contains("/Annots", StringComparison.Ordinal) &&
              !unsafePdfLatin1.Contains("javascript:", StringComparison.OrdinalIgnoreCase) &&
              !unsafePdfLatin1.Contains("file:///", StringComparison.OrdinalIgnoreCase) &&
              !unsafePdfLatin1.Contains("data:text/html", StringComparison.OrdinalIgnoreCase) &&
              unsafeSvgAnchors.Count == 0 &&
              !unsafeSvg.Contains("javascript:", StringComparison.OrdinalIgnoreCase) &&
              !unsafeHtml.Contains("javascript:", StringComparison.OrdinalIgnoreCase) &&
              unsafePlainTextKept,
              $"pdfAnnots={unsafeParsed.Annots.Count}, svgAnchors={unsafeSvgAnchors.Count}, plainKept={unsafePlainTextKept}");

        // 11f. URL with parentheses, backslash, ampersand, quotes, and non-ASCII characters
        const string trickyUrl1 = "https://tr.wikipedia.org/wiki/İstanbul_(il)?q=a\\b&x=\"1\"";
        const string trickyUrl2 = "https://en.wikipedia.org/wiki/Café_(disambiguation)";
        var trickyPage = new PdfVectorPage(
            700, 220, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(30f, 70f, 16f, "#141413", "Istanbul wiki", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Istanbul wiki", 16f, "Segoe UI", false, false, "#0B57D0", trickyUrl1) }),
                new(30f, 120f, 16f, "#141413", "Cafe wiki", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Cafe wiki", 16f, "Segoe UI", false, false, "#0B57D0", trickyUrl2) }),
            });
        byte[] trickyPdf = PdfExporter.CreateVector(new[] { trickyPage });
        VerifyPdfStructure("links-escaping", trickyPdf, expectedPageCount: 1);
        var trickyParsed = ParsePdfLinksAndText(trickyPdf);
        string trickySvg = HtmlSvgExporter.PageToSvg(trickyPage);
        string trickyHtml = HtmlSvgExporter.BuildHtml("Escaping", new[] { trickyPage });
        var trickySvgAnchors = ParseSvgAnchors(trickySvg);
        bool trickyPdfOk = trickyParsed.Annots.Count == 2 &&
            trickyParsed.Annots[0].AllAscii7 &&
            trickyParsed.Annots[0].RawUri.Contains("%C4%B0", StringComparison.Ordinal) &&
            trickyParsed.Annots[0].RawUri.Contains(@"\(il\)", StringComparison.Ordinal) &&
            trickyParsed.Annots[0].RawUri.Contains(@"a\\b", StringComparison.Ordinal) &&
            trickyParsed.Annots[0].Uri == "https://tr.wikipedia.org/wiki/%C4%B0stanbul_(il)?q=a\\b&x=\"1\"" &&
            trickyParsed.Annots[1].AllAscii7 &&
            trickyParsed.Annots[1].RawUri.Contains("Caf%C3%A9_\\(disambiguation\\)", StringComparison.Ordinal) &&
            trickyParsed.Annots[1].Uri == "https://en.wikipedia.org/wiki/Caf%C3%A9_(disambiguation)";
        bool trickySvgHtmlOk = trickySvgAnchors.Count == 2 &&
            trickySvgAnchors[0].Href == trickyUrl1 &&
            trickySvgAnchors[0].XlinkHref == trickyUrl1 &&
            trickySvgAnchors[1].Href == trickyUrl2 &&
            trickySvgAnchors[1].XlinkHref == trickyUrl2 &&
            trickySvg.Contains("&amp;x=&quot;1&quot;", StringComparison.Ordinal) &&
            trickyHtml.Contains("&amp;x=&quot;1&quot;", StringComparison.Ordinal);
        Check("Links [11f]: URLs with parentheses, backslashes, quotes, ampersands, and non-ASCII escape cleanly in PDF, SVG, and HTML",
              trickyPdfOk && trickySvgHtmlOk,
              $"pdfOk={trickyPdfOk}, svgHtmlOk={trickySvgHtmlOk}, raw0={trickyParsed.Annots.FirstOrDefault().RawUri}");

        // 11g. Multi-page placement (Page 0 has 1 link, Page 1 has 0 links, Page 2 has 2 links) + Windows.Data.Pdf render check
        var mp0 = new PdfVectorPage(
            500, 300, 10, 20, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(60f, 80f, 16f, "#141413", "Page zero", "Segoe UI",
                    new List<PdfVectorTextRun> { new("Page zero", 16f, "Segoe UI", false, false, "#0B57D0", "https://page0.example") }),
            });
        var mp1 = new PdfVectorPage(
            500, 300, 0, 0, "#FFFFFF",
            new List<PdfVectorPath>(), new List<PdfVectorDot>(), new List<PdfVectorImage>(),
            new List<PdfVectorText>
            {
                new(60f, 80f, 16f, "#141413", "No links here", "Segoe UI",
                    new List<PdfVectorTextRun> { new("No links here", 16f, "Segoe UI", false, false) }),
            });
        var mp2 = rotatedLinkPage; // 2 rotated links on Page 2
        byte[] multiPagePdf = PdfExporter.CreateVector(new[] { mp0, mp1, mp2 });
        VerifyPdfStructure("links-multipage", multiPagePdf, expectedPageCount: 3);
        var mpParsed = ParsePdfLinksAndText(multiPagePdf);
        WriteTempBytes("links-multipage-render.pdf", multiPagePdf);
        bool mpRenders = await VerifyPdfRendersNonBlankAsync(Path.Combine(scratch, "links-multipage-render.pdf"));
        var mp0Annots = mpParsed.Annots.Where(a => a.PageIdx == 0).ToList();
        var mp1Annots = mpParsed.Annots.Where(a => a.PageIdx == 1).ToList();
        var mp2Annots = mpParsed.Annots.Where(a => a.PageIdx == 2).ToList();
        Check("Links [11g]: multi-page PDF attaches links to the right pages (1, 0, 2) and Windows.Data.Pdf renders the rotated/linked PDF cleanly",
              mp0Annots.Count == 1 && mp0Annots[0].Uri == "https://page0.example" &&
              mp1Annots.Count == 0 &&
              mp2Annots.Count == 2 && mp2Annots[0].Uri == "https://example.com/rot30" && mp2Annots[1].Uri == "https://example.com/rotm45" &&
              mpRenders,
              $"counts=({mp0Annots.Count},{mp1Annots.Count},{mp2Annots.Count}), renders={mpRenders}");
    });
}
finally
{
    StopRenderWorker();
    try { if (Directory.Exists(scratch)) Directory.Delete(scratch, recursive: true); }
    catch { }
}

Check("Scratch %TEMP% directory was cleaned up on exit", !Directory.Exists(scratch));

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
int passed = log.Count - failures - skipped;
Console.WriteLine(failures == 0
    ? $"ALL {passed} CHECKS PASSED" + (skipped > 0 ? $" ({skipped} SKIPPED)" : "")
    : $"{failures} OF {log.Count - skipped} CHECK(S) FAILED" + (skipped > 0 ? $" ({skipped} SKIPPED)" : ""));
return failures == 0 ? 0 : 1;
