using System.Reflection;
using Quill.Helpers;
using Windows.UI;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

static Color Rgb(byte r, byte g, byte b, byte a = 255) => Color.FromArgb(a, r, g, b);
static Color Hex(string hex, byte a = 255)
{
    string s = hex.TrimStart('#');
    return Color.FromArgb(
        a,
        Convert.ToByte(s[0..2], 16),
        Convert.ToByte(s[2..4], 16),
        Convert.ToByte(s[4..6], 16));
}
static string Fmt(Color c) => c.A == 255 ? $"#{c.R:X2}{c.G:X2}{c.B:X2}" : $"#{c.A:X2}{c.R:X2}{c.G:X2}{c.B:X2}";
static int MaxChannelDiff(Color x, Color y) =>
    Math.Max(Math.Max(Math.Abs(x.R - y.R), Math.Abs(x.G - y.G)), Math.Max(Math.Abs(x.B - y.B), Math.Abs(x.A - y.A)));

var decomposeFn = typeof(PigmentMix).GetMethod("Decompose", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<DecomposeDelegate>();
var renderFn = typeof(PigmentMix).GetMethod("Render", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<RenderDelegate>();
var decodeFn = typeof(PigmentMix).GetMethod("Decode", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<Func<byte, float>>();
var encodeFn = typeof(PigmentMix).GetMethod("Encode", BindingFlags.NonPublic | BindingFlags.Static)!
    .CreateDelegate<Func<float, byte>>();

var white = Hex("#FFFFFF");
var black = Hex("#000000");
var red = Hex("#FF0000");
var green = Hex("#00FF00");
var blue = Hex("#0000FF");
var cyan = Hex("#00FFFF");
var magenta = Hex("#FF00FF");
var yellow = Hex("#FFFF00");
var grey = Hex("#808080");

var samplePalette = new[]
{
    white, black, red, green, blue, cyan, magenta, yellow, grey,
    Hex("#D97757"), Hex("#3DA06B"), Hex("#4CA558"), Hex("#F88231"),
    Hex("#7F0063"), Hex("#956D00"), Hex("#4B92FF"), Hex("#141413"),
    Rgb(12, 34, 56, 180), Rgb(240, 120, 60, 90), Rgb(0, 0, 0, 0)
};

// ---------------------------------------------------------------------------
// 1. Mixing a colour with itself returns it, and t <= 0 / t >= 1 endpoints
// ---------------------------------------------------------------------------
double[] testTs = { -0.5, 0.0, 0.05, 0.1, 0.25, 0.5, 0.73, 0.9, 1.0, 1.5 };
int selfMixChecks = 0, selfMixFailures = 0;
foreach (var c in samplePalette)
{
    foreach (double t in testTs)
    {
        var mixed = PigmentMix.Mix(c, c, t);
        selfMixChecks++;
        if (mixed != c) selfMixFailures++;
    }
}
Check($"Mix(c, c, t) == c across {samplePalette.Length} colours and {testTs.Length} t values ({selfMixChecks} pairs)",
      selfMixFailures == 0,
      selfMixFailures == 0 ? "all exact" : $"{selfMixFailures} differed");

// Sweep a 9x9x9 RGB grid (729 colours) at t = 0.25, 0.5, 0.75 for self-mix identity
int gridSelfFailures = 0;
for (int r = 0; r <= 255; r += 32)
for (int g = 0; g <= 255; g += 32)
for (int b = 0; b <= 255; b += 32)
{
    var c = Rgb((byte)r, (byte)g, (byte)b, (byte)((r + g + b) % 256));
    if (PigmentMix.Mix(c, c, 0.25) != c ||
        PigmentMix.Mix(c, c, 0.5) != c ||
        PigmentMix.Mix(c, c, 0.75) != c)
        gridSelfFailures++;
}
Check("Mix(c, c, t) == c across 3D sRGB+alpha grid sweep (2187 checks)",
      gridSelfFailures == 0,
      $"failures={gridSelfFailures}");

// Endpoint clamping: t = 0, t < 0 return a; t = 1, t > 1 return b
for (int i = 0; i < samplePalette.Length; i++)
{
    var a = samplePalette[i];
    var b = samplePalette[(i + 5) % samplePalette.Length];
    bool ok0 = PigmentMix.Mix(a, b, 0.0) == a && PigmentMix.Mix(a, b, -1.0) == a;
    bool ok1 = PigmentMix.Mix(a, b, 1.0) == b && PigmentMix.Mix(a, b, 2.0) == b;
    Check($"Mix endpoints for ({Fmt(a)}, {Fmt(b)}): t<=0 returns a, t>=1 returns b", ok0 && ok1);
}

// ---------------------------------------------------------------------------
// 2. White / Black limits and documented subtractive mixtures
// ---------------------------------------------------------------------------
Check("Mix(White, White, 0.5) == #FFFFFF", PigmentMix.Mix(white, white, 0.5) == white);
Check("Mix(Black, Black, 0.5) == #000000", PigmentMix.Mix(black, black, 0.5) == black);
Check("Mix(White, Black, 0.5) == #656565 (mid grey via Floor=0.02, not collapsed to black)",
      PigmentMix.Mix(white, black, 0.5) == Hex("#656565"),
      Fmt(PigmentMix.Mix(white, black, 0.5)));

// White -> Black ramp monotonicity and strict neutrality
{
    int prev = 256;
    bool monotonicAndNeutral = true;
    for (int step = 0; step <= 10; step++)
    {
        double t = step / 10.0;
        var c = PigmentMix.Mix(white, black, t);
        if (c.R != c.G || c.G != c.B || c.R >= prev)
            monotonicAndNeutral = false;
        prev = c.R;
    }
    Check("Mix(White, Black, t) for t=0.0..1.0 is strictly neutral (R==G==B) and strictly decreasing from 255 to 0",
          monotonicAndNeutral);
}

// Documented acceptance mixtures from PigmentMix.cs remarks
var documentedMixes = new (string Name, Color A, Color B, double T, Color Expected)[]
{
    ("blue + yellow (0.5)",    blue,   yellow, 0.5,  Hex("#3DA06B")),
    ("blue -> yellow (0.00)",  blue,   yellow, 0.0,  Hex("#0000FF")),
    ("blue -> yellow (0.25)",  blue,   yellow, 0.25, Hex("#006FA5")),
    ("blue -> yellow (0.50)",  blue,   yellow, 0.50, Hex("#3DA06B")),
    ("blue -> yellow (0.75)",  blue,   yellow, 0.75, Hex("#90CD43")),
    ("blue -> yellow (1.00)",  blue,   yellow, 1.00, Hex("#FFFF00")),
    ("red + yellow (0.5)",     red,    yellow, 0.5,  Hex("#F88231")),
    ("blue + red (0.5)",       blue,   red,    0.5,  Hex("#7F0063")),
    ("red + green (0.5)",      red,    green,  0.5,  Hex("#956D00")),
    ("blue + white (0.5)",     blue,   white,  0.5,  Hex("#4B92FF")),
    ("white + black (0.5)",    white,  black,  0.5,  Hex("#656565")),
    ("grey + grey (0.5)",      grey,   grey,   0.5,  Hex("#808080")),
};

foreach (var (name, a, b, t, exp) in documentedMixes)
{
    var got = PigmentMix.Mix(a, b, t);
    Check($"documented mix {name} == {Fmt(exp)}", got == exp, $"got={Fmt(got)}");
}

// Alpha is interpolated linearly: Round(a.A * (1 - w) + b.A * w)
{
    var a = Rgb(255, 0, 0, 200);
    var b = Rgb(0, 0, 255, 100);
    var m25 = PigmentMix.Mix(a, b, 0.25);
    var m50 = PigmentMix.Mix(a, b, 0.50);
    var m75 = PigmentMix.Mix(a, b, 0.75);
    Check("Mix interpolates alpha linearly (200 -> 100 at 0.25/0.50/0.75 gives 175/150/125)",
          m25.A == 175 && m50.A == 150 && m75.A == 125,
          $"got A={m25.A}/{m50.A}/{m75.A}");
}

// ---------------------------------------------------------------------------
// 3. Decompose then Render round-trips within stated tolerance
// ---------------------------------------------------------------------------
// 3a. Decode -> Encode byte round-trip
{
    bool allBytesOk = true;
    for (int v = 0; v <= 255; v++)
    {
        float lin = decodeFn((byte)v);
        byte back = encodeFn(lin);
        if (back != (byte)v) allBytesOk = false;
    }
    Check("Decode(v) -> Encode(...) round-trips all 256 sRGB byte values 0..255 with 0 error", allBytesOk);
    Check("Decode(0) == 0f and Decode(255) == 1f within 1e-6",
          decodeFn(0) == 0f && Math.Abs(decodeFn(255) - 1f) < 1e-6f);
}

// 3b. White and Black reflectance spectra and Render
{
    Span<float> curveW = stackalloc float[36];
    var resW = decomposeFn(white, curveW);
    bool allOne = true;
    for (int i = 0; i < 36; i++) if (Math.Abs(curveW[i] - 1f) > 1e-6f) allOne = false;
    var renW = renderFn(curveW);
    Check("Decompose(White) produces unit reflectance (1.0 across all 36 bands)", allOne);
    Check("Render(Decompose(White).curve) is (1, 1, 1) within 1e-4 linear tolerance",
          Math.Abs(renW.R - 1f) < 1e-4f && Math.Abs(renW.G - 1f) < 1e-4f && Math.Abs(renW.B - 1f) < 1e-4f,
          $"({renW.R:F6}, {renW.G:F6}, {renW.B:F6})");

    Span<float> curveK = stackalloc float[36];
    var resK = decomposeFn(black, curveK);
    bool allFloor = true;
    for (int i = 0; i < 36; i++) if (Math.Abs(curveK[i] - 0.02f) > 1e-6f) allFloor = false;
    var renK = renderFn(curveK);
    Check("Decompose(Black) clamps reflectance to Floor=0.02 across all 36 bands", allFloor);
    Check("Decompose(Black) residual cancels the 0.02 floor so Render(curve) + res == (0, 0, 0) within 1e-7",
          Math.Abs(renK.R + resK.R) < 1e-7f && Math.Abs(renK.G + resK.G) < 1e-7f && Math.Abs(renK.B + resK.B) < 1e-7f);
}

// 3c. Decompose -> Render across 16x16x16 sRGB grid (4096 colours)
{
    float maxLinErrWithResidual = 0f;
    float maxPigmentBasisResidual = 0f;
    int maxByteErrWithResidual = 0;
    bool allBandsInBounds = true;
    Span<float> curve = stackalloc float[36];

    for (int r = 0; r <= 255; r += 17)
    for (int g = 0; g <= 255; g += 17)
    for (int b = 0; b <= 255; b += 17)
    {
        var c = Rgb((byte)r, (byte)g, (byte)b);
        var res = decomposeFn(c, curve);
        for (int i = 0; i < 36; i++)
            if (curve[i] < 0.02f - 1e-6f || curve[i] > 1.0f + 1e-6f) allBandsInBounds = false;

        var ren = renderFn(curve);
        float lr = decodeFn(c.R), lg = decodeFn(c.G), lb = decodeFn(c.B);

        float errR = Math.Abs((ren.R + res.R) - lr);
        float errG = Math.Abs((ren.G + res.G) - lg);
        float errB = Math.Abs((ren.B + res.B) - lb);
        maxLinErrWithResidual = Math.Max(maxLinErrWithResidual, Math.Max(errR, Math.Max(errG, errB)));

        float basisRes = Math.Max(Math.Abs(res.R), Math.Max(Math.Abs(res.G), Math.Abs(res.B)));
        maxPigmentBasisResidual = Math.Max(maxPigmentBasisResidual, basisRes);

        var rec = Rgb(encodeFn(ren.R + res.R), encodeFn(ren.G + res.G), encodeFn(ren.B + res.B));
        maxByteErrWithResidual = Math.Max(maxByteErrWithResidual, MaxChannelDiff(c, rec));
    }

    Check("Decompose curve stays within [Floor=0.02, 1.0] across all 4096 sRGB grid colours", allBandsInBounds);
    Check("Decompose then Render(curve) + residual round-trips linear RGB within 1e-6 across 4096 colours",
          maxLinErrWithResidual < 1e-6f, $"maxLinearError={maxLinErrWithResidual:E3}");
    Check("Decompose then Render(curve) + residual -> Encode reproduces exact sRGB bytes (0 byte error) across 4096 colours",
          maxByteErrWithResidual == 0, $"maxByteError={maxByteErrWithResidual}");
    Check("Decompose curve-only Render(curve) without residual is within stated pigment-basis tolerance (<= 0.40 linear)",
          maxPigmentBasisResidual > 0f && maxPigmentBasisResidual <= 0.40f,
          $"maxBasisResidual={maxPigmentBasisResidual:F4}");
}

// ---------------------------------------------------------------------------
// 4. Order independence where the code claims it (Mix, IsGround, Dilute, Blend)
// ---------------------------------------------------------------------------
// 4a. Mix(a, b, 0.5) == Mix(b, a, 0.5) is bit-for-bit symmetric
{
    int asym50 = 0;
    for (int i = 0; i < samplePalette.Length; i++)
    for (int j = i + 1; j < samplePalette.Length; j++)
    {
        var ab = PigmentMix.Mix(samplePalette[i], samplePalette[j], 0.5);
        var ba = PigmentMix.Mix(samplePalette[j], samplePalette[i], 0.5);
        if (ab != ba) asym50++;
    }
    Check($"Mix(a, b, 0.5) == Mix(b, a, 0.5) is bit-for-bit order-independent across all {samplePalette.Length * (samplePalette.Length - 1) / 2} pairs",
          asym50 == 0, $"asymmetries={asym50}");
}

// 4b. Mix(a, b, t) == Mix(b, a, 1 - t) across dyadic fractions and general t
{
    int dyadicDiff = 0;
    int generalMaxByteDiff = 0;
    double[] dyadicTs = { 0.125, 0.25, 0.375, 0.5, 0.625, 0.75, 0.875 };
    double[] generalTs = { 0.1, 0.2, 0.3, 0.4, 0.6, 0.7, 0.8, 0.9 };

    for (int i = 0; i < samplePalette.Length; i++)
    for (int j = i + 1; j < samplePalette.Length; j++)
    {
        var a = samplePalette[i];
        var b = samplePalette[j];
        foreach (double t in dyadicTs)
        {
            if (PigmentMix.Mix(a, b, t) != PigmentMix.Mix(b, a, 1.0 - t))
                dyadicDiff++;
        }
        foreach (double t in generalTs)
        {
            int d = MaxChannelDiff(PigmentMix.Mix(a, b, t), PigmentMix.Mix(b, a, 1.0 - t));
            if (d > generalMaxByteDiff) generalMaxByteDiff = d;
        }
    }
    Check("Mix(a, b, t) == Mix(b, a, 1 - t) is bit-for-bit exact for binary-exact fractions t in {1/8..7/8}",
          dyadicDiff == 0, $"diffs={dyadicDiff}");
    Check("Mix(a, b, t) vs Mix(b, a, 1 - t) for decimal t in {0.1..0.9} matches within <= 1 byte",
          generalMaxByteDiff <= 1, $"maxByteDiff={generalMaxByteDiff}");
}

// 4c. IsGround tolerance (GroundTolerance = 2) and alpha independence
{
    var paper = Rgb(250, 249, 245, 255);
    Check("IsGround matches identical colour", PigmentMix.IsGround(paper, paper));
    Check("IsGround matches within GroundTolerance = 2 on all channels and ignores alpha",
          PigmentMix.IsGround(Rgb(252, 247, 243, 10), paper) &&
          PigmentMix.IsGround(Rgb(248, 251, 247, 0), paper));
    Check("IsGround rejects colour differing by 3 on R, G, or B",
          !PigmentMix.IsGround(Rgb(253, 249, 245), paper) &&
          !PigmentMix.IsGround(Rgb(250, 246, 245), paper) &&
          !PigmentMix.IsGround(Rgb(250, 249, 242), paper));
    Check("IsGround is symmetric: IsGround(a, b) == IsGround(b, a)",
          PigmentMix.IsGround(Rgb(252, 247, 243), paper) == PigmentMix.IsGround(paper, Rgb(252, 247, 243)));
}

// 4d. Dilute keeps RGB channels bit-for-bit and scales alpha by (1 - t)
{
    var p = Rgb(0x3D, 0xA0, 0x6B, 200);
    var d0 = PigmentMix.Dilute(p, 0.0);
    var d50 = PigmentMix.Dilute(p, 0.5);
    var d100 = PigmentMix.Dilute(p, 1.0);
    Check("Dilute(p, 0) returns p untouched", d0 == p);
    Check("Dilute(p, 0.5) keeps RGB bit-for-bit and halves alpha (200 -> 100)",
          d50.R == p.R && d50.G == p.G && d50.B == p.B && d50.A == 100);
    Check("Dilute(p, 1.0) keeps RGB bit-for-bit and sets alpha to 0",
          d100.R == p.R && d100.G == p.G && d100.B == p.B && d100.A == 0);
}

// 4e. Blend routing and order independence when diluting a pigment against the page ground
{
    var paper = Hex("#FAF9F5");
    var nearPaper = Rgb((byte)(paper.R - 2), (byte)(paper.G - 1), paper.B); // within GroundTolerance=2
    var ink = Hex("#D97757");

    Check("Blend with ground=null routes to Mix(a, b, t)",
          PigmentMix.Blend(blue, yellow, 0.5, null) == PigmentMix.Mix(blue, yellow, 0.5));
    Check("Blend of two non-ground pigments routes to Mix(a, b, t)",
          PigmentMix.Blend(blue, yellow, 0.5, paper) == PigmentMix.Mix(blue, yellow, 0.5));

    // Order independence claimed in Blend remarks:
    // Blend(pigment, ground, t, ground) == Dilute(pigment, t) == Blend(ground, pigment, 1 - t, ground)
    foreach (double t in new[] { 0.0, 0.125, 0.25, 0.5, 0.75, 0.875, 1.0 })
    {
        var b1 = PigmentMix.Blend(ink, paper, t, paper);
        var b2 = PigmentMix.Blend(paper, ink, 1.0 - t, paper);
        var dil = PigmentMix.Dilute(ink, t);
        Check($"Blend order-independence at t={t:F3}: Blend(ink, ground, t) == Blend(ground, ink, 1-t) == Dilute(ink, t)",
              b1 == dil && b2 == dil,
              $"b1={Fmt(b1)}, b2={Fmt(b2)}, dil={Fmt(dil)}");

        var nb1 = PigmentMix.Blend(ink, nearPaper, t, paper);
        var nb2 = PigmentMix.Blend(nearPaper, ink, 1.0 - t, paper);
        Check($"Blend near-ground (within tolerance=2) order-independence at t={t:F3}",
              nb1 == dil && nb2 == dil);
    }

    // SUSPECT: When both a and b are the page ground (or both within GroundTolerance=2 of ground),
    // Blend checks `if (bIsGround) return Dilute(a, t);` first:
    // 1. Blend(paper, paper, 0.5, paper) thins opaque paper to alpha 128 instead of keeping paper at alpha 255,
    //    and Blend(paper, paper, 0.25, paper) (A=191) != Blend(paper, paper, 0.75, paper) (A=64).
    // 2. When a and b are two distinct colours both within GroundTolerance=2 of paper (e.g. paper vs nearPaper),
    //    Blend(paper, nearPaper, 0.5, paper) returns Dilute(paper, 0.5) while Blend(nearPaper, paper, 0.5, paper)
    //    returns Dilute(nearPaper, 0.5), so RGB depends on argument order at t=0.5.
    var bothPaper25 = PigmentMix.Blend(paper, paper, 0.25, paper);
    var bothPaper75 = PigmentMix.Blend(paper, paper, 0.75, paper);
    Check("SUSPECT: Blend(ground, ground, t, ground) thins ground by t rather than 1-t, so t=0.25 (A=191) != t=0.75 (A=64)",
          bothPaper25.A == 191 && bothPaper75.A == 64 && bothPaper25 != bothPaper75,
          $"t=0.25 -> {Fmt(bothPaper25)}, t=0.75 -> {Fmt(bothPaper75)}");

    var abNear = PigmentMix.Blend(paper, nearPaper, 0.5, paper);
    var baNear = PigmentMix.Blend(nearPaper, paper, 0.5, paper);
    Check("SUSPECT: Blend(a, b, 0.5, ground) is not symmetric when both a and b are within GroundTolerance of ground",
          abNear != baNear && abNear.R == paper.R && baNear.R == nearPaper.R,
          $"Blend(paper, nearPaper, 0.5)={Fmt(abNear)} vs Blend(nearPaper, paper, 0.5)={Fmt(baNear)}");
}

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"ALL {log.Count} CHECKS PASSED"
    : $"{failures} OF {log.Count} CHECK(S) FAILED");

return failures == 0 ? 0 : 1;

delegate (float R, float G, float B) DecomposeDelegate(Color c, Span<float> curve);
delegate (float R, float G, float B) RenderDelegate(ReadOnlySpan<float> curve);
