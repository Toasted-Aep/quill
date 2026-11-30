using System.Numerics;
using Quill.Helpers;
using Windows.UI;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

Color FallbackColor = Color.FromArgb(255, 26, 26, 26);

// ---------------------------------------------------------------------------
// 1. ColorUtil.Parse & ColorUtil.ToHex: #RRGGBB round-trips
// ---------------------------------------------------------------------------
(string Hex, byte R, byte G, byte B)[] rgb6Cases =
{
    ("#000000", 0, 0, 0),
    ("#FFFFFF", 255, 255, 255),
    ("#FF0000", 255, 0, 0),
    ("#00FF00", 0, 255, 0),
    ("#0000FF", 0, 0, 255),
    ("#123456", 0x12, 0x34, 0x56),
    ("#abcdef", 0xAB, 0xCD, 0xEF),
    ("#FAF9F5", 0xFA, 0xF9, 0xF5),
    ("#1A1A1A", 26, 26, 26),
    ("#80C040", 0x80, 0xC0, 0x40),
};

foreach (var (hex, r, g, b) in rgb6Cases)
{
    Color parsed = ColorUtil.Parse(hex);
    Color expected = Color.FromArgb(255, r, g, b);
    string formatted = ColorUtil.ToHex(parsed);
    Check($"ColorUtil.Parse(\"{hex}\") == ({expected.A},{expected.R},{expected.G},{expected.B}) and ToHex round-trips to \"{hex.ToUpperInvariant()}\"",
          parsed == expected && formatted == hex.ToUpperInvariant(),
          $"parsed={parsed}, ToHex={formatted}");
}

// Bare 6-digit hex without '#'
Check("ColorUtil.Parse(\"FF8800\") without leading '#' parses to (255,255,136,0) and ToHex adds '#'",
      ColorUtil.Parse("FF8800") == Color.FromArgb(255, 255, 136, 0) &&
      ColorUtil.ToHex(ColorUtil.Parse("FF8800")) == "#FF8800");

// Full 18x18x18 grid round-trip (5,832 colours across 0..255)
int gridMismatches = 0;
for (int r = 0; r <= 255; r += 15)
    for (int g = 0; g <= 255; g += 15)
        for (int b = 0; b <= 255; b += 15)
        {
            var c = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
            string hex = ColorUtil.ToHex(c);
            Color back = ColorUtil.Parse(hex);
            if (back != c || hex.Length != 7 || hex[0] != '#') gridMismatches++;
        }
Check("ToHex -> Parse round-trip holds across 5,832 3D RGB grid colours",
      gridMismatches == 0,
      $"mismatches={gridMismatches}");

// ---------------------------------------------------------------------------
// 2. ColorUtil.Parse & ColorUtil.ToHex: #AARRGGBB
// ---------------------------------------------------------------------------
(string Hex, byte A, byte R, byte G, byte B)[] argb8Cases =
{
    ("#00000000", 0, 0, 0, 0),
    ("#80112233", 0x80, 0x11, 0x22, 0x33),
    ("#FFABCDEF", 0xFF, 0xAB, 0xCD, 0xEF),
    ("#40ff0080", 0x40, 0xFF, 0x00, 0x80),
    ("C0102030",  0xC0, 0x10, 0x20, 0x30),
};

foreach (var (hex, a, r, g, b) in argb8Cases)
{
    Color parsed = ColorUtil.Parse(hex);
    Color expected = Color.FromArgb(a, r, g, b);
    Check($"ColorUtil.Parse(\"{hex}\") parses 8-digit ARGB ({a},{r},{g},{b})",
          parsed == expected,
          $"parsed={parsed}");
}

// SUSPECT: ColorUtil.ToHex formats only #{R:X2}{G:X2}{B:X2} and drops c.A, so
// an #AARRGGBB colour with A != 255 loses its alpha on ToHex -> Parse round-trip.
Color translucent = ColorUtil.Parse("#80112233");
string translucentHex = ColorUtil.ToHex(translucent);
Color translucentRoundTrip = ColorUtil.Parse(translucentHex);
Check("SUSPECT: ColorUtil.ToHex drops alpha on #AARRGGBB (#80112233 -> #112233, A becomes 255 on re-parse)",
      translucent.A == 0x80 && translucentHex == "#112233" && translucentRoundTrip.A == 255,
      $"ToHex={translucentHex}, re-parsed A={translucentRoundTrip.A}");

// ---------------------------------------------------------------------------
// 3. #RGB shorthand, named colours, and bad inputs
// ---------------------------------------------------------------------------
// SUSPECT: 3-digit #RGB shorthand is not expanded by ColorUtil.Parse; Substring(4, 2)
// throws ArgumentOutOfRangeException, which is caught and returns fallback #1A1A1A.
string[] rgb3Inputs = { "#F0A", "#FFF", "#000", "#123", "abc" };
foreach (var s in rgb3Inputs)
{
    Color got = ColorUtil.Parse(s);
    Check($"SUSPECT: ColorUtil.Parse(\"{s}\") does not expand #RGB shorthand and returns fallback #1A1A1A",
          got == FallbackColor,
          $"got={got}");
}

// SUSPECT: Named colours are not recognised by ColorUtil.Parse and fall back to #1A1A1A.
// Note: a 6+ letter colour name whose first 6 letters were all in [A-Fa-f] would even parse as hex!
string[] namedInputs = { "red", "white", "black", "blue", "green", "transparent", "yellow" };
foreach (var name in namedInputs)
{
    Color got = ColorUtil.Parse(name);
    Check($"SUSPECT: ColorUtil.Parse(\"{name}\") does not resolve named colour and returns fallback #1A1A1A",
          got == FallbackColor,
          $"got={got}");
}

// Bad / malformed inputs fail cleanly without throwing
string?[] badInputs =
{
    null,
    "",
    "#",
    "###",
    "#1",
    "#12",
    "#1234",
    "#12345",
    "#GGGGGG",
    "#12345G",
    "#ZZZZZZ",
    "#112233GG",
    " #FF0000",
    "not-a-color",
};

foreach (var bad in badInputs)
{
    bool threw = false;
    Color got = default;
    try { got = ColorUtil.Parse(bad!); }
    catch { threw = true; }
    string label = bad == null ? "<null>" : $"\"{bad}\"";
    Check($"ColorUtil.Parse({label}) fails cleanly to fallback #1A1A1A without throwing",
          !threw && got == FallbackColor,
          threw ? "THREW" : $"got={got}");
}

// SUSPECT: ColorUtil.Parse only checks `if (hex.Length == 8)` and otherwise reads the first 6 chars
// without verifying `hex.Length == 6`. Any string of length >= 6 (and != 8) starting with 6 hex chars
// silently parses the first 6 chars and ignores trailing garbage; and TrimStart('#') strips multiple '#'s.
Color trailingJunk7 = ColorUtil.Parse("#FF0000Z");
Color trailingJunk11 = ColorUtil.Parse("#00FF00_junk");
Color multiHash = ColorUtil.Parse("###0000FF");
Color hexWord6 = ColorUtil.Parse("facade");
Check("SUSPECT: ColorUtil.Parse(\"#FF0000Z\") (length 7) and \"#00FF00_junk\" silently ignore trailing chars after first 6 hex digits",
      trailingJunk7 == Color.FromArgb(255, 255, 0, 0) &&
      trailingJunk11 == Color.FromArgb(255, 0, 255, 0),
      $"#FF0000Z->{trailingJunk7}, #00FF00_junk->{trailingJunk11}");
Check("SUSPECT: ColorUtil.Parse(\"###0000FF\") strips all leading '#' via TrimStart('#') and \"facade\" parses as #FACADE",
      multiHash == Color.FromArgb(255, 0, 0, 255) &&
      hexWord6 == Color.FromArgb(255, 0xFA, 0xCA, 0xDE),
      $"###0000FF->{multiHash}, facade->{hexWord6}");

// ---------------------------------------------------------------------------
// 4. ColorUtil.IsDark and contrast at their edges
// ---------------------------------------------------------------------------
// Formula: (c.R * 299 + c.G * 587 + c.B * 114) / 1000 < 100
Check("ColorUtil.IsDark(Black #000000) is true",
      ColorUtil.IsDark(Color.FromArgb(255, 0, 0, 0)));
Check("ColorUtil.IsDark(White #FFFFFF) is false",
      !ColorUtil.IsDark(Color.FromArgb(255, 255, 255, 255)));
Check("ColorUtil.IsDark(Fallback #1A1A1A) is true",
      ColorUtil.IsDark(FallbackColor));

// Exact neutral grey threshold: 99 -> 99000/1000 = 99 < 100 (true); 100 -> 100000/1000 = 100 < 100 (false)
Check("ColorUtil.IsDark(grey 99,99,99) is true (luma=99 < 100)",
      ColorUtil.IsDark(Color.FromArgb(255, 99, 99, 99)));
Check("ColorUtil.IsDark(grey 100,100,100) is false (luma=100, not < 100)",
      !ColorUtil.IsDark(Color.FromArgb(255, 100, 100, 100)));
Check("ColorUtil.IsDark(grey 101,101,101) is false (luma=101)",
      !ColorUtil.IsDark(Color.FromArgb(255, 101, 101, 101)));

// Exact integer numerator boundary: 99,999 / 1000 == 99 (dark) vs 100,000 / 1000 == 100 (not dark)
// Verify by finding an exact RGB triple for 99,999 and 100,000:
// 50 * 299 + 143 * 587 + 9 * 114 = 14950 + 83941 + 1026 = 99917
// Let's find exact 99999:
Color? exact99999 = null;
Color? exact100000 = Color.FromArgb(255, 100, 100, 100);
for (int r = 0; r <= 255 && exact99999 == null; r++)
    for (int g = 0; g <= 255 && exact99999 == null; g++)
        for (int b = 0; b <= 255 && exact99999 == null; b++)
            if (r * 299 + g * 587 + b * 114 == 99999)
                exact99999 = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);

Check("Exact numerator 99,999 exists in sRGB cube and ColorUtil.IsDark is true (99999 / 1000 == 99 < 100)",
      exact99999.HasValue && ColorUtil.IsDark(exact99999.Value),
      exact99999.HasValue ? $"color={exact99999.Value}" : "not found");
Check("Exact numerator 100,000 has ColorUtil.IsDark == false (100000 / 1000 == 100)",
      exact100000.HasValue && !ColorUtil.IsDark(exact100000.Value),
      $"color={exact100000}");

// Single-channel and two-channel extremes (BT.601 weights: R=299, G=587, B=114)
Check("ColorUtil.IsDark(Pure Red #FF0000) is true (255*299/1000 = 76 < 100)",
      ColorUtil.IsDark(Color.FromArgb(255, 255, 0, 0)));
Check("ColorUtil.IsDark(Pure Blue #0000FF) is true (255*114/1000 = 29 < 100)",
      ColorUtil.IsDark(Color.FromArgb(255, 0, 0, 255)));
Check("ColorUtil.IsDark(Pure Green #00FF00) is false (255*587/1000 = 149 >= 100)",
      !ColorUtil.IsDark(Color.FromArgb(255, 0, 255, 0)));
Check("ColorUtil.IsDark(Pure Magenta #FF00FF) is false ((76245+29070)/1000 = 105 >= 100)",
      !ColorUtil.IsDark(Color.FromArgb(255, 255, 0, 255)));
Check("ColorUtil.IsDark(Pure Yellow #FFFF00) is false (225 >= 100)",
      !ColorUtil.IsDark(Color.FromArgb(255, 255, 255, 0)));
Check("ColorUtil.IsDark(Pure Cyan #00FFFF) is false (178 >= 100)",
      !ColorUtil.IsDark(Color.FromArgb(255, 0, 255, 255)));

// Single-channel green threshold: G=170 -> 170*587 = 99790 (true); G=171 -> 171*587 = 100377 (false)
Check("Green-only threshold: (0,170,0) is dark (99790/1000=99) and (0,171,0) is light (100377/1000=100)",
      ColorUtil.IsDark(Color.FromArgb(255, 0, 170, 0)) &&
      !ColorUtil.IsDark(Color.FromArgb(255, 0, 171, 0)));

// SUSPECT: ColorUtil.IsDark ignores c.A (alpha) and uses a threshold of 100/255 (~39.2% luma)
// rather than 128/255 (~50%), so mid-grey #7F7F7F (127,127,127) is classified as NOT dark,
// and fully transparent black #00000000 is classified as dark.
Check("SUSPECT: ColorUtil.IsDark ignores alpha (transparent #00000000 is dark) and classifies mid-grey (100..127) as light",
      ColorUtil.IsDark(Color.FromArgb(0, 0, 0, 0)) &&
      !ColorUtil.IsDark(Color.FromArgb(255, 127, 127, 127)));

// ---------------------------------------------------------------------------
// 5. GeometryUtil.DistToSegment
// ---------------------------------------------------------------------------
var segA = new Vector2(0f, 0f);
var segB = new Vector2(10f, 0f);

Check("DistToSegment: point on segment midpoint (5, 0) has distance 0",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(5f, 0f), segA, segB)) < 1e-6f);
Check("DistToSegment: point on segment start (0, 0) has distance 0",
      MathF.Abs(GeometryUtil.DistToSegment(segA, segA, segB)) < 1e-6f);
Check("DistToSegment: point on segment end (10, 0) has distance 0",
      MathF.Abs(GeometryUtil.DistToSegment(segB, segA, segB)) < 1e-6f);
Check("DistToSegment: perpendicular projection inside segment (4, 3) has distance 3",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(4f, 3f), segA, segB) - 3f) < 1e-5f);
Check("DistToSegment: point before start (-3, 4) clamps to start endpoint (distance 5)",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(-3f, 4f), segA, segB) - 5f) < 1e-5f);
Check("DistToSegment: point past end (13, -4) clamps to end endpoint (distance 5)",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(13f, -4f), segA, segB) - 5f) < 1e-5f);
Check("DistToSegment: degenerate zero-length segment (a == b) returns Euclidean distance to a",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(3f, 4f), segA, segA) - 5f) < 1e-5f);
Check("DistToSegment: near-degenerate segment (|b - a|^2 < 1e-6) returns distance to a without NaN",
      MathF.Abs(GeometryUtil.DistToSegment(new Vector2(3f, 4f), segA, new Vector2(1e-4f, 1e-4f)) - 5f) < 1e-3f);

// ---------------------------------------------------------------------------
// 6. GeometryUtil.PointInPolygon: convex, concave, edge, vertex, degenerate
// ---------------------------------------------------------------------------
// 6a. Convex square (CCW and CW winding)
var square = new Vector2[]
{
    new(0f, 0f), new(10f, 0f), new(10f, 10f), new(0f, 10f)
};
var squareRev = square.Reverse().ToArray();

Check("PointInPolygon(square): centre (5, 5) is inside",
      GeometryUtil.PointInPolygon(new Vector2(5f, 5f), square));
Check("PointInPolygon(square reversed winding): centre (5, 5) is inside",
      GeometryUtil.PointInPolygon(new Vector2(5f, 5f), squareRev));
Check("PointInPolygon(square): near all 4 corners inside (0.1, 0.1), (9.9, 0.1), (9.9, 9.9), (0.1, 9.9)",
      GeometryUtil.PointInPolygon(new Vector2(0.1f, 0.1f), square) &&
      GeometryUtil.PointInPolygon(new Vector2(9.9f, 0.1f), square) &&
      GeometryUtil.PointInPolygon(new Vector2(9.9f, 9.9f), square) &&
      GeometryUtil.PointInPolygon(new Vector2(0.1f, 9.9f), square));
Check("PointInPolygon(square): outside points in all 8 directions are outside",
      !GeometryUtil.PointInPolygon(new Vector2(-1f, 5f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(11f, 5f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(5f, -1f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(5f, 11f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(-1f, -1f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(11f, -1f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(11f, 11f), square) &&
      !GeometryUtil.PointInPolygon(new Vector2(-1f, 11f), square));

// 6b. Convex triangle and regular hexagon
var triangle = new Vector2[] { new(0f, 0f), new(10f, 0f), new(5f, 10f) };
Check("PointInPolygon(triangle): centroid (5, 3) is inside and (1, 8), (9, 8), (5, -1) are outside",
      GeometryUtil.PointInPolygon(new Vector2(5f, 3f), triangle) &&
      !GeometryUtil.PointInPolygon(new Vector2(1f, 8f), triangle) &&
      !GeometryUtil.PointInPolygon(new Vector2(9f, 8f), triangle) &&
      !GeometryUtil.PointInPolygon(new Vector2(5f, -1f), triangle));

var hexagon = Enumerable.Range(0, 6)
    .Select(i =>
    {
        float ang = i * MathF.PI / 3f;
        return new Vector2(MathF.Cos(ang) * 10f, MathF.Sin(ang) * 10f);
    })
    .ToArray();
Check("PointInPolygon(regular hexagon): origin (0,0) and (5,5) are inside; (11,0) and (0,10) are outside",
      GeometryUtil.PointInPolygon(new Vector2(0f, 0f), hexagon) &&
      GeometryUtil.PointInPolygon(new Vector2(5f, 5f), hexagon) &&
      !GeometryUtil.PointInPolygon(new Vector2(11f, 0f), hexagon) &&
      !GeometryUtil.PointInPolygon(new Vector2(0f, 10f), hexagon));

// 6c. Concave polygons (L-shape, U-shape, 5-pointed star)
var lShape = new Vector2[]
{
    new(0f, 0f), new(10f, 0f), new(10f, 4f),
    new(4f, 4f), new(4f, 10f), new(0f, 10f)
};
Check("PointInPolygon(concave L-shape): both arms (2,2), (8,2), (2,8) are inside",
      GeometryUtil.PointInPolygon(new Vector2(2f, 2f), lShape) &&
      GeometryUtil.PointInPolygon(new Vector2(8f, 2f), lShape) &&
      GeometryUtil.PointInPolygon(new Vector2(2f, 8f), lShape));
Check("PointInPolygon(concave L-shape): concave notch (7,7) and (5,5) are outside",
      !GeometryUtil.PointInPolygon(new Vector2(7f, 7f), lShape) &&
      !GeometryUtil.PointInPolygon(new Vector2(5f, 5f), lShape));

var uShape = new Vector2[]
{
    new(0f, 0f), new(10f, 0f), new(10f, 10f), new(7f, 10f),
    new(7f, 3f), new(3f, 3f), new(3f, 10f), new(0f, 10f)
};
Check("PointInPolygon(concave U-shape): left arm (1.5, 7), base (5, 1.5), right arm (8.5, 7) are inside",
      GeometryUtil.PointInPolygon(new Vector2(1.5f, 7f), uShape) &&
      GeometryUtil.PointInPolygon(new Vector2(5f, 1.5f), uShape) &&
      GeometryUtil.PointInPolygon(new Vector2(8.5f, 7f), uShape));
Check("PointInPolygon(concave U-shape): cavity (5, 6) and (5, 9) are outside (ray crosses 4 vertical edges)",
      !GeometryUtil.PointInPolygon(new Vector2(5f, 6f), uShape) &&
      !GeometryUtil.PointInPolygon(new Vector2(5f, 9f), uShape));

var star = new Vector2[10];
for (int i = 0; i < 10; i++)
{
    float r = (i % 2 == 0) ? 10f : 4f;
    float a = -MathF.PI / 2f + i * MathF.PI / 5f;
    star[i] = new Vector2(MathF.Cos(a) * r, MathF.Sin(a) * r);
}
Check("PointInPolygon(concave 5-point star): centre (0,0) and top spike (0,-8) are inside; outer bay (0,7) is outside",
      GeometryUtil.PointInPolygon(new Vector2(0f, 0f), star) &&
      GeometryUtil.PointInPolygon(new Vector2(0f, -8f), star) &&
      !GeometryUtil.PointInPolygon(new Vector2(0f, 7f), star));

// 6d. Edge and vertex cases on [0,10]x[0,10]
// SUSPECT: Half-open ray casting (`(poly[i].Y > p.Y) != (poly[j].Y > p.Y)` and `p.X < x_int`)
// treats top/left edges and vertex (0,0) as inside, but bottom/right edges and the other 3 vertices as outside.
bool topEdge = GeometryUtil.PointInPolygon(new Vector2(5f, 0f), square);
bool leftEdge = GeometryUtil.PointInPolygon(new Vector2(0f, 5f), square);
bool bottomEdge = GeometryUtil.PointInPolygon(new Vector2(5f, 10f), square);
bool rightEdge = GeometryUtil.PointInPolygon(new Vector2(10f, 5f), square);
Check("SUSPECT: PointInPolygon edge asymmetry on [0,10]^2 — top (5,0) & left (0,5) are true, bottom (5,10) & right (10,5) are false",
      topEdge && leftEdge && !bottomEdge && !rightEdge,
      $"top={topEdge}, left={leftEdge}, bottom={bottomEdge}, right={rightEdge}");

bool v00 = GeometryUtil.PointInPolygon(new Vector2(0f, 0f), square);
bool v10_0 = GeometryUtil.PointInPolygon(new Vector2(10f, 0f), square);
bool v10_10 = GeometryUtil.PointInPolygon(new Vector2(10f, 10f), square);
bool v0_10 = GeometryUtil.PointInPolygon(new Vector2(0f, 10f), square);
Check("SUSPECT: PointInPolygon vertex asymmetry on [0,10]^2 — vertex (0,0) is true while (10,0), (10,10), (0,10) are false",
      v00 && !v10_0 && !v10_10 && !v0_10,
      $"v(0,0)={v00}, v(10,0)={v10_0}, v(10,10)={v10_10}, v(0,10)={v0_10}");

// 6e. Degenerate polygons (0, 1, 2 vertices)
Check("PointInPolygon(empty polygon) returns false",
      !GeometryUtil.PointInPolygon(new Vector2(0f, 0f), Array.Empty<Vector2>()));
Check("PointInPolygon(1-vertex polygon) returns false",
      !GeometryUtil.PointInPolygon(new Vector2(5f, 5f), new Vector2[] { new(5f, 5f) }));
Check("PointInPolygon(2-vertex segment) returns false for off-segment points",
      !GeometryUtil.PointInPolygon(new Vector2(5f, 6f), new Vector2[] { new(0f, 0f), new(10f, 10f) }));

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
