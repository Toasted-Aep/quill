using System.Globalization;

namespace Quill.Helpers;

public enum PathSegmentKind : byte { Line, Cubic, Quadratic, Arc }

/// <summary>One segment of a parsed path, in absolute coordinates. Which fields
/// are used depends on <see cref="Kind"/>:
/// Line = (X1,Y1) is the end point.
/// Cubic = (X1,Y1) and (X2,Y2) are the control points, (X3,Y3) the end point.
/// Quadratic = (X1,Y1) is the control point, (X2,Y2) the end point.
/// Arc = (X1,Y1) is the end point, (X2,Y2) the radii (the arc's Size), with the
/// rotation in degrees and the large-arc and clockwise flags.</summary>
public readonly struct PathSeg
{
    public readonly PathSegmentKind Kind;
    public readonly float X1, Y1, X2, Y2, X3, Y3;
    public readonly double Rotation;
    public readonly bool LargeArc, Clockwise;

    public PathSeg(PathSegmentKind kind, float x1, float y1, float x2 = 0, float y2 = 0, float x3 = 0, float y3 = 0,
                   double rotation = 0, bool largeArc = false, bool clockwise = false)
    {
        Kind = kind; X1 = x1; Y1 = y1; X2 = x2; Y2 = y2; X3 = x3; Y3 = y3;
        Rotation = rotation; LargeArc = largeArc; Clockwise = clockwise;
    }
}

public sealed class PathFigureData
{
    public float StartX, StartY;
    public bool IsClosed;
    public PathSeg[] Segments = Array.Empty<PathSeg>();
}

/// <summary>A path string in the XAML path mini-language ("M 1 2 L 3 4 Z", with the
/// optional F0 / F1 fill-rule prefix) parsed ONCE into plain numbers. It has no
/// WinUI in it: Icons turns it into a fresh PathGeometry every time one is wanted,
/// so a repeat press never goes back through XamlReader.Load, and a headless
/// harness can compare it with an independent parse of every icon string.
///
/// <para>The parse is strict on purpose. Anything it does not understand - a
/// command it does not know, a number it cannot read, a figure with no segment in
/// it, trailing text, a value that is not finite - returns null, and the caller
/// falls back to XamlReader.Load, which is exactly what ran before. So a string
/// this class gets wrong can only be one it ACCEPTS, and the harness compares
/// every accepted icon string against a second parser.</para></summary>
public sealed class PathGeometryData
{
    /// <summary>F0 or no prefix: even-odd (what XAML gives a path without a prefix).</summary>
    public bool EvenOdd = true;
    public PathFigureData[] Figures = Array.Empty<PathFigureData>();

    public static PathGeometryData? TryParse(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        try { return new Parser(data).Run(); }
        catch { return null; }
    }

    private sealed class Parser
    {
        private readonly string _s;
        private int _i;
        private readonly List<PathFigureData> _figures = new();
        private List<PathSeg>? _segs;      // the open figure's segments (null: none open)
        private float _figStartX, _figStartY;
        private double _cx, _cy;           // the current point
        private double _sx, _sy;           // where the current figure started
        private double _lastCtrlX, _lastCtrlY;
        private char _lastKind;            // 'C' after C/S, 'Q' after Q/T, else ' '

        public Parser(string s) { _s = s; }

        private bool Eof => _i >= _s.Length;

        private void SkipWs() { while (_i < _s.Length && char.IsWhiteSpace(_s[_i])) _i++; }

        /// <summary>Whitespace, then at most one comma, then whitespace. True when a comma was read.</summary>
        private bool SkipSep()
        {
            SkipWs();
            if (_i < _s.Length && _s[_i] == ',') { _i++; SkipWs(); return true; }
            return false;
        }

        private static bool StartsNumber(char c) => (c >= '0' && c <= '9') || c == '+' || c == '-' || c == '.';

        private bool NextIsNumber()
        {
            bool comma = SkipSep();
            if (!Eof && StartsNumber(_s[_i])) return true;
            if (comma) throw new FormatException("a comma with no number after it");
            return false;
        }

        private double Number()
        {
            SkipSep();
            int start = _i;
            if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
            int digits = 0;
            while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') { _i++; digits++; }
            if (_i < _s.Length && _s[_i] == '.')
            {
                _i++;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') { _i++; digits++; }
            }
            if (digits == 0) throw new FormatException("number expected");
            if (_i < _s.Length && (_s[_i] == 'e' || _s[_i] == 'E'))
            {
                int save = _i;
                _i++;
                if (_i < _s.Length && (_s[_i] == '+' || _s[_i] == '-')) _i++;
                int ed = 0;
                while (_i < _s.Length && _s[_i] >= '0' && _s[_i] <= '9') { _i++; ed++; }
                if (ed == 0) _i = save;
            }
            double v = double.Parse(_s.AsSpan(start, _i - start), NumberStyles.Float, CultureInfo.InvariantCulture);
            if (!double.IsFinite(v)) throw new FormatException("not finite");
            return v;
        }

        private bool Flag()
        {
            SkipSep();
            if (Eof) throw new FormatException("flag expected");
            char c = _s[_i];
            if (c != '0' && c != '1') throw new FormatException("flag expected");
            _i++;
            return c == '1';
        }

        private void OpenFigureHere()
        {
            _segs = new List<PathSeg>();
            _figStartX = (float)_cx; _figStartY = (float)_cy;
            _sx = _cx; _sy = _cy;
        }

        private void CloseFigure(bool closed, bool allowEmpty = false)
        {
            if (_segs == null) return;
            if (_segs.Count == 0 && !allowEmpty) throw new FormatException("a figure with no segment");
            _figures.Add(new PathFigureData
            {
                StartX = _figStartX, StartY = _figStartY, IsClosed = closed, Segments = _segs.ToArray()
            });
            _segs = null;
        }

        private void Need()
        {
            if (_segs == null) OpenFigureHere();   // after Z: a new figure starts where the last began
        }

        public PathGeometryData? Run()
        {
            var result = new PathGeometryData();
            SkipWs();
            if (!Eof && (_s[_i] == 'F' || _s[_i] == 'f'))
            {
                _i++;
                if (Eof || (_s[_i] != '0' && _s[_i] != '1')) return null;
                result.EvenOdd = _s[_i] == '0';
                _i++;
                SkipWs();
            }
            if (Eof) return null;
            bool first = true;
            while (true)
            {
                SkipWs();
                if (Eof) break;
                char c = _s[_i++];
                if (first && c != 'M' && c != 'm') return null;
                first = false;
                bool rel = char.IsLower(c);
                switch (char.ToUpperInvariant(c))
                {
                    case 'M':
                    {
                        // A move straight after a move leaves the first one with no segment (the dial's
                        // dotted marks start "M12 12 m -3.2,0"). The parser keeps it as an empty figure,
                        // as WPF's does; it draws nothing. Any other empty figure is refused.
                        CloseFigure(false, allowEmpty: true);
                        double x = Number(), y = Number();
                        if (rel) { x += _cx; y += _cy; }
                        _cx = x; _cy = y;
                        OpenFigureHere();
                        _lastKind = ' ';
                        while (NextIsNumber())   // the extra pairs are line-tos
                        {
                            double lx = Number(), ly = Number();
                            if (rel) { lx += _cx; ly += _cy; }
                            _segs!.Add(new PathSeg(PathSegmentKind.Line, (float)lx, (float)ly));
                            _cx = lx; _cy = ly;
                        }
                        break;
                    }
                    case 'L':
                        Need();
                        do
                        {
                            double x = Number(), y = Number();
                            if (rel) { x += _cx; y += _cy; }
                            _segs!.Add(new PathSeg(PathSegmentKind.Line, (float)x, (float)y));
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        _lastKind = ' ';
                        break;
                    case 'H':
                        Need();
                        do
                        {
                            double x = Number();
                            if (rel) x += _cx;
                            _segs!.Add(new PathSeg(PathSegmentKind.Line, (float)x, (float)_cy));
                            _cx = x;
                        } while (NextIsNumber());
                        _lastKind = ' ';
                        break;
                    case 'V':
                        Need();
                        do
                        {
                            double y = Number();
                            if (rel) y += _cy;
                            _segs!.Add(new PathSeg(PathSegmentKind.Line, (float)_cx, (float)y));
                            _cy = y;
                        } while (NextIsNumber());
                        _lastKind = ' ';
                        break;
                    case 'C':
                        Need();
                        do
                        {
                            double x1 = Number(), y1 = Number(), x2 = Number(), y2 = Number(), x = Number(), y = Number();
                            if (rel) { x1 += _cx; y1 += _cy; x2 += _cx; y2 += _cy; x += _cx; y += _cy; }
                            _segs!.Add(new PathSeg(PathSegmentKind.Cubic, (float)x1, (float)y1, (float)x2, (float)y2, (float)x, (float)y));
                            _lastCtrlX = x2; _lastCtrlY = y2; _lastKind = 'C';
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        break;
                    case 'S':
                        Need();
                        do
                        {
                            double x2 = Number(), y2 = Number(), x = Number(), y = Number();
                            if (rel) { x2 += _cx; y2 += _cy; x += _cx; y += _cy; }
                            double x1 = _lastKind == 'C' ? 2 * _cx - _lastCtrlX : _cx;
                            double y1 = _lastKind == 'C' ? 2 * _cy - _lastCtrlY : _cy;
                            _segs!.Add(new PathSeg(PathSegmentKind.Cubic, (float)x1, (float)y1, (float)x2, (float)y2, (float)x, (float)y));
                            _lastCtrlX = x2; _lastCtrlY = y2; _lastKind = 'C';
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        break;
                    case 'Q':
                        Need();
                        do
                        {
                            double x1 = Number(), y1 = Number(), x = Number(), y = Number();
                            if (rel) { x1 += _cx; y1 += _cy; x += _cx; y += _cy; }
                            _segs!.Add(new PathSeg(PathSegmentKind.Quadratic, (float)x1, (float)y1, (float)x, (float)y));
                            _lastCtrlX = x1; _lastCtrlY = y1; _lastKind = 'Q';
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        break;
                    case 'T':
                        Need();
                        do
                        {
                            double x = Number(), y = Number();
                            if (rel) { x += _cx; y += _cy; }
                            double x1 = _lastKind == 'Q' ? 2 * _cx - _lastCtrlX : _cx;
                            double y1 = _lastKind == 'Q' ? 2 * _cy - _lastCtrlY : _cy;
                            _segs!.Add(new PathSeg(PathSegmentKind.Quadratic, (float)x1, (float)y1, (float)x, (float)y));
                            _lastCtrlX = x1; _lastCtrlY = y1; _lastKind = 'Q';
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        break;
                    case 'A':
                        Need();
                        do
                        {
                            double rx = Number(), ry = Number(), rot = Number();
                            bool large = Flag(), sweep = Flag();
                            double x = Number(), y = Number();
                            if (rel) { x += _cx; y += _cy; }
                            _segs!.Add(new PathSeg(PathSegmentKind.Arc, (float)x, (float)y, (float)rx, (float)ry, 0, 0, rot, large, sweep));
                            _cx = x; _cy = y;
                        } while (NextIsNumber());
                        _lastKind = ' ';
                        break;
                    case 'Z':
                        if (_segs == null) return null;   // Z with nothing open
                        CloseFigure(true);
                        _cx = _sx; _cy = _sy;
                        _lastKind = ' ';
                        break;
                    default:
                        return null;
                }
            }
            CloseFigure(false);
            if (_figures.Count == 0) return null;
            result.Figures = _figures.ToArray();
            return result;
        }
    }
}

/// <summary>Parses each path string ONCE and builds a fresh geometry from the parsed numbers on
/// every use. Generic over the geometry type so tools/IconProof can run this exact class with a
/// counting fake; in the app (Icons.Geo) it is a PathGeometry factory.
///
/// <para>A fresh geometry every time, never the same instance twice: a WinUI Geometry is parented
/// to the Path it is set on, and whether one may sit on two live Paths cannot be proved without a
/// screen, so nothing relies on it. A string the parser refuses, or a build that throws, takes
/// <c>viaXaml</c> (the old XamlReader route) from then on.</para></summary>
public sealed class PathGeometryCache<T> where T : class
{
    private readonly Func<PathGeometryData, T> _build;
    private readonly Func<string, T> _viaXaml;
    private readonly int _cap;
    private readonly Dictionary<string, PathGeometryData?> _parsed = new(StringComparer.Ordinal);
    private int _parses, _builds, _fallbacks;

    /// <summary>How many strings have been parsed (once per distinct string, until the cap).</summary>
    public int Parses => Volatile.Read(ref _parses);
    /// <summary>How many geometries were built from parsed numbers.</summary>
    public int Builds => Volatile.Read(ref _builds);
    /// <summary>How many calls went the old way (XamlReader).</summary>
    public int Fallbacks => Volatile.Read(ref _fallbacks);

    public PathGeometryCache(Func<PathGeometryData, T> build, Func<string, T> viaXaml, int cap = 4096)
    {
        _build = build;
        _viaXaml = viaXaml;
        _cap = cap;
    }

    public T Get(string data)
    {
        PathGeometryData? model;
        bool known;
        lock (_parsed) known = _parsed.TryGetValue(data, out model);
        if (!known)
        {
            model = PathGeometryData.TryParse(data);
            Interlocked.Increment(ref _parses);
            lock (_parsed) { if (_parsed.Count < _cap) _parsed[data] = model; }
        }
        if (model != null)
        {
            try
            {
                T geometry = _build(model);
                Interlocked.Increment(ref _builds);
                return geometry;
            }
            catch
            {
                // never again for this string: it takes the old route from now on
                lock (_parsed) _parsed[data] = null;
            }
        }
        Interlocked.Increment(ref _fallbacks);
        return _viaXaml(data);
    }
}
