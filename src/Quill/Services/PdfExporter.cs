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
                               string? Colour = null);
// One visual line. Text/Size/Font mirror the first run so older single-format
// consumers keep working; Runs carries the per-run formatting the emitters use.
//
// The centre is CARRIED, not derived, because one text box becomes SEVERAL of
// these records - one per wrapped line - and all of them turn about the box's
// one shared centre. A record that worked out a centre of its own would fan the
// lines out around their individual midpoints instead of turning the box.
public record PdfVectorText(float X, float Y, float Size, string Color, string Text, string Font,
                            List<PdfVectorTextRun>? Runs = null,
                            double Angle = 0, double CentreX = 0, double CentreY = 0);
public record PdfVectorPage(double Width, double Height, double OffsetX, double OffsetY, string Background,
                            List<PdfVectorPath> Paths, List<PdfVectorDot> Dots,
                            List<PdfVectorImage> Images, List<PdfVectorText> Texts,
                            List<PdfVectorImage>? InkImages = null);

/// <summary>
/// Minimal dependency-free PDF writer: each page is a full-bleed RGB image
/// (FlateDecode). Good enough for lecture-note export; vector PDF is a
/// roadmap item (see README).
/// </summary>
public static class PdfExporter
{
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
    /// with embedded images and text boxes as selectable Helvetica text.</summary>
    private class PdfFontResource
    {
        public string Name { get; set; } = "";
        public string ResName { get; set; } = "";
        public int FontId { get; set; }
        public int DescriptorId { get; set; }
        public int WidthsId { get; set; }
        public int TtfId { get; set; }
        public byte[] TtfBytes { get; set; } = Array.Empty<byte>();
        public Dictionary<char, int> Widths { get; set; } = new();
    }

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

        // 1. Find all unique fonts used across all pages
        var fontFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pg in pages)
            foreach (var t in pg.Texts)
                foreach (var r in RunsOf(t))
                    if (!string.IsNullOrEmpty(r.Font))
                        fontFamilies.Add(r.Font);

        var fontMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var fontObjectsList = new List<PdfFontResource>();

        // We will assign object IDs sequentially:
        // Catalog: 1
        // Pages: 2
        // ExtGState: 3
        // Helvetica fallback: 4
        int nextObjId = 5;

        foreach (var fontName in fontFamilies)
        {
            var chars = new HashSet<char>();
            foreach (var pg in pages)
                foreach (var t in pg.Texts)
                    foreach (var r in RunsOf(t))
                        if (string.Equals(r.Font, fontName, StringComparison.OrdinalIgnoreCase))
                            foreach (var c in r.Text)
                                chars.Add(c);

            var ttfBytes = FontSubsetter.SubsetFont(fontName, chars);
            if (ttfBytes != null)
            {
                var widths = FontSubsetter.GetGlyphWidths(fontName, chars);
                var res = new PdfFontResource
                {
                    Name = fontName,
                    ResName = $"F{fontObjectsList.Count + 1}",
                    TtfId = nextObjId++,
                    DescriptorId = nextObjId++,
                    WidthsId = nextObjId++,
                    FontId = nextObjId++,
                    TtfBytes = ttfBytes,
                    Widths = widths
                };
                fontObjectsList.Add(res);
                fontMap[fontName] = res.FontId;
            }
            else
            {
                // Fallback to Helvetica
                fontMap[fontName] = 4;
            }
        }

        // ---- object numbering: Catalog 1, Pages 2, ExtGState 3, Helvetica 4,
        //      then font objects, then per page: page, content, one object per image ----
        var pageIds = new int[pages.Count];
        var contentIds = new int[pages.Count];
        var imageIds = new int[pages.Count][];
        var inkImageIds = new int[pages.Count][];
        var inkMaskIds = new int[pages.Count][];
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

        // Helvetica fallback
        BeginObj();
        WriteAscii("4 0 obj\n<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica /Encoding /WinAnsiEncoding >>\nendobj\n");

        // Write custom TTF font objects
        foreach (var f in fontObjectsList)
        {
            byte[] compTtf = Deflate(f.TtfBytes);
            BeginObj();
            WriteAscii($"{f.TtfId} 0 obj\n<< /Length {compTtf.Length} /Length1 {f.TtfBytes.Length} /Filter /FlateDecode >>\nstream\n");
            ms.Write(compTtf, 0, compTtf.Length);
            WriteAscii("\nendstream\nendobj\n");

            BeginObj();
            WriteAscii($"{f.DescriptorId} 0 obj\n<< /Type /FontDescriptor /FontName /{f.Name.Replace(" ", "")} /Flags 32 /FontBBox [-1000 -1000 2000 2000] /ItalicAngle 0 /Ascent 800 /Descent -200 /CapHeight 800 /StemV 80 /FontFile2 {f.TtfId} 0 R >>\nendobj\n");

            var wsb = new StringBuilder();
            wsb.Append("[ ");
            for (int charCode = 32; charCode <= 255; charCode++)
            {
                char c = (char)charCode;
                int wVal = f.Widths.TryGetValue(c, out int width) ? width : 600;
                wsb.Append(wVal).Append(' ');
            }
            wsb.Append("]");
            BeginObj();
            WriteAscii($"{f.WidthsId} 0 obj\n{wsb}\nendobj\n");

            BeginObj();
            WriteAscii($"{f.FontId} 0 obj\n<< /Type /Font /Subtype /TrueType /BaseFont /{f.Name.Replace(" ", "")} /FirstChar 32 /LastChar 255 /Widths {f.WidthsId} 0 R /FontDescriptor {f.DescriptorId} 0 R /Encoding /WinAnsiEncoding >>\nendobj\n");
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
                fontResList.Append($"/{f.ResName} {f.FontId} 0 R ");
            }

            BeginObj();
            WriteAscii(
                $"{pageIds[i]} 0 obj\n<< /Type /Page /Parent 2 0 R " +
                $"/MediaBox [0 0 {Num(wPt)} {Num(hPt)}] " +
                $"/Resources << /ExtGState << /GHl 3 0 R >> /Font << {fontResList}>> " +
                $"/XObject << {xobjects}>> >> " +
                $"/Contents {contentIds[i]} 0 R >>\nendobj\n");

            string X(double wx) => Num((wx - pg.OffsetX) * k);
            string Y(double wy) => Num(hPt - (wy - pg.OffsetY) * k);

            var sb = new StringBuilder();
            sb.Append(Rgb(pg.Background, "rg")).Append('\n');
            sb.Append($"0 0 {Num(wPt)} {Num(hPt)} re f\n");
            sb.Append("1 J 1 j\n");

            foreach (var d in pg.Dots)
            {
                sb.Append(Rgb(d.Color, "rg")).Append('\n');
                double r = d.R * k;
                sb.Append($"{Num((d.X - pg.OffsetX) * k - r)} {Num(hPt - (d.Y - pg.OffsetY) * k - r)} {Num(r * 2)} {Num(r * 2)} re f\n");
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
                if (translucent) sb.Append("q /GHl gs\n");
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

                // One BT block per line with Tm set once: each Tj advances the text
                // matrix by its own string's width, so runs of differing size follow
                // one another correctly without us measuring anything.
                //
                // Tm's first column is the direction the line RUNS in, so putting
                // the angle here turns the baseline itself - every Tj after it
                // advances along the tilted line, and the run flow above is
                // untouched. The anchor is this line's own baseline start, turned
                // about the box's shared centre; the direction is the same for
                // every line of the box, which is what makes the box turn rigidly
                // rather than each line pivoting where it happens to sit.
                var anchor = TurnWorld(t.X, t.Y, t.CentreX, t.CentreY, t.Angle);
                sb.Append("BT ").Append(Rgb(t.Color, "rg")).Append(' ')
                  .Append(Rgb(t.Color, "RG")).Append(' ');
                if (Math.Abs(t.Angle) < 0.01)
                {
                    sb.Append($"1 0 0 1 {X(anchor.X)} {Y(anchor.Y)} Tm\n");
                }
                else
                {
                    // Negated for the y-flip, exactly as the image matrix above.
                    double r = t.Angle * Math.PI / 180.0;
                    sb.Append($"{NumM(Math.Cos(r))} {NumM(-Math.Sin(r))} " +
                              $"{NumM(Math.Sin(r))} {NumM(Math.Cos(r))} " +
                              $"{X(anchor.X)} {Y(anchor.Y)} Tm\n");
                }

                // 43.3: the line's colour opens the block and every run that names
                // one of its own switches it. A run that names none never emits an
                // operator at all, so a page of uncoloured boxes produces the same
                // content stream it did before per-run colour existed - byte for
                // byte, which is what the round-trip's default-path check measures.
                bool boldOn = false;
                string curColour = t.Color;
                foreach (var r in runs)
                {
                    if (r.Text.Length == 0) continue;
                    string fRes = "F0";
                    if (!string.IsNullOrEmpty(r.Font) && fontMap.TryGetValue(r.Font, out int fId))
                    {
                        var matching = fontObjectsList.FirstOrDefault(x => x.FontId == fId);
                        if (matching != null) fRes = matching.ResName;
                    }

                    // FontSubsetter maps a family to a single file, so there is no bold
                    // face to switch to; stroke the fill instead. Glyph advances come
                    // from /Widths either way, so the run flow is unchanged.
                    if (r.Bold != boldOn)
                    {
                        sb.Append(r.Bold ? $"{Num(r.Size * k * 0.03)} w 2 Tr\n" : "0 Tr\n");
                        boldOn = r.Bold;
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
                    sb.Append($"/{fRes} ").Append(Num(r.Size * k)).Append(" Tf (")
                      .Append(EscapePdfText(r.Text)).Append(") Tj\n");
                }
                if (boldOn) sb.Append("0 Tr\n");
                sb.Append("ET\n");
            }

            byte[] raw = Encoding.ASCII.GetBytes(sb.ToString());
            byte[] compressed = Deflate(raw);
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
        }

        long xrefPos = ms.Position;
        WriteAscii($"xref\n0 {total + 1}\n0000000000 65535 f \n");
        foreach (var off in offsets)
            WriteAscii($"{off:0000000000} 00000 n \n");
        WriteAscii($"trailer\n<< /Size {total + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }

    private static string EscapePdfText(string s)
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
