using System.IO.Compression;
using System.Text;

namespace Quill.Services;

public record PdfPageImage(int PixelWidth, int PixelHeight, byte[] Bgra8Pixels);

// ---- vector export primitives (phase 2/3) ----
public record PdfVectorPath(List<(float X, float Y)> Points, string Color, float Width, bool Closed, float Alpha);
public record PdfVectorDot(float X, float Y, float R, string Color);
// ---- the rotation a record has to carry (CONCEPTS-REF 17.11a.1) ----
//
// Angle is degrees clockwise, CentreX/CentreY the WORLD point the subject turns
// about - the same pair the canvas draws with.
//
// A PATH needs neither, and that is not an oversight: InkSurface.FlattenShape
// turns its points about ShapeCenter before they ever reach a record, so a
// rotated rectangle arrives here as four already-turned corners. Text and
// images cannot be flattened that way - glyphs and pixels are placed by a
// matrix, not by their corners - so for those two the angle has to survive all
// the way to the emitter.
public record PdfVectorImage(double X, double Y, double W, double H, int PixW, int PixH, byte[] Bgra8,
                             double Angle = 0, double CentreX = 0, double CentreY = 0,
                             int InsertBeforePath = -1);
// 43: Colour is the run's own ink, "#RRGGBB", or null for "take the box's"
// answer". Optional and last, so every 5-argument construction site is unchanged
// and a run that names no colour comes out exactly as it did before per-run
// colour existed.
//
// 43.2: null here means BOTH of RTF's "auto" (\cf0, or no \cf at all) AND a
// colour the machinery wrote rather than a person - ResolveChosenColours has
// already folded the second into the first, so an emitter never has to know the
// difference and four of them cannot come to four different views of it.
public record PdfVectorTextRun(string Text, float Size, string Font, bool Bold, bool Italic,
                               string? Colour = null, string? Link = null);
// One visual line. Text/Size/Font mirror the first run so older single-format
// consumers keep working; Runs carries the per-run formatting the emitters use.
//
// The centre is CARRIED, not derived, because one text box becomes SEVERAL of
// these records - one per wrapped line - and all of them turn about the box's
// one shared centre. A record that worked out a centre of its own would fan the
// lines out around their individual midpoints instead of turning the box.
public record PdfVectorText(float X, float Y, float Size, string Color, string Text, string Font,
                            List<PdfVectorTextRun>? Runs = null,
                            double Angle = 0, double CentreX = 0, double CentreY = 0,
                            float Alpha = 1f);   // 74.6: the opacity of the box's layer
public record PdfVectorPage(double Width, double Height, double OffsetX, double OffsetY, string Background,
                            List<PdfVectorPath> Paths, List<PdfVectorDot> Dots,
                            List<PdfVectorImage> Images, List<PdfVectorText> Texts,
                            List<PdfVectorImage>? InkImages = null);

/// <summary>
/// URL safety and escaping shared by RTF link parsing and every exporter
/// (PDF, SVG, HTML, Markdown). Allows only http, https and mailto links;
/// every other scheme (javascript:, file:, data:, ...) returns null so callers
/// emit plain text.
/// </summary>
public static class ExportLinks
{
    public static string? SanitizeUrl(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        string s = raw.Trim();
        if (s.Length == 0) return null;
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (c < 0x20 || c == 0x7F) return null;
        }
        if (s.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            s.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            int hostStart = s.IndexOf("://", StringComparison.Ordinal) + 3;
            if (hostStart >= s.Length) return null;
            int hostEnd = s.IndexOfAny(new[] { '/', '?', '#' }, hostStart);
            string authority = hostEnd < 0 ? s[hostStart..] : s[hostStart..hostEnd];
            if (authority.Length == 0) return null;
            for (int i = 0; i < authority.Length; i++)
                if (char.IsWhiteSpace(authority[i])) return null;
            return s;
        }
        if (s.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
        {
            if (s.Length <= 7) return null;
            for (int i = 7; i < s.Length; i++)
                if (!char.IsWhiteSpace(s[i])) return s;
            return null;
        }
        return null;
    }

    /// <summary>Encodes a URI for a PDF literal string <c>/URI (...)</c>:
    /// non-ASCII UTF-8 bytes and spaces are percent-encoded, and PDF string
    /// delimiters (<c>(</c>, <c>)</c>, <c>\</c>) are backslash-escaped.</summary>
    public static string EscapePdfUri(string url)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(url);
        var sb = new StringBuilder(utf8.Length + 16);
        foreach (byte b in utf8)
        {
            if (b < 0x20 || b == 0x7F || b == 0x20 || b >= 0x80)
                sb.Append('%').Append(b.ToString("X2", System.Globalization.CultureInfo.InvariantCulture));
            else if (b is (byte)'(' or (byte)')' or (byte)'\\')
                sb.Append('\\').Append((char)b);
            else
                sb.Append((char)b);
        }
        return sb.ToString();
    }

    /// <summary>Escapes a string for a double-quoted HTML or SVG attribute value.</summary>
    public static string EscapeHtmlAttr(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (char c in s)
        {
            if (c < 0x20 && c != '\t' && c != '\n' && c != '\r') continue;
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\'': sb.Append("&#39;"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Escapes characters that terminate or break a Markdown <c>(url)</c> destination.</summary>
    public static string EscapeMarkdownUrl(string url)
    {
        var sb = new StringBuilder(url.Length + 8);
        foreach (char c in url)
        {
            switch (c)
            {
                case ' ': sb.Append("%20"); break;
                case '(': sb.Append("%28"); break;
                case ')': sb.Append("%29"); break;
                case '<': sb.Append("%3C"); break;
                case '>': sb.Append("%3E"); break;
                case '\\': sb.Append("%5C"); break;
                case '"': sb.Append("%22"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    /// <summary>Escapes brackets and backslashes inside a Markdown <c>[text]</c> label.</summary>
    public static string EscapeMarkdownText(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (char c in text)
        {
            if (c is '\\' or '[' or ']') sb.Append('\\');
            sb.Append(c);
        }
        return sb.ToString();
    }
}

/// <summary>
/// Minimal dependency-free PDF writer: each page is a full-bleed RGB image
/// (FlateDecode). Good enough for lecture-note export; vector PDF is a
/// roadmap item (see README).
/// </summary>
public static class PdfExporter
{
    public static int LastExportFallbackCount { get; private set; }
    internal static int LastExportFontLoadCount { get; private set; }

    public static byte[] Create(IReadOnlyList<PdfPageImage> pages)
    {
        var ms = new MemoryStream();
        var offsets = new List<long>();
        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }
        void BeginObj(int _)
        {
            offsets.Add(ms.Position);
        }

        WriteAscii("%PDF-1.4\n");
        ms.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

        int total = 2 + pages.Count * 3;

        // 1: catalog
        BeginObj(1);
        WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // 2: pages tree
        BeginObj(2);
        var kids = new StringBuilder();
        for (int i = 0; i < pages.Count; i++) kids.Append($"{3 + i * 3} 0 R ");
        WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [ {kids}] /Count {pages.Count} >>\nendobj\n");

        for (int i = 0; i < pages.Count; i++)
        {
            var pg = pages[i];
            double wPt = pg.PixelWidth * 72.0 / 96.0;
            double hPt = pg.PixelHeight * 72.0 / 96.0;
            int pageObj = 3 + i * 3, contentObj = pageObj + 1, imgObj = pageObj + 2;

            BeginObj(pageObj);
            WriteAscii(
                $"{pageObj} 0 obj\n<< /Type /Page /Parent 2 0 R " +
                $"/MediaBox [0 0 {Num(wPt)} {Num(hPt)}] " +
                $"/Resources << /XObject << /Im{i} {imgObj} 0 R >> >> " +
                $"/Contents {contentObj} 0 R >>\nendobj\n");

            string content = $"q {Num(wPt)} 0 0 {Num(hPt)} 0 0 cm /Im{i} Do Q";
            var contentBytes = Encoding.ASCII.GetBytes(content);
            BeginObj(contentObj);
            WriteAscii($"{contentObj} 0 obj\n<< /Length {contentBytes.Length} >>\nstream\n");
            ms.Write(contentBytes, 0, contentBytes.Length);
            WriteAscii("\nendstream\nendobj\n");

            byte[] rgb = BgraToRgb(pg.Bgra8Pixels);
            byte[] compressed = Deflate(rgb);
            BeginObj(imgObj);
            WriteAscii(
                $"{imgObj} 0 obj\n<< /Type /XObject /Subtype /Image " +
                $"/Width {pg.PixelWidth} /Height {pg.PixelHeight} " +
                "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode " +
                $"/Length {compressed.Length} >>\nstream\n");
            ms.Write(compressed, 0, compressed.Length);
            WriteAscii("\nendstream\nendobj\n");
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {total + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
            WriteAscii($"{off:0000000000} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {total + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");

        return ms.ToArray();
    }

    /// <summary>True vector PDF: strokes, shapes and grid as scalable paths,
    /// with embedded images and text boxes with full Unicode Type0/CIDFontType2 fonts.</summary>
    private class PdfFontResource
    {
        public string ResName { get; set; } = "";
        public string FontKey { get; set; } = "";
        public int Type0FontId { get; set; }
        public int CidFontId { get; set; }
        public int DescriptorId { get; set; }
        public int ToUnicodeId { get; set; }
        public int TtfId { get; set; }
        public FontSubsetInfo Subset { get; set; } = new();
    }

    private readonly record struct PdfLinkAnnot(
        string Uri,
        double XMin, double YMin, double XMax, double YMax,
        bool HasQuad,
        double Qx0, double Qy0, double Qx1, double Qy1,
        double Qx2, double Qy2, double Qx3, double Qy3);

    public static byte[] CreateVector(IReadOnlyList<PdfVectorPage> pages)
    {
        const double k = 72.0 / 96.0;   // world px -> PDF points
        var ms = new MemoryStream();
        var offsets = new List<long>();
        void WriteAscii(string s)
        {
            var b = Encoding.ASCII.GetBytes(s);
            ms.Write(b, 0, b.Length);
        }
        void BeginObj() => offsets.Add(ms.Position);

        // A line's runs may each name a different family, so walk runs not lines.
        static IEnumerable<PdfVectorTextRun> RunsOf(PdfVectorText t) =>
            t.Runs is { Count: > 0 } r ? r : new List<PdfVectorTextRun> { new(t.Text, t.Size, t.Font, false, false) };

        int fallbackCount = 0;
        int fontLoadCount = 0;

        // Per-export caches (never static) so each font file/face is resolved, read and parsed at most once per export.
        var resolvedCache = new Dictionary<(string FamilyKey, bool Bold, bool Italic), ResolvedFont?>();
        var ttfCache = new Dictionary<(string PathKey, int FaceIndex), TrueTypeFont?>();

        ResolvedFont? GetResolved(string family, bool bold, bool italic)
        {
            string fam = string.IsNullOrEmpty(family) ? "Segoe UI" : family;
            var key = (fam.ToUpperInvariant(), bold, italic);
            if (resolvedCache.TryGetValue(key, out var cached)) return cached;
            var res = FontSubsetter.ResolveFont(fam, bold, italic);
            resolvedCache[key] = res;
            return res;
        }

        TrueTypeFont? GetTtf(ResolvedFont? rf)
        {
            if (rf == null) return null;
            var key = (rf.FilePath.ToUpperInvariant(), rf.FaceIndex);
            if (ttfCache.TryGetValue(key, out var cached)) return cached;
            TrueTypeFont? loaded = null;
            try
            {
                loaded = TrueTypeFont.Load(rf.FilePath, rf.FaceIndex);
                fontLoadCount++;
            }
            catch { }
            ttfCache[key] = loaded;
            return loaded;
        }

        static string FontResKey(ResolvedFont rf) =>
            $"{rf.FilePath}#{rf.FaceIndex}#B{rf.IsSyntheticBold}#I{rf.IsSyntheticItalic}";

        // Resolves each character in a run to (target font or null for Helvetica, emitted code point),
        // handling UTF-16 pairs, lone surrogates (-> U+FFFD if available else skipped), tabs (-> 4 spaces),
        // control chars < U+0020 (skipped), and style-matched Segoe UI fallback.
        void ResolveRunChars(PdfVectorTextRun r, bool countFallbacks, Action<ResolvedFont?, int> onGlyph)
        {
            var resolved = GetResolved(r.Font, r.Bold, r.Italic);
            var ttf = GetTtf(resolved);
            if (ttf == null || !ttf.HasTrueTypeOutlines)
            {
                resolved = null;
                ttf = null;
            }

            ResolvedFont? fbResolved = null;
            TrueTypeFont? fbTtf = null;
            bool fbLoaded = false;
            void EnsureFallback()
            {
                if (fbLoaded) return;
                fbLoaded = true;
                fbResolved = GetResolved("Segoe UI", r.Bold, r.Italic);
                fbTtf = GetTtf(fbResolved);
                if (fbTtf == null || !fbTtf.HasTrueTypeOutlines)
                {
                    fbResolved = null;
                    fbTtf = null;
                }
            }

            void EmitScalar(int scalar)
            {
                if (resolved == null || ttf == null)
                {
                    onGlyph(null, scalar);
                    return;
                }
                // Invisible-kept-on-copy characters stay in the active primary font (no Segoe UI fallback subset)
                // and receive a synthetic empty zero-advance glyph in BuildSubset.
                if (FontSubsetter.IsInvisibleKeepOnCopy(scalar))
                {
                    onGlyph(resolved, scalar);
                    return;
                }
                if (ttf.GetGlyphId(scalar) != 0)
                {
                    onGlyph(resolved, scalar);
                    return;
                }
                EnsureFallback();
                if (fbResolved != null && fbTtf != null && fbTtf.GetGlyphId(scalar) != 0)
                {
                    if (countFallbacks) fallbackCount++;
                    onGlyph(fbResolved, scalar);
                    return;
                }
                onGlyph(resolved, scalar);
            }

            for (int ci = 0; ci < r.Text.Length; ci++)
            {
                int cp;
                bool isLoneSurrogate = false;
                if (char.IsHighSurrogate(r.Text[ci]))
                {
                    if (ci + 1 < r.Text.Length && char.IsLowSurrogate(r.Text[ci + 1]))
                    {
                        cp = char.ConvertToUtf32(r.Text, ci);
                        ci++;
                    }
                    else
                    {
                        isLoneSurrogate = true;
                        cp = 0xFFFD;
                    }
                }
                else if (char.IsLowSurrogate(r.Text[ci]))
                {
                    isLoneSurrogate = true;
                    cp = 0xFFFD;
                }
                else
                {
                    cp = r.Text[ci];
                }

                if (cp == '\t')
                {
                    for (int s = 0; s < 4; s++) EmitScalar(0x0020);
                    continue;
                }
                if (cp < 0x0020) continue;

                if (isLoneSurrogate)
                {
                    if (resolved == null || ttf == null) continue; // Helvetica lacks U+FFFD
                    if (ttf.GetGlyphId(0xFFFD) != 0)
                    {
                        onGlyph(resolved, 0xFFFD);
                        continue;
                    }
                    EnsureFallback();
                    if (fbResolved != null && fbTtf != null && fbTtf.GetGlyphId(0xFFFD) != 0)
                    {
                        if (countFallbacks) fallbackCount++;
                        onGlyph(fbResolved, 0xFFFD);
                    }
                    continue;
                }

                EmitScalar(cp);
            }
        }

        // Group runs across pages and collect code points per resolved font
        var fontAssignments = new Dictionary<string, (ResolvedFont Resolved, HashSet<int> CodePoints)>(StringComparer.OrdinalIgnoreCase);

        // Pass 1: analyze runs and assign each character/code point to its font (or fallback).
        // Uses the exact same whitespace-line skip as Pass 2 so skipped lines never embed unused fonts.
        foreach (var pg in pages)
        {
            foreach (var t in pg.Texts)
            {
                var runs = RunsOf(t).ToList();
                if (runs.All(r => string.IsNullOrWhiteSpace(r.Text))) continue;

                foreach (var r in runs)
                {
                    if (string.IsNullOrEmpty(r.Text)) continue;
                    ResolveRunChars(r, countFallbacks: true, (target, cp) =>
                    {
                        if (target == null) return; // Helvetica fallback
                        string key = FontResKey(target);
                        if (!fontAssignments.TryGetValue(key, out var entry))
                        {
                            entry = (target, new HashSet<int>());
                            fontAssignments[key] = entry;
                        }
                        entry.CodePoints.Add(cp);
                    });
                }
            }
        }

        LastExportFallbackCount = fallbackCount;
        LastExportFontLoadCount = fontLoadCount;

        // We will assign object IDs sequentially:
        // Catalog: 1
        // Pages: 2
        // ExtGState: 3
        // Helvetica fallback: 4
        int nextObjId = 5;

        // SubsetFont and create PDF font resources (reusing cached TrueTypeFont)
        var fontObjectsList = new List<PdfFontResource>();
        var fontKeyToResource = new Dictionary<string, PdfFontResource>(StringComparer.OrdinalIgnoreCase);

        foreach (var kv in fontAssignments)
        {
            var resFont = kv.Value.Resolved;
            var subsetInfo = FontSubsetter.CreateSubset(resFont, kv.Value.CodePoints, GetTtf(resFont));
            if (subsetInfo != null)
            {
                var res = new PdfFontResource
                {
                    ResName = $"F{fontObjectsList.Count + 1}",
                    FontKey = kv.Key,
                    TtfId = nextObjId++,
                    DescriptorId = nextObjId++,
                    CidFontId = nextObjId++,
                    ToUnicodeId = nextObjId++,
                    Type0FontId = nextObjId++,
                    Subset = subsetInfo
                };
                fontObjectsList.Add(res);
                fontKeyToResource[kv.Key] = res;
            }
        }

        // Build each page's compressed content stream and link annotations first so
        // every page knows its exact /Annots count before object IDs are assigned.
        var pageContents = new byte[pages.Count][];
        var pageAnnots = new List<PdfLinkAnnot>[pages.Count];
        var pageFades = new SortedSet<int>[pages.Count];
        for (int i = 0; i < pages.Count; i++)
        {
            var pg = pages[i];
            double wPt = pg.Width * k, hPt = pg.Height * k;
            var annots = new List<PdfLinkAnnot>();
            pageAnnots[i] = annots;
            var fades = new SortedSet<int>();
            pageFades[i] = fades;

            // 74.6: one graphics state per opacity the page uses. 0.35 is the
            // highlighter's, which every file already carries as GHl.
            string Fade(float alpha)
            {
                int thousandths = Math.Clamp((int)Math.Round(alpha * 1000), 0, 1000);
                if (thousandths == 350) return "GHl";
                fades.Add(thousandths);
                return "GA" + thousandths;
            }

            string X(double wx) => Num((wx - pg.OffsetX) * k);
            string Y(double wy) => Num(hPt - (wy - pg.OffsetY) * k);

            var sb = new StringBuilder();
            sb.Append(Rgb(pg.Background, "rg")).Append('\n');
            sb.Append($"0 0 {Num(wPt)} {Num(hPt)} re f\n");
            sb.Append("1 J 1 j\n");

            // Dots: smooth round dots using 4 cubic Béziers
            foreach (var d in pg.Dots)
            {
                sb.Append(Rgb(d.Color, "rg")).Append('\n');
                double cx = (d.X - pg.OffsetX) * k;
                double cy = hPt - (d.Y - pg.OffsetY) * k;
                double r = d.R * k;
                double c = r * 0.5522847498;
                sb.Append($"{Num(cx + r)} {Num(cy)} m ")
                  .Append($"{Num(cx + r)} {Num(cy + c)} {Num(cx + c)} {Num(cy + r)} {Num(cx)} {Num(cy + r)} c ")
                  .Append($"{Num(cx - c)} {Num(cy + r)} {Num(cx - r)} {Num(cy + c)} {Num(cx - r)} {Num(cy)} c ")
                  .Append($"{Num(cx - r)} {Num(cy - c)} {Num(cx - c)} {Num(cy - r)} {Num(cx)} {Num(cy - r)} c ")
                  .Append($"{Num(cx + c)} {Num(cy - r)} {Num(cx + r)} {Num(cy - c)} {Num(cx + r)} {Num(cy)} c ")
                  .Append("f\n");
            }

            for (int j = 0; j < pg.Images.Count; j++)
            {
                var im = pg.Images[j];
                // The image XObject fills the unit square, so the cm matrix IS the
                // placement: its first column is where (1,0) lands, its second
                // where (0,1) does. Unturned that is [W 0 0 H]; turned, each column
                // is that edge rotated, and the translation is the bottom-left
                // corner turned about the shape's centre.
                var a0 = TurnWorld(im.X, im.Y + im.H, im.CentreX, im.CentreY, im.Angle);
                if (Math.Abs(im.Angle) < 0.01)
                {
                    sb.Append($"q {Num(im.W * k)} 0 0 {Num(im.H * k)} {X(a0.X)} {Y(a0.Y)} cm /Im{j} Do Q\n");
                }
                else
                {
                    // World y runs down and PDF y runs up, so the flip that maps one
                    // to the other negates the angle: a clockwise turn on the canvas
                    // is [cos sin; -sin cos] here. Same negation as the text matrix.
                    double r = im.Angle * Math.PI / 180.0;
                    double cos = Math.Cos(r), sin = Math.Sin(r);
                    sb.Append($"q {Num(im.W * k * cos)} {Num(im.W * k * -sin)} " +
                              $"{Num(im.H * k * sin)} {Num(im.H * k * cos)} " +
                              $"{X(a0.X)} {Y(a0.Y)} cm /Im{j} Do Q\n");
                }
            }

            var inkImgs = pg.InkImages;
            int inkCount = inkImgs?.Count ?? 0;
            int nextInk = 0;

            void EmitInkImage(int idx)
            {
                var im = inkImgs![idx];
                var a0 = TurnWorld(im.X, im.Y + im.H, im.CentreX, im.CentreY, im.Angle);
                if (Math.Abs(im.Angle) < 0.01)
                {
                    sb.Append($"q {Num(im.W * k)} 0 0 {Num(im.H * k)} {X(a0.X)} {Y(a0.Y)} cm /InkIm{idx} Do Q\n");
                }
                else
                {
                    double r = im.Angle * Math.PI / 180.0;
                    double cos = Math.Cos(r), sin = Math.Sin(r);
                    sb.Append($"q {Num(im.W * k * cos)} {Num(im.W * k * -sin)} " +
                              $"{Num(im.H * k * sin)} {Num(im.H * k * cos)} " +
                              $"{X(a0.X)} {Y(a0.Y)} cm /InkIm{idx} Do Q\n");
                }
            }

            for (int pi = 0; pi < pg.Paths.Count; pi++)
            {
                while (nextInk < inkCount)
                {
                    int pos = inkImgs![nextInk].InsertBeforePath;
                    if (pos < 0 || pos > pi) break;
                    EmitInkImage(nextInk++);
                }

                var p = pg.Paths[pi];
                if (p.Points.Count < 2) continue;
                bool translucent = p.Alpha < 0.99f;
                if (translucent) sb.Append($"q /{Fade(p.Alpha)} gs\n");
                sb.Append(Rgb(p.Color, "RG")).Append('\n');
                sb.Append(Num(Math.Max(0.35, p.Width * k))).Append(" w\n");
                sb.Append($"{X(p.Points[0].X)} {Y(p.Points[0].Y)} m\n");
                for (int j = 1; j < p.Points.Count; j++)
                    sb.Append($"{X(p.Points[j].X)} {Y(p.Points[j].Y)} l\n");
                if (p.Closed) sb.Append("h\n");
                sb.Append("S\n");
                if (translucent) sb.Append("Q\n");
            }

            while (nextInk < inkCount)
                EmitInkImage(nextInk++);

            foreach (var t in pg.Texts)
            {
                var runs = RunsOf(t).ToList();
                if (runs.All(r => string.IsNullOrWhiteSpace(r.Text))) continue;

                // Gather sub-chunks for all runs first so a line with only skipped control chars emits no empty BT..ET
                var runChunks = new List<(PdfVectorTextRun Run, ResolvedFont? Resolved, List<(PdfFontResource? FontRes, List<int> CodePoints)> Chunks)>();
                foreach (var r in runs)
                {
                    if (string.IsNullOrEmpty(r.Text)) continue;
                    var resolved = GetResolved(r.Font, r.Bold, r.Italic);
                    var subChunks = new List<(PdfFontResource? FontRes, List<int> CodePoints)>();
                    PdfFontResource? curRes = null;
                    List<int>? curCps = null;

                    ResolveRunChars(r, countFallbacks: false, (target, cp) =>
                    {
                        PdfFontResource? fRes = null;
                        if (target != null) fontKeyToResource.TryGetValue(FontResKey(target), out fRes);

                        if (fRes != curRes || curCps == null)
                        {
                            curCps = new List<int>();
                            curRes = fRes;
                            subChunks.Add((curRes, curCps));
                        }
                        curCps.Add(cp);
                    });

                    if (subChunks.Count > 0) runChunks.Add((r, resolved, subChunks));
                }
                if (runChunks.Count == 0) continue;

                // One BT block per line: each Tj advances the text matrix by its own
                // string's width, so runs of differing size follow one another along
                // the baseline without us measuring anything (mid-line Tm switches only
                // when synthetic oblique turns on or off).
                //
                // Tm's first column is the direction the line RUNS in, so putting
                // the angle here turns the baseline itself - every Tj after it
                // advances along the tilted line, and the run flow above is
                // untouched. The anchor is this line's own baseline start, turned
                // about the box's shared centre; the direction is the same for
                // every line of the box, which is what makes the box turn rigidly
                // rather than each line pivoting where it happens to sit.
                var anchor = TurnWorld(t.X, t.Y, t.CentreX, t.CentreY, t.Angle);
                bool faded = t.Alpha < 0.99f;
                if (faded) sb.Append($"q /{Fade(t.Alpha)} gs\n");
                sb.Append("BT ").Append(Rgb(t.Color, "rg")).Append(' ')
                  .Append(Rgb(t.Color, "RG")).Append(' ');

                double angRad = t.Angle * Math.PI / 180.0;
                double cosR = Math.Cos(angRad), sinR = Math.Sin(angRad);
                bool rotated = Math.Abs(t.Angle) >= 0.01;

                void SetTm(double xPt, double yPt, bool oblique)
                {
                    if (!oblique)
                    {
                        if (!rotated)
                            sb.Append($"1 0 0 1 {Num(xPt)} {Num(yPt)} Tm\n");
                        else
                            // Negated for the y-flip, exactly as the image matrix above.
                            sb.Append($"{NumM(cosR)} {NumM(-sinR)} {NumM(sinR)} {NumM(cosR)} {Num(xPt)} {Num(yPt)} Tm\n");
                    }
                    else
                    {
                        // 12 degree synthetic oblique skew: tan(12 deg) ~ 0.212557
                        const double slant = 0.212557;
                        if (!rotated)
                        {
                            sb.Append($"1 0 {NumM(slant)} 1 {Num(xPt)} {Num(yPt)} Tm\n");
                        }
                        else
                        {
                            // Slant combined with rotation: S * R
                            double a = cosR;
                            double b = -sinR;
                            double c = sinR + slant * cosR;
                            double d = cosR - slant * sinR;
                            sb.Append($"{NumM(a)} {NumM(b)} {NumM(c)} {NumM(d)} {Num(xPt)} {Num(yPt)} Tm\n");
                        }
                    }
                }

                // 43.3: the line's colour opens the block and every run that names
                // one of its own switches it. A run that names none never emits an
                // operator at all, so a page of uncoloured boxes produces the same
                // content stream it did before per-run colour existed.
                double startXPt = (anchor.X - pg.OffsetX) * k;
                double startYPt = hPt - (anchor.Y - pg.OffsetY) * k;
                bool tmSet = false;
                bool boldOn = false;
                double curBoldStrokeW = -1;
                bool curOblique = false;
                string curColour = t.Color;
                double cumWidthPt = 0;

                string? openLink = null;
                double linkStartU = 0, linkEndU = 0;
                double linkMaxAsc = 0, linkMinDesc = 0;
                bool linkHasVisible = false;

                void FlushLinkSpan()
                {
                    if (openLink != null && linkHasVisible && linkEndU > linkStartU)
                    {
                        (double X, double Y) Pt(double u, double v) =>
                            rotated
                                ? (startXPt + u * cosR + v * sinR, startYPt - u * sinR + v * cosR)
                                : (startXPt + u, startYPt + v);

                        // Counterclockwise quad in PDF user space (BL, BR, TR, TL)
                        var bl = Pt(linkStartU, linkMinDesc);
                        var br = Pt(linkEndU, linkMinDesc);
                        var tr = Pt(linkEndU, linkMaxAsc);
                        var tl = Pt(linkStartU, linkMaxAsc);

                        double xMin = Math.Min(Math.Min(bl.X, br.X), Math.Min(tr.X, tl.X));
                        double yMin = Math.Min(Math.Min(bl.Y, br.Y), Math.Min(tr.Y, tl.Y));
                        double xMax = Math.Max(Math.Max(bl.X, br.X), Math.Max(tr.X, tl.X));
                        double yMax = Math.Max(Math.Max(bl.Y, br.Y), Math.Max(tr.Y, tl.Y));

                        annots.Add(new PdfLinkAnnot(
                            openLink, xMin, yMin, xMax, yMax,
                            rotated, bl.X, bl.Y, br.X, br.Y, tr.X, tr.Y, tl.X, tl.Y));
                    }
                    openLink = null;
                    linkStartU = 0;
                    linkEndU = 0;
                    linkMaxAsc = 0;
                    linkMinDesc = 0;
                    linkHasVisible = false;
                }

                foreach (var (r, resolved, subChunks) in runChunks)
                {
                    string? safeLink = ExportLinks.SanitizeUrl(r.Link);
                    if (!string.Equals(safeLink, openLink, StringComparison.Ordinal))
                    {
                        FlushLinkSpan();
                        if (safeLink != null)
                        {
                            openLink = safeLink;
                            linkStartU = cumWidthPt;
                            linkEndU = cumWidthPt;
                        }
                    }

                    foreach (var (fRes, cps) in subChunks)
                    {
                        bool needSynthBold = fRes?.Subset.IsSyntheticBold ?? (resolved?.IsSyntheticBold ?? r.Bold);
                        bool needSynthItalic = fRes?.Subset.IsSyntheticItalic ?? (resolved?.IsSyntheticItalic ?? r.Italic);

                        if (!tmSet || needSynthItalic != curOblique)
                        {
                            // Initial Tm at line start, or matrix switch mid-line
                            double curXPt = startXPt + cumWidthPt * cosR;
                            double curYPt = startYPt - cumWidthPt * sinR;
                            SetTm(curXPt, curYPt, needSynthItalic);
                            curOblique = needSynthItalic;
                            tmSet = true;
                        }

                        // Only fonts without a dedicated bold file (e.g. Cambria Math) use synthetic stroke bold.
                        if (needSynthBold)
                        {
                            double wantW = r.Size * k * 0.03;
                            if (!boldOn || Math.Abs(wantW - curBoldStrokeW) > 1e-4)
                            {
                                sb.Append(Num(wantW)).Append(" w");
                                if (!boldOn) sb.Append(" 2 Tr");
                                sb.Append('\n');
                                boldOn = true;
                                curBoldStrokeW = wantW;
                            }
                        }
                        else if (boldOn)
                        {
                            sb.Append("0 Tr\n");
                            boldOn = false;
                            curBoldStrokeW = -1;
                        }

                        string wantColour = r.Colour ?? t.Color;
                        if (!string.Equals(wantColour, curColour, StringComparison.OrdinalIgnoreCase))
                        {
                            // RG as well as rg: a bold run is drawn 2 Tr, fill AND stroke,
                            // so a run that set only the fill would come out outlined in
                            // the previous run's colour.
                            sb.Append(Rgb(wantColour, "rg")).Append(' ')
                              .Append(Rgb(wantColour, "RG")).Append('\n');
                            curColour = wantColour;
                        }

                        double fontSizePt = r.Size * k;
                        string fontTag = fRes != null ? fRes.ResName : "F0";
                        sb.Append($"/{fontTag} ").Append(Num(fontSizePt)).Append(" Tf ");

                        if (fRes != null)
                        {
                            // Type0 font: emit glyph IDs as hex string <GID1GID2...>
                            var hexSb = new StringBuilder();
                            hexSb.Append('<');
                            foreach (var cp in cps)
                            {
                                ushort gid = fRes.Subset.CodePointToGid.TryGetValue(cp, out var g) ? g : (ushort)0;
                                hexSb.Append($"{gid:X4}");
                                int w = fRes.Subset.GidToWidth.TryGetValue(gid, out var width) ? width : 600;
                                cumWidthPt += (w / 1000.0) * fontSizePt;
                            }
                            hexSb.Append("> Tj\n");
                            sb.Append(hexSb);
                        }
                        else
                        {
                            // Helvetica fallback: emit invisible-kept-on-copy code points as zero-advance ActualText spans
                            var textSb = new StringBuilder();
                            var actualHexSb = new StringBuilder();
                            void FlushHelveticaText()
                            {
                                if (textSb.Length == 0) return;
                                sb.Append('(').Append(EscapePdfText(textSb.ToString())).Append(") Tj\n");
                                textSb.Clear();
                            }
                            void FlushHelveticaActualText()
                            {
                                if (actualHexSb.Length == 0) return;
                                sb.Append("/Span << /ActualText <FEFF").Append(actualHexSb).Append("> >> BDC () Tj EMC\n");
                                actualHexSb.Clear();
                            }
                            foreach (var cp in cps)
                            {
                                if (FontSubsetter.IsInvisibleKeepOnCopy(cp))
                                {
                                    FlushHelveticaText();
                                    actualHexSb.Append(FontSubsetter.ToUtf16Hex(cp));
                                    continue;
                                }
                                FlushHelveticaActualText();
                                textSb.Append(cp > 255 ? '?' : (char)cp);
                                cumWidthPt += 0.6 * fontSizePt;
                            }
                            FlushHelveticaText();
                            FlushHelveticaActualText();
                        }

                        if (openLink != null)
                        {
                            double asc = fRes != null && fRes.Subset.Ascent > 0
                                ? (fRes.Subset.Ascent / 1000.0) * fontSizePt
                                : 0.85 * fontSizePt;
                            double desc = fRes != null && fRes.Subset.Descent < 0
                                ? (fRes.Subset.Descent / 1000.0) * fontSizePt
                                : -0.22 * fontSizePt;
                            if (asc > linkMaxAsc) linkMaxAsc = asc;
                            if (desc < linkMinDesc) linkMinDesc = desc;
                            linkEndU = cumWidthPt;
                            if (!linkHasVisible && !string.IsNullOrWhiteSpace(r.Text))
                                linkHasVisible = true;
                        }
                    }
                }

                FlushLinkSpan();
                if (boldOn) sb.Append("0 Tr\n");
                sb.Append("ET\n");
                if (faded) sb.Append("Q\n");
            }

            byte[] raw = Encoding.Latin1.GetBytes(sb.ToString());
            pageContents[i] = Deflate(raw);
        }

        // ---- object numbering: Catalog 1, Pages 2, ExtGState 3, Helvetica 4,
        //      then font objects, then per page: page, content, images, link annots ----
        var pageIds = new int[pages.Count];
        var contentIds = new int[pages.Count];
        var imageIds = new int[pages.Count][];
        var inkImageIds = new int[pages.Count][];
        var inkMaskIds = new int[pages.Count][];
        var annotIds = new int[pages.Count][];
        for (int i = 0; i < pages.Count; i++)
        {
            pageIds[i] = nextObjId++;
            contentIds[i] = nextObjId++;
            imageIds[i] = new int[pages[i].Images.Count];
            for (int j = 0; j < imageIds[i].Length; j++) imageIds[i][j] = nextObjId++;
            int inkCount = pages[i].InkImages?.Count ?? 0;
            inkImageIds[i] = inkCount > 0 ? new int[inkCount] : Array.Empty<int>();
            inkMaskIds[i] = inkCount > 0 ? new int[inkCount] : Array.Empty<int>();
            for (int j = 0; j < inkCount; j++)
            {
                inkImageIds[i][j] = nextObjId++;
                inkMaskIds[i][j] = nextObjId++;
            }
            int annotCount = pageAnnots[i].Count;
            annotIds[i] = annotCount > 0 ? new int[annotCount] : Array.Empty<int>();
            for (int j = 0; j < annotCount; j++) annotIds[i][j] = nextObjId++;
        }
        int total = nextObjId - 1;

        WriteAscii("%PDF-1.4\n");
        ms.Write(new byte[] { 0x25, 0xE2, 0xE3, 0xCF, 0xD3, 0x0A }, 0, 6);

        // Catalog
        BeginObj();
        WriteAscii("1 0 obj\n<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");

        // Pages
        BeginObj();
        var kids = new StringBuilder();
        foreach (var id in pageIds) kids.Append($"{id} 0 R ");
        WriteAscii($"2 0 obj\n<< /Type /Pages /Kids [ {kids}] /Count {pages.Count} >>\nendobj\n");

        // ExtGState
        BeginObj();
        WriteAscii("3 0 obj\n<< /Type /ExtGState /CA 0.35 /ca 0.35 >>\nendobj\n");

        // Helvetica fallback (Font 4)
        BeginObj();
        WriteAscii("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        static string MakeSubsetTag(int index)
        {
            uint v = (uint)(((long)index * 19937L + 17576321L) % 308915776L);
            char[] chars = new char[6];
            for (int c = 5; c >= 0; c--)
            {
                chars[c] = (char)('A' + (v % 26));
                v /= 26;
            }
            return new string(chars);
        }

        static string SanitizePdfName(string s)
        {
            if (string.IsNullOrEmpty(s)) return "CustomFont";
            var sbName = new StringBuilder(s.Length);
            foreach (char c in s)
            {
                if (c > 32 && c < 127 && c is not ('(' or ')' or '<' or '>' or '[' or ']' or '{' or '}' or '/' or '%' or '#'))
                    sbName.Append(c);
            }
            return sbName.Length > 0 ? sbName.ToString() : "CustomFont";
        }

        // Write custom Type0 font objects
        for (int fontIdx = 0; fontIdx < fontObjectsList.Count; fontIdx++)
        {
            var f = fontObjectsList[fontIdx];
            byte[] compTtf = Deflate(f.Subset.FontBytes);
            // 1. TTF Stream
            BeginObj();
            WriteAscii($"{f.TtfId} 0 obj\n<< /Length {compTtf.Length} /Length1 {f.Subset.FontBytes.Length} /Filter /FlateDecode >>\nstream\n");
            ms.Write(compTtf, 0, compTtf.Length);
            WriteAscii("\nendstream\nendobj\n");

            // 2. FontDescriptor
            string psName = $"{MakeSubsetTag(fontIdx)}+{SanitizePdfName(f.Subset.PostScriptName)}";
            int flags = f.Subset.IsSymbolic ? 4 : 32;
            if (f.Subset.IsFixedPitch) flags |= 1;
            if (f.Subset.IsItalic) flags |= 64;
            BeginObj();
            WriteAscii(
                $"{f.DescriptorId} 0 obj\n<< /Type /FontDescriptor /FontName /{psName} /Flags {flags} " +
                $"/FontBBox [{f.Subset.FontBBox[0]} {f.Subset.FontBBox[1]} {f.Subset.FontBBox[2]} {f.Subset.FontBBox[3]}] " +
                $"/ItalicAngle {f.Subset.ItalicAngle} /Ascent {f.Subset.Ascent} /Descent {f.Subset.Descent} " +
                $"/CapHeight {f.Subset.CapHeight} /StemV 80 /FontFile2 {f.TtfId} 0 R >>\nendobj\n");

            // 3. CIDFontType2 with /DW and /W array
            var wsb = new StringBuilder();
            wsb.Append("[ 0 [ ");
            for (ushort gid = 0; gid < f.Subset.GidToWidth.Count; gid++)
            {
                int w = f.Subset.GidToWidth.TryGetValue(gid, out var width) ? width : 600;
                wsb.Append(w).Append(' ');
            }
            wsb.Append("] ]");

            BeginObj();
            WriteAscii(
                $"{f.CidFontId} 0 obj\n<< /Type /Font /Subtype /CIDFontType2 /BaseFont /{psName} " +
                "/CIDSystemInfo << /Registry (Adobe) /Ordering (Identity) /Supplement 0 >> " +
                $"/FontDescriptor {f.DescriptorId} 0 R /CIDToGIDMap /Identity /DW 1000 /W {wsb} >>\nendobj\n");

            // 4. ToUnicode CMap
            var cmapSb = new StringBuilder();
            cmapSb.Append("/CIDInit /ProcSet findresource begin\n")
                  .Append("12 dict begin\n")
                  .Append("begincmap\n")
                  .Append("/CIDSystemInfo << /Registry (Adobe) /Ordering (UCS) /Supplement 0 >> def\n")
                  .Append("/CMapName /Custom-ToUnicode def\n")
                  .Append("/CMapType 2 def\n")
                  .Append("1 begincodespacerange\n")
                  .Append("<0000> <FFFF>\n")
                  .Append("endcodespacerange\n");

            var mappings = f.Subset.GidToUnicodeHex.OrderBy(m => m.Key).ToList();
            for (int chunk = 0; chunk < mappings.Count; chunk += 100)
            {
                int count = Math.Min(100, mappings.Count - chunk);
                cmapSb.Append($"{count} beginbfchar\n");
                for (int m = 0; m < count; m++)
                {
                    var item = mappings[chunk + m];
                    cmapSb.Append($"<{item.Key:X4}> <{item.Value}>\n");
                }
                cmapSb.Append("endbfchar\n");
            }
            cmapSb.Append("endcmap\n")
                  .Append("CMapName currentdict /CMap defineresource pop\n")
                  .Append("end\nend\n");

            byte[] cmapBytes = Encoding.ASCII.GetBytes(cmapSb.ToString());
            byte[] compCmap = Deflate(cmapBytes);
            BeginObj();
            WriteAscii($"{f.ToUnicodeId} 0 obj\n<< /Length {compCmap.Length} /Filter /FlateDecode >>\nstream\n");
            ms.Write(compCmap, 0, compCmap.Length);
            WriteAscii("\nendstream\nendobj\n");

            // 5. Type0 Font Dictionary
            BeginObj();
            WriteAscii(
                $"{f.Type0FontId} 0 obj\n<< /Type /Font /Subtype /Type0 /BaseFont /{psName} " +
                $"/Encoding /Identity-H /DescendantFonts [{f.CidFontId} 0 R] /ToUnicode {f.ToUnicodeId} 0 R >>\nendobj\n");
        }

        // Write pages
        for (int i = 0; i < pages.Count; i++)
        {
            var pg = pages[i];
            double wPt = pg.Width * k, hPt = pg.Height * k;

            var xobjects = new StringBuilder();
            for (int j = 0; j < pg.Images.Count; j++)
                xobjects.Append($"/Im{j} {imageIds[i][j]} 0 R ");
            for (int j = 0; j < inkImageIds[i].Length; j++)
                xobjects.Append($"/InkIm{j} {inkImageIds[i][j]} 0 R ");

            var fontResList = new StringBuilder();
            fontResList.Append("/F0 4 0 R ");
            foreach (var f in fontObjectsList)
            {
                fontResList.Append($"/{f.ResName} {f.Type0FontId} 0 R ");
            }

            var annotsEntry = "";
            if (annotIds[i].Length > 0)
            {
                var asb = new StringBuilder();
                asb.Append(" /Annots [ ");
                for (int j = 0; j < annotIds[i].Length; j++)
                    asb.Append($"{annotIds[i][j]} 0 R ");
                asb.Append(']');
                annotsEntry = asb.ToString();
            }

            var fadeStates = string.Concat(pageFades[i].Select(a =>
                $"/GA{a} << /Type /ExtGState /CA {NumM(a / 1000.0)} /ca {NumM(a / 1000.0)} >> "));

            BeginObj();
            WriteAscii(
                $"{pageIds[i]} 0 obj\n<< /Type /Page /Parent 2 0 R " +
                $"/MediaBox [0 0 {Num(wPt)} {Num(hPt)}] " +
                $"/Resources << /ExtGState << /GHl 3 0 R {fadeStates}>> /Font << {fontResList}>> " +
                $"/XObject << {xobjects}>> >> " +
                $"/Contents {contentIds[i]} 0 R{annotsEntry} >>\nendobj\n");

            byte[] compressed = pageContents[i];
            BeginObj();
            WriteAscii($"{contentIds[i]} 0 obj\n<< /Length {compressed.Length} /Filter /FlateDecode >>\nstream\n");
            ms.Write(compressed, 0, compressed.Length);
            WriteAscii("\nendstream\nendobj\n");

            for (int j = 0; j < pg.Images.Count; j++)
            {
                var im = pg.Images[j];
                byte[] rgb = BgraToRgb(im.Bgra8);
                byte[] comp = Deflate(rgb);
                BeginObj();
                WriteAscii(
                    $"{imageIds[i][j]} 0 obj\n<< /Type /XObject /Subtype /Image " +
                    $"/Width {im.PixW} /Height {im.PixH} " +
                    "/ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /FlateDecode " +
                    $"/Length {comp.Length} >>\nstream\n");
                ms.Write(comp, 0, comp.Length);
                WriteAscii("\nendstream\nendobj\n");
            }

            if (pg.InkImages is { Count: > 0 } pageInkImgs)
            {
                for (int j = 0; j < pageInkImgs.Count; j++)
                {
                    var im = pageInkImgs[j];
                    byte[] rgb = BgraToRgb(im.Bgra8);
                    byte[] compRgb = Deflate(rgb);
                    BeginObj();
                    WriteAscii(
                        $"{inkImageIds[i][j]} 0 obj\n<< /Type /XObject /Subtype /Image " +
                        $"/Width {im.PixW} /Height {im.PixH} " +
                        $"/ColorSpace /DeviceRGB /BitsPerComponent 8 /SMask {inkMaskIds[i][j]} 0 R " +
                        $"/Filter /FlateDecode /Length {compRgb.Length} >>\nstream\n");
                    ms.Write(compRgb, 0, compRgb.Length);
                    WriteAscii("\nendstream\nendobj\n");

                    byte[] alpha = BgraToAlpha(im.Bgra8);
                    byte[] compAlpha = Deflate(alpha);
                    BeginObj();
                    WriteAscii(
                        $"{inkMaskIds[i][j]} 0 obj\n<< /Type /XObject /Subtype /Image " +
                        $"/Width {im.PixW} /Height {im.PixH} " +
                        "/ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode " +
                        $"/Length {compAlpha.Length} >>\nstream\n");
                    ms.Write(compAlpha, 0, compAlpha.Length);
                    WriteAscii("\nendstream\nendobj\n");
                }
            }

            for (int j = 0; j < pageAnnots[i].Count; j++)
            {
                var a = pageAnnots[i][j];
                BeginObj();
                string quad = a.HasQuad
                    ? $"/QuadPoints [{Num(a.Qx0)} {Num(a.Qy0)} {Num(a.Qx1)} {Num(a.Qy1)} {Num(a.Qx2)} {Num(a.Qy2)} {Num(a.Qx3)} {Num(a.Qy3)}] "
                    : "";
                WriteAscii(
                    $"{annotIds[i][j]} 0 obj\n<< /Type /Annot /Subtype /Link " +
                    $"/Rect [{Num(a.XMin)} {Num(a.YMin)} {Num(a.XMax)} {Num(a.YMax)}] " +
                    quad +
                    $"/Border [0 0 0] /A << /Type /Action /S /URI /URI ({ExportLinks.EscapePdfUri(a.Uri)}) >> >>\nendobj\n");
            }
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {total + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
            WriteAscii($"{off:0000000000} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {total + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }

    public static string EscapePdfText(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '(' or ')' or '\\') sb.Append('\\').Append(c);
            else if (c is '\r' or '\n') sb.Append(' ');
            else if (c < 32) { }
            else if (c > 255) sb.Append('?');   // Helvetica/WinAnsi can't encode it
            else sb.Append(c);
        }
        return sb.ToString();
    }

    // "#RRGGBB" -> "r g b rg" / "r g b RG" PDF colour operator
    private static string Rgb(string hex, string op)
    {
        byte r = 0, g = 0, b = 0;
        try
        {
            var h = hex.TrimStart('#');
            if (h.Length == 8) h = h[2..];   // drop alpha
            r = Convert.ToByte(h[..2], 16);
            g = Convert.ToByte(h.Substring(2, 2), 16);
            b = Convert.ToByte(h.Substring(4, 2), 16);
        }
        catch { }
        // CONCEPTS-REF 25.7: NumM, not Num. Num is "0.##" - two decimals - which
        // quantises a channel to about 2.55 of the 255 levels it came from, so a
        // chosen colour arrived in the PDF up to one level off on every channel.
        // That was invisible while every text box on a page exported the same
        // hardcoded black; it is not acceptable once the colour is the user's
        // own choice. Coordinates keep Num: this is the colour operand only.
        return $"{NumM(r / 255.0)} {NumM(g / 255.0)} {NumM(b / 255.0)} {op}";
    }

    private static string Num(double d) => d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    // Num's two decimals are plenty for a coordinate in points; they are NOT
    // enough for a matrix entry of unit magnitude, where a rounded sine is a
    // visibly wrong angle rather than a sub-pixel shift.
    private static string NumM(double d) => d.ToString("0.######", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>Turns a world point about a world centre, clockwise, in degrees -
    /// the same arithmetic as <c>InkSurface.RotatePoint</c>. The anchor is turned
    /// in WORLD space and only then mapped to PDF, so the export lands where the
    /// canvas drew it instead of deriving a second answer in another space.</summary>
    private static (double X, double Y) TurnWorld(double px, double py, double cx, double cy, double deg)
    {
        if (Math.Abs(deg) < 0.01) return (px, py);
        double r = deg * Math.PI / 180.0;
        double cos = Math.Cos(r), sin = Math.Sin(r);
        double dx = px - cx, dy = py - cy;
        return (cx + dx * cos - dy * sin, cy + dx * sin + dy * cos);
    }

    private static byte[] BgraToRgb(byte[] bgra)
    {
        int n = bgra.Length / 4;
        var rgb = new byte[n * 3];
        for (int i = 0; i < n; i++)
        {
            rgb[i * 3] = bgra[i * 4 + 2];
            rgb[i * 3 + 1] = bgra[i * 4 + 1];
            rgb[i * 3 + 2] = bgra[i * 4];
        }
        return rgb;
    }

    private static byte[] BgraToAlpha(byte[] bgra)
    {
        int n = bgra.Length / 4;
        var a = new byte[n];
        for (int i = 0; i < n; i++) a[i] = bgra[i * 4 + 3];
        return a;
    }

    private static byte[] Deflate(byte[] data)
    {
        using var outMs = new MemoryStream();
        using (var z = new ZLibStream(outMs, CompressionLevel.Fastest, leaveOpen: true))
            z.Write(data, 0, data.Length);
        return outMs.ToArray();
    }
}
