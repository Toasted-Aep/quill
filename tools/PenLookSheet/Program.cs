using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Graphics.Canvas;
using Microsoft.UI;
using Quill.Controls;
using Quill.Models;
using Quill.Tools.PenLookSheet;
using Windows.UI;

string mode = args.Length > 0 ? args[0] : "";
static string ProjectDir()
{
    var d = new DirectoryInfo(AppContext.BaseDirectory);
    while (d != null && !File.Exists(Path.Combine(d.FullName, "PenLookSheet.csproj"))) d = d.Parent;
    return d?.FullName ?? AppContext.BaseDirectory;
}
using var device = new CanvasDevice();

if (mode == "--golden-write" || mode == "--golden-check")
{
    string golden = Golden.Compute(device);
    string path = Path.Combine(ProjectDir(), "golden-870fd20.txt");
    path = Path.GetFullPath(path);
    if (mode == "--golden-write")
    {
        File.WriteAllText(path, golden, new UTF8Encoding(false));
        Console.WriteLine("golden written: " + path);
        Console.Write(golden);
        return 0;
    }
    string expect = File.ReadAllText(path).Replace("\r\n", "\n");
    bool ok = expect == golden.Replace("\r\n", "\n");
    Console.WriteLine(ok ? "GOLDEN OK (identical to 870fd20)" : "GOLDEN MISMATCH");
    if (!ok) Console.Write(golden);
    return ok ? 0 : 1;
}

if (mode == "--tint-test")
{
    // Which blend does the sprite batch apply to a premultiplied tint? One soft dab, white ink, alpha 0.5.
    foreach (var page in new[] { Colors.Black, Colors.White })
    {
        using var rt = new CanvasRenderTarget(device, 64, 64, 96f);
        using (var ds = rt.CreateDrawingSession())
        {
            ds.Clear(page);
            using var sb = ds.CreateSpriteBatch();
            var atlas = StampAtlas.GetBitmap(device);
            sb.DrawFromSpriteSheet(atlas, new Vector2(32, 32), StampAtlas.SourceRect(StampAtlas.DotStart),
                new System.Numerics.Vector4(0.5f, 0.5f, 0.5f, 0.5f), StampAtlas.CenterOrigin, 0f, new Vector2(1f, 1f),
                Microsoft.Graphics.Canvas.CanvasSpriteFlip.None);
        }
        var px = rt.GetPixelBytes();
        int i = (32 * 64 + 32) * 4;
        Console.WriteLine($"page {page.R}: centre B={px[i]} G={px[i + 1]} R={px[i + 2]} A={px[i + 3]}");
    }
    return 0;
}

return SheetBuilder.Run(device, args, ProjectDir());

static class Golden
{
    public static string Compute(CanvasDevice device)
    {
        var sb = new StringBuilder();
        (PenType pen, float size, string hex, float? op)[] sets =
        {
            (PenType.Pencil, 3.5f, "#184768", null),
            (PenType.Charcoal, 8f, "#2B2A29", null),
            (PenType.Airbrush, 24f, "#3B6EA5", 0.41f),
        };
        foreach (var (pen, size, hex, op) in sets)
        {
            var strokes = Scenes.StandardSet(pen, size, op);
            // a fragment that carries ArcStart, a tap and a two-point micro stroke
            var frag = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 4242, ArcStart = 37.5f, Opacity = op,
                Points = { new StrokePoint(20, 20, 0.4f), new StrokePoint(60, 40, 0.9f), new StrokePoint(110, 35, 0.2f) } };
            var tap = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 99, Opacity = op,
                Points = { new StrokePoint(30, 30, 0.7f) } };
            var micro = new PenStroke { Pen = pen, Color = hex, Size = size, Rv = 1, Seed = 77, Opacity = op,
                Points = { new StrokePoint(30, 30, 0.7f), new StrokePoint(30.2f, 30.1f, 0.7f) } };
            strokes.Add(frag); strokes.Add(tap); strokes.Add(micro);
            foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
            {
                using var h = SHA256.Create();
                int total = 0;
                foreach (var s in strokes)
                {
                    var list = new List<StampRenderer.SpriteCmd>();
                    var col = Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
                    StampRenderer.CollectSprites(s, new Vector2(1.5f, -2.25f), 0, s.Points.Count, s.ArcStart, col, 0.85f, q, list);
                    total += list.Count;
                    foreach (var c in list)
                    {
                        float[] f =
                        {
                            c.Position.X, c.Position.Y, (float)c.SourceRect.X, (float)c.SourceRect.Y,
                            c.PremulTint.X, c.PremulTint.Y, c.PremulTint.Z, c.PremulTint.W,
                            c.Rotation, c.Scale.X, c.Scale.Y, c.WorldRadius, 0f
                        };
                        h.TransformBlock(System.Runtime.InteropServices.MemoryMarshal.AsBytes<float>(f).ToArray(), 0, 52, null, 0);
                    }
                }
                h.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                sb.AppendLine($"{pen} {q} sprites={total} sha={Convert.ToHexString(h.Hash!)[..24]}");
            }
            foreach (var q in new[] { PenQualityLevel.Fast, PenQualityLevel.Normal, PenQualityLevel.High })
            {
                using var rt = new CanvasRenderTarget(device, 280, 220, 96f);
                using (var ds = rt.CreateDrawingSession())
                {
                    ds.Clear(Colors.Transparent);
                    var col = Color.FromArgb(255, Convert.ToByte(hex.Substring(1, 2), 16), Convert.ToByte(hex.Substring(3, 2), 16), Convert.ToByte(hex.Substring(5, 2), 16));
                    foreach (var s in strokes)
                        StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, col, 1f, q);
                }
                var bytes = rt.GetPixelBytes();
                sb.AppendLine($"{pen} {q} pixels sha={Convert.ToHexString(SHA256.HashData(bytes))[..24]}");
            }
        }
        return sb.ToString();
    }
}
