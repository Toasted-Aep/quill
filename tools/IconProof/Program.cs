using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using Quill.Helpers;

// ICON GEOMETRY PROOF (Speed round 2, step 3 / F4 part 1).
// Exit code = number of failed checks. Nothing is written to disk, no window is opened.

namespace Quill.Tools;

internal static class Program
{
    private static int _checks, _fails;

    private static void Check(string name, bool ok, string detail = "")
    {
        _checks++;
        if (!ok) _fails++;
        Console.WriteLine((ok ? "ok      " : "FAILED  ") + name + (detail.Length > 0 && !ok ? "  -> " + detail : ""));
    }

    // ---- the canonical form both parsers are reduced to -------------------------
    private sealed record Piece(string Tag, double[] N)
    {
        public override string ToString() =>
            Tag + "(" + string.Join(",", N.Select(v => v.ToString("0.####", CultureInfo.InvariantCulture))) + ")";
    }

    private static List<Piece> FromModel(PathGeometryData m)
    {
        var l = new List<Piece> { new("FILL", new double[] { m.EvenOdd ? 0 : 1 }) };
        foreach (var f in m.Figures)
        {
            l.Add(new Piece("M", new double[] { f.StartX, f.StartY }));
            foreach (var s in f.Segments)
            {
                switch (s.Kind)
                {
                    case PathSegmentKind.Line: l.Add(new Piece("L", new double[] { s.X1, s.Y1 })); break;
                    case PathSegmentKind.Cubic: l.Add(new Piece("C", new double[] { s.X1, s.Y1, s.X2, s.Y2, s.X3, s.Y3 })); break;
                    case PathSegmentKind.Quadratic: l.Add(new Piece("Q", new double[] { s.X1, s.Y1, s.X2, s.Y2 })); break;
                    case PathSegmentKind.Arc:
                        l.Add(new Piece("A", new double[] { s.X2, s.Y2, s.Rotation, s.LargeArc ? 1 : 0, s.Clockwise ? 1 : 0, s.X1, s.Y1 }));
                        break;
                }
            }
            l.Add(new Piece(f.IsClosed ? "Z" : "O", Array.Empty<double>()));
        }
        return l;
    }

    private static List<Piece> FromPathGeometry(PathGeometry pg)
    {
        var l = new List<Piece> { new("FILL", new double[] { pg.FillRule == FillRule.EvenOdd ? 0 : 1 }) };
        foreach (var f in pg.Figures)
        {
            l.Add(new Piece("M", new[] { f.StartPoint.X, f.StartPoint.Y }));
            foreach (var seg in f.Segments)
            {
                switch (seg)
                {
                    case LineSegment ls: l.Add(new Piece("L", new[] { ls.Point.X, ls.Point.Y })); break;
                    case PolyLineSegment pl: foreach (var p in pl.Points) l.Add(new Piece("L", new[] { p.X, p.Y })); break;
                    case BezierSegment bs:
                        l.Add(new Piece("C", new[] { bs.Point1.X, bs.Point1.Y, bs.Point2.X, bs.Point2.Y, bs.Point3.X, bs.Point3.Y })); break;
                    case PolyBezierSegment pb:
                        for (int i = 0; i + 2 < pb.Points.Count; i += 3)
                            l.Add(new Piece("C", new[] { pb.Points[i].X, pb.Points[i].Y, pb.Points[i + 1].X, pb.Points[i + 1].Y, pb.Points[i + 2].X, pb.Points[i + 2].Y }));
                        break;
                    case QuadraticBezierSegment qs:
                        l.Add(new Piece("Q", new[] { qs.Point1.X, qs.Point1.Y, qs.Point2.X, qs.Point2.Y })); break;
                    case PolyQuadraticBezierSegment pq:
                        for (int i = 0; i + 1 < pq.Points.Count; i += 2)
                            l.Add(new Piece("Q", new[] { pq.Points[i].X, pq.Points[i].Y, pq.Points[i + 1].X, pq.Points[i + 1].Y }));
                        break;
                    case ArcSegment a:
                        l.Add(new Piece("A", new[] { a.Size.Width, a.Size.Height, a.RotationAngle, a.IsLargeArc ? 1.0 : 0.0,
                                                     a.SweepDirection == SweepDirection.Clockwise ? 1.0 : 0.0, a.Point.X, a.Point.Y }));
                        break;
                    default: l.Add(new Piece("?" + seg.GetType().Name, Array.Empty<double>())); break;
                }
            }
            l.Add(new Piece(f.IsClosed ? "Z" : "O", Array.Empty<double>()));
        }
        return l;
    }

    private static List<Piece> FromWpf(string data) => FromPathGeometry(PathGeometry.CreateFromGeometry(Geometry.Parse(data)));

    private static List<Piece> FromBuilt(PathGeometryData m) => FromPathGeometry((PathGeometry)Built.BuildGeometry(m));

    /// <summary>Null when the two agree; otherwise what differs. The numbers are floats on
    /// one side and doubles on the other, so they are compared to 1e-4 (absolute, plus a
    /// relative part for large coordinates).</summary>
    private static string? Diff(List<Piece> a, List<Piece> b)
    {
        if (a.Count != b.Count) return $"{a.Count} pieces vs {b.Count}: {string.Join(" ", a.Take(6))} ... | {string.Join(" ", b.Take(6))} ...";
        for (int i = 0; i < a.Count; i++)
        {
            if (a[i].Tag != b[i].Tag || a[i].N.Length != b[i].N.Length) return $"piece {i}: {a[i]} vs {b[i]}";
            for (int k = 0; k < a[i].N.Length; k++)
            {
                double x = a[i].N[k], y = b[i].N[k];
                if (Math.Abs(x - y) > 1e-4 + 1e-6 * Math.Max(Math.Abs(x), Math.Abs(y))) return $"piece {i}: {a[i]} vs {b[i]}";
            }
        }
        return null;
    }

    // ---- finding every path string in src/Quill ----------------------------------
    private static string? FindRoot()
    {
        string? d = AppContext.BaseDirectory;
        while (d != null && !File.Exists(Path.Combine(d, "Quill.sln"))) d = Path.GetDirectoryName(d);
        return d;
    }

    private static readonly Regex Literal = new("\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"", RegexOptions.Compiled);
    private static readonly Regex Joined = new("(?<![\\$@\\w])\"(?:[^\"\\\\\\r\\n]|\\\\.)*\"(?:\\s*\\+\\s*\"(?:[^\"\\\\\\r\\n]|\\\\.)*\")*", RegexOptions.Compiled);
    private static readonly Regex PathLike = new("^\\s*(?:[Ff][01]\\s*)?[Mm]\\s*[-+.\\d][-+.\\d\\sMmLlHhVvCcSsQqTtAaZzeE,]*$", RegexOptions.Compiled);
    private static readonly Regex XamlData = new("\\bData=\"([^\"]+)\"", RegexOptions.Compiled);

    private static IEnumerable<(string File, string Data)> PathStrings(string root)
    {
        string src = Path.Combine(root, "src", "Quill");
        foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            string text = File.ReadAllText(file);
            foreach (Match m in Joined.Matches(text))
            {
                var sb = new StringBuilder();
                foreach (Match lit in Literal.Matches(m.Value))
                {
                    string body = lit.Value.Substring(1, lit.Value.Length - 2);
                    if (body.Contains('\\')) { sb.Clear(); break; }
                    sb.Append(body);
                }
                string s = sb.ToString();
                if (s.Length >= 8 && PathLike.IsMatch(s) && !file.EndsWith("PathData.cs")) yield return (Path.GetRelativePath(src, file), s);
            }
        }
        foreach (string file in Directory.EnumerateFiles(src, "*.xaml", SearchOption.AllDirectories))
        {
            if (file.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) ||
                file.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)) continue;
            string text = File.ReadAllText(file);
            foreach (Match m in XamlData.Matches(text))
            {
                string s = m.Groups[1].Value;
                if (s.Length >= 8 && PathLike.IsMatch(s)) yield return (Path.GetRelativePath(src, file), s);
            }
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string? root = FindRoot();
        if (root == null) { Console.WriteLine("Quill.sln not found above " + AppContext.BaseDirectory); return 1; }

        // ---------------------------------------------------------------- unit cases
        var cases = new (string Path, string Expect)[]
        {
            ("M 1 2 L 3 4 Z", "FILL(0) M(1,2) L(3,4) Z()"),
            ("M 5 5 m 1 1 l 1 0", "FILL(0) M(5,5) O() M(6,6) L(7,6) O()"),
            ("M1,2 3,4 5,6", "FILL(0) M(1,2) L(3,4) L(5,6) O()"),
            ("m1 2 3 4 5 6", "FILL(0) M(1,2) L(4,6) L(9,12) O()"),
            ("M 10 10 h 5 v 5 H 0 V 0 Z", "FILL(0) M(10,10) L(15,10) L(15,15) L(0,15) L(0,0) Z()"),
            ("F1 M 0 0 L 1 1", "FILL(1) M(0,0) L(1,1) O()"),
            ("F0M0 0L1 1", "FILL(0) M(0,0) L(1,1) O()"),
            ("M 0 0 C 1 1 2 2 3 3 S 5 5 6 6", "FILL(0) M(0,0) C(1,1,2,2,3,3) C(4,4,5,5,6,6) O()"),
            ("M 0 0 S 5 5 6 6", "FILL(0) M(0,0) C(0,0,5,5,6,6) O()"),
            ("M 0 0 Q 1 2 3 0 T 6 0", "FILL(0) M(0,0) Q(1,2,3,0) Q(5,-2,6,0) O()"),
            ("M 0 0 c 1 1 2 2 3 3 3 3 4 4 5 5", "FILL(0) M(0,0) C(1,1,2,2,3,3) C(6,6,7,7,8,8) O()"),
            ("M 1 1 a 2 3 30 1 0 4 0", "FILL(0) M(1,1) A(2,3,30,1,0,5,1) O()"),
            ("M 1 1 A 2 2 0 0 1 3 3", "FILL(0) M(1,1) A(2,2,0,0,1,3,3) O()"),
            ("M 1 1 L 2 2 Z L 3 3", "FILL(0) M(1,1) L(2,2) Z() M(1,1) L(3,3) O()"),
            ("M 1 1 L 2 2 M 5 5 L 6 6", "FILL(0) M(1,1) L(2,2) O() M(5,5) L(6,6) O()"),
            ("M 1.5.5 2-3", "FILL(0) M(1.5,0.5) L(2,-3) O()"),
            ("M 1e1 2E-1 L 3 4", "FILL(0) M(10,0.2) L(3,4) O()"),
            ("M 0 0 l 1 0 1 0 z m 5 5 l 1 0", "FILL(0) M(0,0) L(1,0) L(2,0) Z() M(5,5) L(6,5) O()"),
            ("M 0 0 C 1 2 3 4 5 6 S 7 8 9 10 S 11 12 13 14", "FILL(0) M(0,0) C(1,2,3,4,5,6) C(7,8,7,8,9,10) C(11,12,11,12,13,14) O()"),
            ("M 0 0 Q 2 4 6 2 T 12 2 T 18 4", "FILL(0) M(0,0) Q(2,4,6,2) Q(10,0,12,2) Q(14,4,18,4) O()"),
            ("M 10 20 q 3 4 7 8", "FILL(0) M(10,20) Q(13,24,17,28) O()"),
            ("M 5 12 L 15 20 Z l 3 4", "FILL(0) M(5,12) L(15,20) Z() M(5,12) L(8,16) O()"),
            ("M 5 12 L 15 20 Z m 3 4 l 2 2", "FILL(0) M(5,12) L(15,20) Z() M(8,16) L(10,18) O()"),
        };
        foreach (var (p, expect) in cases)
        {
            var m = PathGeometryData.TryParse(p);
            string got = m == null ? "(null)" : string.Join(" ", FromModel(m));
            Check("unit: " + p, got == expect, "got " + got + "  expected " + expect);
            if (m != null)
            {
                string? bdiff = Diff(FromBuilt(m), FromWpf(p));
                Check("unit built == WPF: " + p, bdiff == null, bdiff ?? "");
            }
        }

        // Strings the parser must REFUSE (so the caller falls back to XamlReader.Load, as before).
        foreach (var bad in new[] { "", "   ", "L 1 2", "M", "M 1", "M 1 2 X 3", "M 1 2 L 3", "M 1 2 Z Z", "M 1 2 Z", "M 1 2 L 3 4 M 3 4", "M 1 2 L 3 4 M 3 4 Z",
                                    "M 1 2 L 3 4 junk", "M 1 2 A 1 1 0 2 0 3 3", "M 1e999 2 L 3 4", "M 1,,2 L 3 4", "F2 M 1 2 L 3 4", "M 1 2 L 3 4 ,", "Mx" })
        {
            Check("refused: '" + bad + "'", PathGeometryData.TryParse(bad) == null);
        }
        Check("refused: null", PathGeometryData.TryParse(null) == null);

        // FloatingWindow corner marks read from FloatingWindow.cs
        var corner = new List<string> { "M 2,14 A 12,12 0 0 1 14,2" };
        string fwSrc = File.ReadAllText(Path.Combine(root, "src", "Quill", "Controls", "FloatingWindow.cs")).Replace("\r\n", "\n");
        var fm = Regex.Match(fwSrc, "string outline = right\\s*\\n\\s*\\? \\$\"([^\"\\n]*)\"\\s*\\n\\s*: \\$\"([^\"\\n]*)\";");
        var rightTpl = fm.Success ? fm.Groups[1].Value : "";
        var leftTpl = fm.Success ? fm.Groups[2].Value : "";
        double realR = double.NaN, realS = double.NaN;
        {
            var mTop = Regex.Match(fwSrc, @"internal const double TopRadius = ([0-9.]+);");
            var mBorder = Regex.Match(fwSrc, @"private const double PanelBorder = ([0-9.]+);");
            var mHead = Regex.Match(fwSrc, @"private const double HeaderH = ([0-9.]+);");
            bool shape = fwSrc.Contains("private const double Radius = TopRadius;") && fwSrc.Contains("private const double InnerRadius = Radius - PanelBorder;") &&
                         fwSrc.Contains("private static readonly double CornerSide = HeaderH;") && fwSrc.Contains("double r = InnerRadius, s = CornerSide;");
            if (mTop.Success && mBorder.Success && mHead.Success && shape)
            {
                realR = double.Parse(mTop.Groups[1].Value, CultureInfo.InvariantCulture) - double.Parse(mBorder.Groups[1].Value, CultureInfo.InvariantCulture);
                realS = double.Parse(mHead.Groups[1].Value, CultureInfo.InvariantCulture);
            }
        }
        string FillCorner(string tpl, double r, double s) => Regex.Replace(tpl, @"\{([^{}]*)\}", m =>
        {
            string e = Regex.Replace(m.Groups[1].Value, @"\s+", "");
            double v = e == "r" ? r : e == "s" ? s : e == "s-r" ? s - r : throw new InvalidOperationException("a corner expression this reader does not know: {" + e + "}");
            return v.ToString(CultureInfo.InvariantCulture);
        });
        bool cornerRead = fm.Success && !double.IsNaN(realR);
        string cornerWhy = cornerRead ? "" : "could not read the two outline formulas or the radius and side from FloatingWindow.cs";
        try
        {
            if (cornerRead)
            {
                var rs = new List<double> { 8.0, 10.0, 12.5, 14.0, realR };
                var ss = new List<double> { 22.0, 26.0, 30.5, 34.0, realS };
                foreach (double r in rs)
                    foreach (double s in ss)
                    {
                        corner.Add(FillCorner(rightTpl, r, s));
                        corner.Add(FillCorner(leftTpl, r, s));
                    }
            }
        }
        catch (InvalidOperationException ex) { cornerRead = false; cornerWhy = ex.Message; }
        Check("corner marks: both outline formulas and the real radius and side are read from FloatingWindow.cs", cornerRead, cornerWhy + $" (right: {rightTpl}; left: {leftTpl}; r={realR}, s={realS})");
        int cornerBad = 0, cornerBuiltBad = 0;
        foreach (var d in corner)
        {
            var m = PathGeometryData.TryParse(d);
            var wpf = FromWpf(d);
            string? why = m == null ? "refused" : Diff(FromModel(m), wpf);
            if (why != null) { cornerBad++; Console.WriteLine("  corner mark differs: " + d + " : " + why); }
            string? bwhy = m == null ? "refused" : Diff(FromBuilt(m), wpf);
            if (bwhy != null) { cornerBuiltBad++; Console.WriteLine("  corner mark built differs: " + d + " : " + bwhy); }
        }
        Check($"corner marks ({corner.Count}) equal WPF's parse", cornerBad == 0);
        Check($"corner marks ({corner.Count}) BuildGeometry equals WPF", cornerBuiltBad == 0);

        // ------------------------------------------------ every path string in the source
        var all = PathStrings(root).ToList();
        var distinct = all.Select(x => x.Data).Distinct(StringComparer.Ordinal).ToList();
        int iconsFileCount = all.Count(x => x.File.Equals(Path.Combine("Helpers", "Icons.cs"), StringComparison.OrdinalIgnoreCase));
        Console.WriteLine($"found {all.Count} path strings in src/Quill ({distinct.Count} distinct) in {all.Select(x => x.File).Distinct().Count()} file(s)");
        foreach (var g in all.GroupBy(x => x.File).OrderBy(g => g.Key)) Console.WriteLine($"  {g.Key}: {g.Count()}");
        Check("the scan found the icon strings (at least 120 distinct, Icons.cs included)", distinct.Count >= 120 && iconsFileCount >= 70, $"distinct={distinct.Count}, Icons.cs={iconsFileCount}");

        int refused = 0, differs = 0, builtDiffers = 0, ok = 0;
        var used = new Dictionary<char, int>();
        foreach (var d in distinct)
        {
            foreach (char c in d) if (char.IsLetter(c)) used[c] = used.GetValueOrDefault(c) + 1;
            var m = PathGeometryData.TryParse(d);
            if (m == null) { refused++; Console.WriteLine("  REFUSED (falls back to XamlReader): " + d); continue; }
            string? why;
            try
            {
                var wpf = FromWpf(d);
                why = Diff(FromModel(m), wpf);
                if (why == null)
                {
                    string? bwhy = Diff(FromBuilt(m), wpf);
                    if (bwhy != null) { builtDiffers++; Console.WriteLine("  BUILT DIFFERS: " + d + "\n      " + bwhy); }
                }
            }
            catch (Exception ex) { why = "WPF could not parse it: " + ex.Message; }
            if (why != null) { differs++; Console.WriteLine("  DIFFERS: " + d + "\n      " + why); }
            else ok++;
        }
        Console.WriteLine("commands used in the icon strings: " + string.Join(" ", used.OrderBy(k => k.Key).Select(k => k.Key + "x" + k.Value)));
        Check($"every distinct icon string ({distinct.Count}) parses to the same geometry as WPF's parser ({ok} equal, {differs} differ)", differs == 0);
        Check($"every distinct icon string ({distinct.Count}) BuildGeometry equals WPF ({builtDiffers} differ)", builtDiffers == 0);
        Check($"no icon string is refused ({refused} refused): every one takes the cached route", refused == 0);

        // Verify all Icons.cs constants and new Charcoal/Airbrush pen icon strings were checked
        string iconsRaw = File.ReadAllText(Path.Combine(root, "src", "Quill", "Helpers", "Icons.cs"));
        string mwRaw = File.ReadAllText(Path.Combine(root, "src", "Quill", "MainWindow.xaml.cs"));
        var iconConstMatches = Regex.Matches(iconsRaw, @"public const string\s+(\w+)\s*=");
        bool hasNewPens = iconsRaw.Contains("PenType.Charcoal") && iconsRaw.Contains("PenType.Airbrush")
            && mwRaw.Contains("PenType.Charcoal =>") && mwRaw.Contains("PenType.Airbrush =>");
        Check("Icons.cs scan covers all public const strings and new Charcoal/Airbrush pen icons",
              iconConstMatches.Count >= 60 && iconsFileCount >= iconConstMatches.Count && hasNewPens,
              $"consts={iconConstMatches.Count}, scannedInIcons={iconsFileCount}, hasNewPens={hasNewPens}");

        // the parse is a pure function of the text
        bool stable = true;
        foreach (var d in distinct.Take(40))
        {
            var a = PathGeometryData.TryParse(d); var b = PathGeometryData.TryParse(d);
            if (a == null || b == null || Diff(FromModel(a), FromModel(b)) != null) stable = false;
        }
        Check("parsing the same string twice gives the same numbers", stable);

        // ------------------------------------------------ the cache, run with counting fakes
        {
            var made = new List<object>();
            int xaml = 0;
            var cache = new PathGeometryCache<object>(m => { var o = new object(); made.Add(o); return o; }, s => { xaml++; return "xaml:" + s; });
            object a1 = cache.Get("M 0 0 L 10 10 L 0 10 Z"), a2 = cache.Get("M 0 0 L 10 10 L 0 10 Z");
            Check("cache: a string is parsed once however often it is asked for", cache.Parses == 1, "parses " + cache.Parses);
            Check("cache: every call builds a FRESH geometry (never the same instance twice)", cache.Builds == 2 && !ReferenceEquals(a1, a2) && made.Count == 2, $"builds {cache.Builds}, same instance {ReferenceEquals(a1, a2)}");
            Check("cache: an accepted string never goes to XamlReader", cache.Fallbacks == 0 && xaml == 0);
            for (int i = 0; i < 100; i++) { cache.Get("M 0 0 L 10 10 L 0 10 Z"); cache.Get("M 1 1 H 5 V 5 Z"); cache.Get("M 2 2 a 1 1 0 0 1 3 3"); }
            Check("cache: 300 calls over 3 distinct strings parse 3 strings in all", cache.Parses == 3, "parses " + cache.Parses);
            object r1 = cache.Get("M 1 2 L"), r2 = cache.Get("M 1 2 L");
            Check("cache: a string the parser refuses is parsed once and always goes the old way", cache.Parses == 4 && xaml == 2 && Equals(r1, "xaml:M 1 2 L") && Equals(r2, r1), $"parses {cache.Parses}, xaml loads {xaml}");

            int attempts = 0, viaXaml = 0;
            var flaky = new PathGeometryCache<object>(m => { attempts++; throw new InvalidOperationException("build failed"); }, s => { viaXaml++; return "xaml:" + s; });
            object f1 = flaky.Get("M 0 0 L 1 1"), f2 = flaky.Get("M 0 0 L 1 1"), f3 = flaky.Get("M 0 0 L 1 1");
            Check("cache: a build that throws falls back to XamlReader, and is not tried again for that string", attempts == 1 && viaXaml == 3 && Equals(f1, "xaml:M 0 0 L 1 1") && flaky.Builds == 0, $"attempts {attempts}, xaml {viaXaml}");

            var small = new PathGeometryCache<object>(m => new object(), s => s, cap: 2);
            small.Get("M 0 0 L 1 1"); small.Get("M 0 0 L 2 2"); small.Get("M 0 0 L 3 3"); small.Get("M 0 0 L 3 3");
            small.Get("M 0 0 L 1 1");
            Check("cache: the cap stops it growing (a string past the cap is parsed each time, never wrong)", small.Parses == 4 && small.Builds == 5, $"parses {small.Parses}, builds {small.Builds}");

            var shared = new PathGeometryCache<object>(m => new object(), s => s);
            var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
            Parallel.For(0, 400, i => { var g = shared.Get("M 0 0 L " + (i % 5) + " 1 Z"); lock (seen) seen.Add(g); });
            Check("cache: 400 calls from many threads give 400 different geometries and parse 5 strings", seen.Count == 400 && shared.Parses >= 5 && shared.Parses <= 5 * Environment.ProcessorCount, $"{seen.Count} geometries, {shared.Parses} parses");
        }

        // ------------------------------------------------ headless timing: parse+build vs cached build
        {
            const int N = 12000;
            int idx = 0;
            // Warmup
            var warmCache = new PathGeometryCache<Geometry>(Built.BuildGeometry, s => Geometry.Parse(s));
            foreach (var d in distinct) { _ = Geometry.Parse(d); _ = warmCache.Get(d); }

            var swWpf = Stopwatch.StartNew();
            for (int i = 0; i < N; i++)
            {
                _ = PathGeometry.CreateFromGeometry(Geometry.Parse(distinct[idx]));
                idx = (idx + 1) % distinct.Count;
            }
            swWpf.Stop();

            idx = 0;
            var swCache = Stopwatch.StartNew();
            for (int i = 0; i < N; i++)
            {
                _ = warmCache.Get(distinct[idx]);
                idx = (idx + 1) % distinct.Count;
            }
            swCache.Stop();

            Console.WriteLine($"timing ({N} icon builds across {distinct.Count} distinct paths): WPF Parse={swWpf.Elapsed.TotalMilliseconds:F2} ms ({swWpf.Elapsed.TotalMilliseconds * 1000 / N:F2} us/call), PathGeometryCache={swCache.Elapsed.TotalMilliseconds:F2} ms ({swCache.Elapsed.TotalMilliseconds * 1000 / N:F2} us/call, parses={warmCache.Parses}, fallbacks={warmCache.Fallbacks})");
            Check("timing: warm PathGeometryCache runs with 0 additional parses and 0 fallbacks",
                  warmCache.Parses == distinct.Count && warmCache.Fallbacks == 0);
        }

        // ------------------------------------------------ every route into the parser is the cached one
        {
            string Read(params string[] rel) => File.ReadAllText(Path.Combine(new[] { root, "src", "Quill" }.Concat(rel).ToArray())).Replace("\r\n", "\n");
            var all2 = Directory.EnumerateFiles(Path.Combine(root, "src", "Quill"), "*.cs", SearchOption.AllDirectories)
                .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)).ToList();
            var loads = all2.SelectMany(f => File.ReadAllLines(f).Select((l, i) => (f, i, l)).Where(x => x.l.Contains("XamlReader.Load("))).ToList();
            Check("XamlReader.Load appears in exactly one place in src/Quill: the fallback inside Icons.GeoViaXaml",
                  loads.Count == 1 && loads[0].f.EndsWith("Icons.cs"), string.Join("; ", loads.Select(x => Path.GetFileName(x.f) + ":" + (x.i + 1))));
            string icons = Read("Helpers", "Icons.cs");
            Check("Icons.Geo is the cache: Geo(data) => Paths.Get(data), built from PathGeometryCache with BuildGeometry and GeoViaXaml",
                  icons.Contains("public static Geometry Geo(string data) => Paths.Get(data);") &&
                  icons.Contains("new(BuildGeometry, GeoViaXaml);") && icons.Contains("PathGeometryCache<Geometry> Paths"));
            string mw = Read("MainWindow.xaml.cs");
            Check("MainWindow: the pen-chip parser and MakeIconPath both go through Icons.Geo",
                  mw.Contains("ParseGeometry(string data) => Icons.Geo(data);") && mw.Contains("new Microsoft.UI.Xaml.Shapes.Path { Data = Icons.Geo(data) };"));
            string fw = Read("Controls", "FloatingWindow.cs");
            Check("FloatingWindow.ParseGeometry goes through Icons.Geo", fw.Contains("internal static Geometry ParseGeometry(string data) => Quill.Helpers.Icons.Geo(data);"));
            Check("Icons.BuildGeometry builds line, cubic, quadratic and arc segments, the fill rule, closed and filled figures",
                  icons.Contains("new LineSegment") && icons.Contains("new BezierSegment") && icons.Contains("new QuadraticBezierSegment") && icons.Contains("new ArcSegment") &&
                  icons.Contains("FillRule = m.EvenOdd ? FillRule.EvenOdd : FillRule.Nonzero") && icons.Contains("IsClosed = f.IsClosed, IsFilled = true") &&
                  icons.Contains("SweepDirection = s.Clockwise ? SweepDirection.Clockwise : SweepDirection.Counterclockwise") &&
                  icons.Contains("IsLargeArc = s.LargeArc") && icons.Contains("RotationAngle = s.Rotation") && icons.Contains("Size = new Size(s.X2, s.Y2)"));
        }

        Console.WriteLine($"\n{_checks - _fails}/{_checks} checks passed");
        return _fails;
    }
}
