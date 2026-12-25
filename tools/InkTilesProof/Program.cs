using System.Diagnostics;
using System.Numerics;
using Microsoft.Graphics.Canvas;
using Microsoft.Graphics.Canvas.Geometry;
using Microsoft.UI;
using Quill.Controls;
using Quill.Helpers;
using Quill.Models;
using Windows.Foundation;
using Windows.UI;
using static QuillProof.SourcePins;

// CONCEPTS-REF 80. The tiles are never told what an edit changed, so what can go wrong is ink that is missing, stays
// behind or looks different. Every check here draws the same strokes one by one and compares the two pictures.
int failures = 0;
void Check(string label, bool ok, string detail = "")
{
    Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

const int PxW = 1000, PxH = 640; const double Dip = 2.0;     // a small window on a 200% screen
var clock = Stopwatch.StartNew();
using var device = new CanvasDevice();
var round = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Round, EndCap = CanvasCapStyle.Round, LineJoin = CanvasLineJoin.Round };
var flat = new CanvasStrokeStyle { StartCap = CanvasCapStyle.Flat, EndCap = CanvasCapStyle.Flat, LineJoin = CanvasLineJoin.Round };
var allPens = Enum.GetValues<PenType>().Where(p => p != PenType.Oil).ToArray();
int drawn = 0; bool breakNext = false;

void One(CanvasDrawingSession ds, in InkTiles.Ink ink) => Stroke(ds, ink, null);
void Stroke(CanvasDrawingSession ds, in InkTiles.Ink ink, Func<Color, Color>? tint)
{
    drawn++;
    if (breakNext) { breakNext = false; throw new InvalidOperationException("made to fail"); }
    var s = ink.Stroke; var c = ColorUtil.Parse(s.Color); if (tint != null) c = tint(c);
    if (ink.Mark == 1) c = Color.FromArgb(c.A, 128, 128, 128);
    if (PenRenderVersion.UsesStampEngine(s)) StampRenderer.DrawDirect(ds, device, s, Vector2.Zero, s.Points.Count, c, ink.Mul, PenQualityLevel.Normal);
    else LegacyStrokeRenderer.Draw(ds, device, s, Vector2.Zero, s.Points.Count, c, ink.Mul, round, flat);
}

PenStroke Made(Random r, PenType[] pens, double wide = 2600, double high = 2000)
{
    var pen = pens[r.Next(pens.Length)];
    float x = (float)(r.NextDouble() * wide - 200), y = (float)(r.NextDouble() * high - 200), a = 10 + (float)r.NextDouble() * 60, f = 0.2f + (float)r.NextDouble() * 0.5f;
    var s = new PenStroke { Pen = pen, Rv = PenRenderVersion.LatestRv(pen), Seed = r.Next(1, 1 << 30), Size = 2 + (float)r.NextDouble() * 8, Sens = 1.2f, Color = new[] { "#FFFFFF", "#4CB3DC", "#FF2BDD", "#E1A619" }[r.Next(4)], Opacity = r.Next(6) == 0 ? 0.5f : null };
    int n = r.Next(9) == 0 ? 1 : 8 + r.Next(40);
    for (int i = 0; i < n; i++) s.Points.Add(new StrokePoint(x + i * 4f + a * MathF.Sin(i * f), y + a * MathF.Cos(i * f * 1.3f), 0.3f + 0.5f * MathF.Abs(MathF.Sin(i * 0.2f))));
    return s;
}
static float Pad(PenStroke s) => PenRenderVersion.UsesStampEngine(s) ? StampRenderer.BakePadFor(s) : s.Size * 2.5f + 6f;

byte[] Shot(Action<CanvasDrawingSession> draw)
{
    using var rt = new CanvasRenderTarget(device, (float)(PxW / Dip), (float)(PxH / Dip), (float)(96 * Dip));
    using (var ds = rt.CreateDrawingSession()) { ds.Clear(Colors.Black); draw(ds); }
    return rt.GetPixelBytes();
}
// how many of the picture's pixels differ by more than 12% of full strength, and the total difference in percent
static (int Off, double Mean) Compare(byte[] a, byte[] b)
{
    int off = 0; long sum = 0;
    for (int i = 0; i < a.Length; i += 4)
    {
        int d = Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
        if (d > 32) off++; sum += d;
    }
    return (off, sum * 100.0 / (a.Length / 4) / 255);
}
// the strongest cell of 20 pixels that has clear ink in one picture and none near it in the other
static string Missing(byte[] want, byte[] got)
{
    const int C = 20; int cw = PxW / C, ch = PxH / C; var w = new double[cw, ch]; var g = new double[cw, ch];
    for (int y = 0; y < ch * C; y++) for (int x = 0; x < cw * C; x++) { int i = (y * PxW + x) * 4; w[x / C, y / C] += want[i] + want[i + 1] + want[i + 2]; g[x / C, y / C] += got[i] + got[i + 1] + got[i + 2]; }
    double Near(double[,] m, int x, int y) { double t = 0; for (int j = Math.Max(0, y - 1); j <= Math.Min(ch - 1, y + 1); j++) for (int i = Math.Max(0, x - 1); i <= Math.Min(cw - 1, x + 1); i++) t += m[i, j]; return t; }
    for (int y = 0; y < ch; y++) for (int x = 0; x < cw; x++)
    {
        if (w[x, y] > 12000 && Near(g, x, y) < w[x, y] * 0.4) return $"ink missing at {x * C},{y * C}";
        if (g[x, y] > 12000 && Near(w, x, y) < g[x, y] * 0.4) return $"ink left behind at {x * C},{y * C}";
    }
    return "";
}

// ---- a random life: edits and views, compared after each ----
{
    var r = new Random(80); long now = 1000; int worstOff = 0; double worstMean = 0; string bad = "", badMove = ""; int steps = 0, looked = 0;
    for (int life = 0; life < 3 && bad == ""; life++)
    {
        using var tiles = new InkTiles { Clock = () => now };
        var pens = life == 0 ? new[] { PenType.Standard, PenType.Calligraphy, PenType.FeltTip, PenType.Highlighter } : allPens;
        var page = new List<PenStroke>(); for (int i = 0; i < 160; i++) page.Add(Made(r, pens));
        var gone = new Stack<(int At, PenStroke S)>(); object owner = new(); float dimmed = 1f;
        double zoom = 1, ox = 0, oy = 0;
        List<InkTiles.Ink> List() => page.Select((s, i) => new InkTiles.Ink(s, i % 5 == 0 ? dimmed : 1f, Pad(s))).ToList();
        for (int step = 0; step < 130 && bad == ""; step++, steps++)
        {
            bool deep = false; string what;
            switch (r.Next(17))
            {
                case 0: case 1: case 2: what = "a new stroke"; page.Add(Made(r, pens)); if (r.Next(2) == 0) page.Add(Made(r, pens)); break;
                case 3: what = "one erased"; if (page.Count > 5) { int k = r.Next(page.Count); gone.Push((k, page[k])); page.RemoveAt(k); } break;
                case 4: what = "thirty erased"; for (int i = 0; i < 30 && page.Count > 60; i++) { int k = r.Next(page.Count); gone.Push((k, page[k])); page.RemoveAt(k); } break;
                case 5: what = "undo of an erase"; for (int i = 0; i < 8 && gone.Count > 0; i++) { var (k, s) = gone.Pop(); page.Insert(Math.Min(k, page.Count), s); } break;
                case 6: what = "one moved"; { var s = page[r.Next(page.Count)]; for (int i = 0; i < s.Points.Count; i++) { var p = s.Points[i]; s.Points[i] = new StrokePoint(p.X + 90, p.Y - 45, p.Pressure); } } break;
                case 7: what = "one recoloured"; page[r.Next(page.Count)].Color = "#30D060"; break;
                case 8: what = "one made wider"; page[r.Next(page.Count)].Size *= 1.6f; break;
                case 9: what = "one brought to the top"; { int k = r.Next(page.Count); var s = page[k]; page.RemoveAt(k); page.Add(s); } break;
                case 10: what = "two swapped"; { int k = r.Next(page.Count), m = r.Next(page.Count); (page[k], page[m]) = (page[m], page[k]); } break;
                case 11: what = "a layer dimmed"; dimmed = dimmed == 1f ? 0.4f : 1f; break;
                case 12: what = "a point inside one changed (announced)"; deep = true; { var s = page[r.Next(page.Count)]; if (s.Points.Count > 6) { var p = s.Points[2]; s.Points[2] = new StrokePoint(p.X + 60, p.Y + 40, p.Pressure); } } break;
                case 13: what = "a pan"; ox += r.Next(-700, 700); oy += r.Next(-500, 500); break;
                case 14: what = "a small pan"; ox += r.NextDouble() * 60 - 30; oy += r.NextDouble() * 60 - 30; break;
                case 15: what = "a zoom"; { double z = Math.Clamp(zoom * Math.Pow(2, r.NextDouble() * 3 - 1.5), 0.15, 6); ox = PxW / 2.0 - (PxW / 2.0 - ox) * z / zoom; oy = PxH / 2.0 - (PxH / 2.0 - oy) * z / zoom; zoom = z; } break;
                default: what = "another page"; if (r.Next(3) == 0) { owner = new(); page = new(); for (int i = 0; i < 100; i++) page.Add(Made(r, pens)); gone.Clear(); } break;
            }
            // stay where the ink is
            ox = Math.Clamp(ox, -2200 * zoom * Dip + PxW * .5, 200 * zoom * Dip); oy = Math.Clamp(oy, -1700 * zoom * Dip + PxH * .5, 200 * zoom * Dip);
            var ink = List(); double scale = zoom * Dip;
            byte[] Tiles()
            {
                tiles.Sync(owner, device, ink, deep); deep = false;
                tiles.Prepare(device, scale, ox, oy, PxW, PxH, Dip, One);
                return Shot(ds =>
                {
                    var world = Matrix3x2.CreateScale((float)zoom) * Matrix3x2.CreateTranslation((float)(Math.Round(ox) / Dip), (float)(Math.Round(oy) / Dip));
                    // in two parts, as the screen hands them over
                    using (ds.CreateLayer(1f, new Rect(0, 0, 210, PxH / Dip))) tiles.Show(ds, new Rect(0, 0, 210, PxH / Dip), Dip, world, One);
                    using (ds.CreateLayer(1f, new Rect(210, 0, PxW / Dip - 210, PxH / Dip))) tiles.Show(ds, new Rect(210, 0, PxW / Dip - 210, PxH / Dip), Dip, world, One);
                });
            }
            var first = Tiles();
            var direct = Shot(ds =>
            {
                ds.Transform = Matrix3x2.CreateScale((float)zoom) * Matrix3x2.CreateTranslation((float)(Math.Round(ox) / Dip), (float)(Math.Round(oy) / Dip));
                foreach (var m in ink) One(ds, m);
            });
            // the very first picture may be soft while a zoom moves, but nothing may be missing or left behind
            if (Missing(direct, first) is { Length: > 0 } hole) badMove = $"life {life} step {step}, {what}, zoom {zoom:F2}: {hole}";
            now += InkTiles.ZoomRestMs + 10; byte[] last = first; int rounds = 0;
            do last = Tiles(); while (tiles.HasPending && ++rounds < 200);
            var (off, mean) = Compare(direct, last); looked++;
            worstOff = Math.Max(worstOff, off); worstMean = Math.Max(worstMean, mean);
            if (tiles.HasPending || off > PxW * PxH / 400 || mean > 0.35) bad = $"life {life} step {step}, {what}, zoom {zoom:F2}: {off} pixels off, {mean:F3}%, pending {tiles.HasPending}";
            if (r.Next(3) == 0) for (int i = 0; i < 40 && tiles.WorkAhead(device, One, still: true); i++) { }
            now += 20;
        }
    }
    Check($"80: after each of {steps} random edits, pans and zooms the settled page is the one drawn stroke by stroke, told of an edit or not", bad == "", bad != "" ? bad : $"{looked} pictures, at most {worstOff} of {PxW * PxH} pixels off, {worstMean:F3}% in all");
    Check("80: and the very next picture, before anything has settled, has no ink missing and none left behind", badMove == "", badMove);
}

// ---- how much is drawn again ----
{
    var r = new Random(7); long now = 1000; using var tiles = new InkTiles { Clock = () => now }; object owner = new();
    var page = new List<PenStroke>(); for (int i = 0; i < 1500; i++) page.Add(Made(r, new[] { PenType.Calligraphy }));
    int Pass(double ox, double oy, double zoom = 1, bool ahead = true)
    {
        drawn = 0; tiles.Sync(owner, device, page.Select(s => new InkTiles.Ink(s, 1f, Pad(s))).ToList(), false);
        tiles.Prepare(device, zoom * Dip, ox, oy, PxW, PxH, Dip, One); return drawn;
    }
    int open = Pass(-800, -800); for (int i = 0; i < 400 && tiles.WorkAhead(device, One, still: true); i++) { }
    int again = Pass(-800, -800), pan = Pass(-800 - 300, -800 - 200); for (int i = 0; i < 400 && tiles.WorkAhead(device, One, still: true); i++) { }
    page.Add(Made(r, new[] { PenType.Calligraphy }, 1, 1)); for (int i = 0; i < page[^1].Points.Count; i++) { var p = page[^1].Points[i]; page[^1].Points[i] = new StrokePoint(p.X + 900, p.Y + 700, p.Pressure); }
    int wrote = Pass(-800 - 300, -800 - 200); page.RemoveAt(page.Count - 1); int undone = Pass(-800 - 300, -800 - 200);
    Check("80: a page that did not change draws no stroke again, and neither does a pan onto what was made ahead", open > 100 && again == 0 && pan <= open / 2, $"opening drew {open} strokes, the same view {again}, a pan {pan}");
    Check("80: a finished stroke is added on top of its tiles, without drawing the ones under it", wrote is > 0 and <= 12, $"{wrote} drawn");
    Check("80: taking it back draws only the strokes around it", undone < open, $"{undone} drawn");
    long most = 0; for (int i = 0; i < 300; i++) { now += 16; Pass(-(i * 97 % 4000), -(i * 61 % 3000), i % 50 < 25 ? 1 : 0.4 + i % 7 * 0.3); most = Math.Max(most, tiles.Bytes); for (int k = 0; k < 3 && tiles.WorkAhead(device, One, still: true); k++) { } }
    Check("80: the pictures kept have a limit, however far the page is walked and zoomed", most <= 96L << 20, $"{most >> 20} MB at most for a window of {PxW}x{PxH}");
    now += 500; Pass(0, 0); tiles.Clear();
    Check("80: closing the page lets every picture go", tiles.Bytes == 0);
    page.Clear(); Pass(0, 0); for (int i = 0; i < 50 && tiles.WorkAhead(device, One, still: true); i++) { }
    Check("80: an empty page keeps no picture at all", tiles.TileCount == 0);
}

// ---- grey behind a selection, a drawing that fails, a picture that is not there ----
{
    var r = new Random(12); object owner = new(); var page = new List<PenStroke>(); for (int i = 0; i < 200; i++) page.Add(Made(r, allPens, 700, 500));
    var ink = page.Select(s => new InkTiles.Ink(s, 1f, Pad(s))).ToList(); var grey = Color.FromArgb(255, 119, 119, 119); const float fade = 0.6f;
    byte Mix(byte a, byte b) => (byte)Math.Round(a + (b - a) * fade);
    // The pens drawn as lines: a stamped one shades its colour in steps, and has been greyed as a finished picture since 76.8.
    var plain = new List<InkTiles.Ink>(); for (int i = 0; i < 200; i++) { var s = Made(r, allPens.Where(p => PenRenderVersion.LatestRv(p) == 0).ToArray(), 700, 500); plain.Add(new InkTiles.Ink(s, 1f, Pad(s))); }
    using var tiles = new InkTiles(); tiles.Sync(owner, device, plain, true); tiles.Prepare(device, Dip, 0, 0, PxW, PxH, Dip, One);
    var full = new Rect(0, 0, PxW / Dip, PxH / Dip);
    var shown = Shot(ds => tiles.Show(ds, full, Dip, Matrix3x2.Identity, One, fade, grey));
    var each = Shot(ds => { foreach (var m in plain) Stroke(ds, m, c => Color.FromArgb(c.A, Mix(c.R, grey.R), Mix(c.G, grey.G), Mix(c.B, grey.B))); });
    var (off, mean) = Compare(each, shown);
    Check("80: the page greyed behind a selection has the colours each stroke had when it was greyed by itself", off < PxW * PxH / 400 && mean < 0.35, $"{off} pixels off, {mean:F3}%");

    var direct = Shot(ds => { foreach (var m in ink) One(ds, m); });
    tiles.Clear(); tiles.Sync(owner, device, ink, true); breakNext = true; bool threw = false;
    try { tiles.Prepare(device, Dip, 0, 0, PxW, PxH, Dip, One); } catch (InvalidOperationException) { threw = true; }
    var broken = Shot(ds => tiles.Show(ds, full, Dip, Matrix3x2.Identity, One));
    tiles.Prepare(device, Dip, 0, 0, PxW, PxH, Dip, One); var mended = Shot(ds => tiles.Show(ds, full, Dip, Matrix3x2.Identity, One));
    var (o1, _) = Compare(direct, broken); var (o2, _) = Compare(direct, mended);
    Check("80: a tile whose drawing failed is never shown half made: its strokes are drawn on the spot, and the tile later", threw && o1 < PxW * PxH / 300 && o2 < PxW * PxH / 300, $"threw {threw}, {o1} and {o2} pixels off");

    var marked = ink.Select((m, i) => i % 3 == 0 ? m with { Mark = 1 } : m).ToList();
    tiles.Sync(owner, device, marked, false); int found = tiles.Changes; tiles.Prepare(device, Dip, 0, 0, PxW, PxH, Dip, One);
    var now = Shot(ds => tiles.Show(ds, full, Dip, Matrix3x2.Identity, One)); var want = Shot(ds => { foreach (var m in marked) One(ds, m); });
    Check("80: a stroke that only looks different from now on is drawn again", found == marked.Count(m => m.Mark == 1) && Compare(want, now).Off < PxW * PxH / 300, $"{found} found");
}

// ---- where the app uses them ----
{
    string code = CodeOf("src", "Quill", "Controls", "InkSurface.cs");
    var p1 = PinIn(code, "private int PrepareTiles()", "ExportChromeless || _replaying || _spacing || AudioPlayheadPosition != null) return -1;", "plan.InkCacheStep(_page, _drawPass)",
        "bool before = _inCanvasDraw;", "_inCanvasDraw = false;", "_tiles.Sync(", "_tiles.Prepare(", "catch", "_tiles.Clear();", "return -1;", "finally { _inCanvasDraw = before; }");
    var p2 = PinIn(code, "private void OnRegionsInvalidated(", "_tileStep = PrepareTiles();", "foreach (var region in args.InvalidatedRegions)");
    var p3 = PinIn(code, "private void FindLiveInk()", "_movingSel ? _selectedSet.Contains(s) : IsSubject(s)", "_liveSet.Add(s);");
    Check("80: an export, a replay, opened space and a playing recording draw the strokes themselves, and so does the page when anything fails", p1.Ok && p2.Ok && p3.Ok, $"{p1.Why} {p2.Why} {p3.Why}");
}
Console.WriteLine($"{(failures == 0 ? "ALL PASS" : failures + " FAILED")} in {clock.Elapsed.TotalSeconds:F0} s");
return failures == 0 ? 0 : 1;
