using Windows.Data.Pdf;
using Windows.Graphics.Imaging;

namespace Quill.Services;

/// <summary>CONCEPTS-REF 78.9: the picture a PDF import makes of one page, and whether it
/// came out empty. Windows' renderer can finish without an error and leave a page all one
/// colour, seen when its document was let go of while a page was still being drawn, after
/// hundreds of imports in one session. A PDF may also hold a page that really is empty, so
/// a blank picture is drawn once more from a freshly opened document and then believed.</summary>
public static class PdfPageRender
{
    public static async Task RenderAsync(PdfPage page, string path, uint width)
    {
        using var fs = new FileStream(path, FileMode.Create, FileAccess.ReadWrite);
        await page.RenderToStreamAsync(fs.AsRandomAccessStream(), new PdfPageRenderOptions { DestinationWidth = width });
    }

    public static async Task RenderAgainAsync(Windows.Storage.StorageFile file, uint index, string path, uint width)
    {
        var doc = await PdfDocument.LoadFromFileAsync(file);
        using (var page = doc.GetPage(index)) await RenderAsync(page, path, width);
        GC.KeepAlive(doc);
    }

    /// <summary>True when the picture is empty or every pixel is the same colour. A page
    /// with anything on it does not pack this small, so nearly every page is answered from
    /// the size of its file.</summary>
    public static async Task<bool> IsBlankAsync(string path)
    {
        long bytes = new FileInfo(path).Length;
        if (bytes == 0) return true;
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read);
        var decoder = await BitmapDecoder.CreateAsync(fs.AsRandomAccessStream());
        if (bytes > (long)decoder.PixelWidth * decoder.PixelHeight / 50) return false;
        var px = (await decoder.GetPixelDataAsync()).DetachPixelData();
        for (int i = 4; i < px.Length; i++)
            if (px[i] != px[i - 4]) return false;
        return true;
    }
}
