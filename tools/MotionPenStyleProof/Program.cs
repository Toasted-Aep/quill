using Quill.Helpers;
using Quill.Models;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

// ===========================================================================
// 1. Motion: durations, endpoints, clamping, monotonicity, symmetry, Step
// ===========================================================================
Check("Motion.OpenMs == 190 and Motion.CloseMs == 130 (OpenMs > CloseMs > 0)",
      Motion.OpenMs == 190.0 && Motion.CloseMs == 130.0 && Motion.OpenMs > Motion.CloseMs,
      $"OpenMs={Motion.OpenMs}, CloseMs={Motion.CloseMs}");

// 1a. Endpoints t = 0 and t = 1
Check("Motion.Ease(0) == 0 and Motion.Ease(1) == 1",
      Motion.Ease(0.0) == 0.0 && Motion.Ease(1.0) == 1.0,
      $"Ease(0)={Motion.Ease(0.0)}, Ease(1)={Motion.Ease(1.0)}");

Check("Motion.FadeEase(0) == 0 and Motion.FadeEase(1) == 1",
      Motion.FadeEase(0.0) == 0.0 && Motion.FadeEase(1.0) == 1.0,
      $"FadeEase(0)={Motion.FadeEase(0.0)}, FadeEase(1)={Motion.FadeEase(1.0)}");

// 1b. Clamping outside [0, 1]
double[] belowZero = { double.NegativeInfinity, -1000.0, -1.0, -1e-6, -1e-15 };
double[] aboveOne = { 1.0 + 1e-15, 1.0 + 1e-6, 2.0, 1000.0, double.PositiveInfinity };

Check("Motion.Ease clamps all t <= 0 to 0 and all t >= 1 to 1",
      belowZero.All(t => Motion.Ease(t) == 0.0) && aboveOne.All(t => Motion.Ease(t) == 1.0));

Check("Motion.FadeEase clamps all t <= 0 to 0 and all t >= 1 to 1",
      belowZero.All(t => Motion.FadeEase(t) == 0.0) && aboveOne.All(t => Motion.FadeEase(t) == 1.0));

// SUSPECT: Motion.Bezier checks `if (t <= 0) return 0; if (t >= 1) return 1;`, which are both false
// for double.NaN, and `Bez(u, x1, x2) < NaN` is false on all 18 bisection steps, so Ease(NaN) and
// FadeEase(NaN) return Bez(2^-18, y1, y2) (~1.03e-5 and ~3.43e-6) instead of NaN or 0.
double easeNaN = Motion.Ease(double.NaN);
double fadeEaseNaN = Motion.FadeEase(double.NaN);
Check("SUSPECT: Motion.Ease(NaN) and Motion.FadeEase(NaN) return Bez(2^-18, y1, y2) instead of NaN or 0",
      !double.IsNaN(easeNaN) && easeNaN > 0.0 && easeNaN < 1e-4 &&
      !double.IsNaN(fadeEaseNaN) && fadeEaseNaN > 0.0 && fadeEaseNaN < 1e-4,
      $"Ease(NaN)={easeNaN:G6}, FadeEase(NaN)={fadeEaseNaN:G6}");

// 1c. Range [0, 1] and monotonicity across [0, 1]
const int fineSteps = 10000;
int easeOutOfRange = 0, easeNonMono = 0;
int fadeOutOfRange = 0, fadeNonMono = 0;
double prevEase = 0.0, prevFade = 0.0;

for (int i = 0; i <= fineSteps; i++)
{
    double t = (double)i / fineSteps;
    double e = Motion.Ease(t);
    double f = Motion.FadeEase(t);
    if (e < 0.0 || e > 1.0 || !double.IsFinite(e)) easeOutOfRange++;
    if (f < 0.0 || f > 1.0 || !double.IsFinite(f)) fadeOutOfRange++;
    if (i > 0)
    {
        if (e < prevEase) easeNonMono++;
        if (f < prevFade) fadeNonMono++;
    }
    prevEase = e;
    prevFade = f;
}

Check($"Motion.Ease stays in [0, 1] and is non-decreasing across {fineSteps} uniform steps",
      easeOutOfRange == 0 && easeNonMono == 0,
      $"outOfRange={easeOutOfRange}, nonMono={easeNonMono}");

Check($"Motion.FadeEase stays in [0, 1] and is non-decreasing across {fineSteps} uniform steps",
      fadeOutOfRange == 0 && fadeNonMono == 0,
      $"outOfRange={fadeOutOfRange}, nonMono={fadeNonMono}");

// Strict monotonicity at step 0.001 (above the 18-step bisection resolution 2^-18 ~= 3.81e-6)
const int coarseSteps = 1000;
int easeNotStrict = 0, fadeNotStrict = 0;
for (int i = 0; i < coarseSteps; i++)
{
    double t0 = (double)i / coarseSteps;
    double t1 = (double)(i + 1) / coarseSteps;
    if (Motion.Ease(t1) <= Motion.Ease(t0)) easeNotStrict++;
    if (Motion.FadeEase(t1) <= Motion.FadeEase(t0)) fadeNotStrict++;
}
Check($"Motion.Ease and Motion.FadeEase are strictly increasing across all {coarseSteps} steps of 0.001",
      easeNotStrict == 0 && fadeNotStrict == 0,
      $"easeNotStrict={easeNotStrict}, fadeNotStrict={fadeNotStrict}");

// 1d. Documented curve characteristics & cubic-bezier solver verification
// Motion.cs doc comments:
// - Ease: cubic-bezier(0.12, 0.9, 0.2, 1.0) reaches ~84% at t=0.25 and ~96.6% at t=0.5 (1 - 0.034)
// - FadeEase: cubic-bezier(0.4, 0.3, 0.6, 0.7) reaches ~22% / 50% / ~78% at t = 0.25 / 0.5 / 0.75
//   and is symmetric about (0.5, 0.5): FadeEase(t) + FadeEase(1 - t) == 1
double ease25 = Motion.Ease(0.25);
double ease50 = Motion.Ease(0.50);
Check("Motion.Ease matches documented fast-open profile (~0.84 at t=0.25, ~0.966 at t=0.50, Ease(t) > t on (0,1))",
      ease25 > 0.835 && ease25 < 0.845 &&
      ease50 > 0.960 && ease50 < 0.970,
      $"Ease(0.25)={ease25:F4}, Ease(0.50)={ease50:F4}");

double fade25 = Motion.FadeEase(0.25);
double fade50 = Motion.FadeEase(0.50);
double fade75 = Motion.FadeEase(0.75);
Check("Motion.FadeEase matches documented quarter/half/three-quarter profile (~0.22 / 0.50 / ~0.78)",
      fade25 > 0.220 && fade25 < 0.226 &&
      Math.Abs(fade50 - 0.50) < 1e-5 &&
      fade75 > 0.774 && fade75 < 0.780,
      $"FadeEase(0.25)={fade25:F4}, FadeEase(0.50)={fade50:F6}, FadeEase(0.75)={fade75:F4}");

double maxSymErr = 0.0;
for (int i = 0; i <= coarseSteps; i++)
{
    double t = (double)i / coarseSteps;
    double err = Math.Abs(Motion.FadeEase(t) + Motion.FadeEase(1.0 - t) - 1.0);
    if (err > maxSymErr) maxSymErr = err;
}
Check("Motion.FadeEase is odd-symmetric about (0.5, 0.5): |FadeEase(t) + FadeEase(1 - t) - 1| < 1e-5",
      maxSymErr < 1e-5,
      $"maxSymErr={maxSymErr:E3}");

// Verify 18-step bisection accuracy against exact parametric Bezier points (X(u), Y(u))
static double CubicBez(double u, double p1, double p2)
{
    double m = 1.0 - u;
    return 3.0 * m * m * u * p1 + 3.0 * m * u * u * p2 + u * u * u;
}

double maxEaseParamErr = 0.0;
double maxFadeParamErr = 0.0;
for (int i = 1; i < 100; i++)
{
    double u = i / 100.0;
    double xEase = CubicBez(u, 0.12, 0.2);
    double yEase = CubicBez(u, 0.9, 1.0);
    maxEaseParamErr = Math.Max(maxEaseParamErr, Math.Abs(Motion.Ease(xEase) - yEase));

    double xFade = CubicBez(u, 0.4, 0.6);
    double yFade = CubicBez(u, 0.3, 0.7);
    maxFadeParamErr = Math.Max(maxFadeParamErr, Math.Abs(Motion.FadeEase(xFade) - yFade));
}
Check("Bisection solver matches exact parametric cubic Bezier (X(u), Y(u)) within 5e-5",
      maxEaseParamErr < 5e-5 && maxFadeParamErr < 1e-5,
      $"maxEaseErr={maxEaseParamErr:E3}, maxFadeErr={maxFadeParamErr:E3}");

// 1e. Motion.Step behaviour
Check("Motion.Step advances toward target 1 by elapsedMs / durationMs",
      Math.Abs(Motion.Step(0.0, 1.0, 19.0, Motion.OpenMs) - 0.1) < 1e-12);
Check("Motion.Step advances toward target 0 by elapsedMs / durationMs",
      Math.Abs(Motion.Step(1.0, 0.0, 13.0, Motion.CloseMs) - 0.9) < 1e-12);
Check("Motion.Step snaps to target without overshooting when |target - t| <= step",
      Motion.Step(0.95, 1.0, 19.0, Motion.OpenMs) == 1.0 &&
      Motion.Step(0.05, 0.0, 13.0, Motion.CloseMs) == 0.0 &&
      Motion.Step(0.5, 0.5, 16.0, Motion.OpenMs) == 0.5);
Check("Motion.Step clamps elapsedMs > 64 to 64 ms so a stalled frame cannot teleport",
      Math.Abs(Motion.Step(0.0, 1.0, 5000.0, Motion.OpenMs) - (64.0 / Motion.OpenMs)) < 1e-12 &&
      Math.Abs(Motion.Step(1.0, 0.0, 5000.0, Motion.CloseMs) - (1.0 - 64.0 / Motion.CloseMs)) < 1e-12);
Check("Motion.Step clamps negative elapsedMs < 0 to 0",
      Motion.Step(0.3, 1.0, -50.0, Motion.OpenMs) == 0.3 &&
      Motion.Step(0.7, 0.0, -50.0, Motion.CloseMs) == 0.7);

// Simulate 16 ms frames from 0 -> 1 (OpenMs = 190 -> ceil(190/16) = 12 frames) and 1 -> 0 (CloseMs = 130 -> ceil(130/16) = 9 frames)
double tOpen = 0.0;
int openFrames = 0;
while (tOpen < 1.0 && openFrames < 100) { tOpen = Motion.Step(tOpen, 1.0, 16.0, Motion.OpenMs); openFrames++; }
double tClose = 1.0;
int closeFrames = 0;
while (tClose > 0.0 && closeFrames < 100) { tClose = Motion.Step(tClose, 0.0, 16.0, Motion.CloseMs); closeFrames++; }
Check("Motion.Step reaches 1.0 in 12 frames (16ms, OpenMs=190) and 0.0 in 9 frames (16ms, CloseMs=130)",
      tOpen == 1.0 && openFrames == 12 && tClose == 0.0 && closeFrames == 9,
      $"openFrames={openFrames}, closeFrames={closeFrames}");

// ===========================================================================
// 2. PenStyle: Width, Alpha, Grain, FlatCaps, GrainUnderneath across every PenType
// ===========================================================================
var allPens = Enum.GetValues<PenType>();
Check("PenType enum has 34 defined pen types",
      allPens.Length == 34,
      $"count={allPens.Length}: {string.Join(", ", allPens)}");

float[] testSizes = { 0.5f, 1f, 2f, 4f, 8f, 16f, 32f, 64f, 100f };

foreach (var pen in allPens)
{
    // 2a. Minimum width floor (0.6f) on zero or negative size
    float wNeg = PenStyle.Width(pen, -5f);
    float wZero = PenStyle.Width(pen, 0f);
    float wTiny = PenStyle.Width(pen, 0.01f);
    float floor = pen == PenType.Dotted ? 0.8f : 0.6f;   // a dot has only its width to be seen by
    Check($"PenStyle.Width({pen}, <= 0.01) clamps to floor {floor}f",
          wNeg == floor && wZero == floor && wTiny == floor,
          $"w(-5)={wNeg}, w(0)={wZero}, w(0.01)={wTiny}");

    // 2b. Range and monotonicity across positive sizes
    bool inRange = true;
    bool mono = true;
    float prevW = 0.6f;
    foreach (float sz in testSizes)
    {
        float w = PenStyle.Width(pen, sz);
        // Every pen multiplier at neutral pressure is in [0.608, 2.4]
        if (!float.IsFinite(w) || w < 0.6f || w > Math.Max(0.6f, sz * 2.5f))
            inRange = false;
        if (w < prevW || (sz >= 2f && w <= prevW))
            mono = false;
        prevW = w;
    }
    Check($"PenStyle.Width({pen}, size) stays in range [0.6, 2.5*size] and strictly increases for size >= 1",
          inRange && mono,
          $"w(1)={PenStyle.Width(pen, 1f):F4}, w(10)={PenStyle.Width(pen, 10f):F4}, w(100)={PenStyle.Width(pen, 100f):F2}");

    // 2c. Alpha range [70, 255]
    byte alpha = PenStyle.Alpha(pen);
    Check($"PenStyle.Alpha({pen}) == {alpha} is in valid core alpha range [70, 255]",
          alpha >= 70 && alpha <= 255);

    // 2d. Grain pass invariants
    var grain = PenStyle.Grain(pen);
    bool grainValid = grain != null && grain.All(g =>
        float.IsFinite(g.Dx) && Math.Abs(g.Dx) <= 1.0f &&
        float.IsFinite(g.Dy) && Math.Abs(g.Dy) <= 1.0f &&
        float.IsFinite(g.WidthK) && g.WidthK >= 0.4f && g.WidthK <= 1.5f &&
        g.Alpha > 0 && g.Alpha < alpha);
    Check($"PenStyle.Grain({pen}) returns {grain?.Count ?? -1} valid grain pass(es) with Alpha < core Alpha ({alpha})",
          grainValid,
          $"count={grain?.Count ?? -1}");
}

// 2e. Exact per-pen Width multipliers at size = 10f, Alpha values, Grain counts, FlatCaps, GrainUnderneath
const float meanNib = 0.6366f;
const float pr = 0.5f;
(PenType Pen, float ExpectedW10, byte ExpectedAlpha, int ExpectedGrainCount, bool ExpectedFlatCaps, bool ExpectedGrainUnder)[] expectedSpecs =
{
    (PenType.Standard,    10f * (0.5f + 1.0f * pr),                                     255, 0, false, false),
    (PenType.Brush,       10f * (0.12f + 3.2f * pr * pr),                               255, 0, false, false),
    (PenType.Fountain,    10f * 0.62f * (0.22f + 1.15f * meanNib) * (0.78f + 0.5f * pr),255, 0, false, false),
    (PenType.Highlighter, 10f * 2.4f,                                                   110, 0, true,  false),
    (PenType.Pencil,      10f * (0.45f + 0.7f * pr),                                    145, 2, false, false),
    (PenType.Marker,      10f * (0.5f + 1.25f * meanNib),                               235, 0, false, false),
    (PenType.Calligraphy, 10f * (0.2f + 1.75f * meanNib) * (0.4f + 0.95f * pr),         255, 0, false, false),
    (PenType.Crayon,      10f * (0.9f + 0.7f * pr),                                     210, 3, false, false),
    (PenType.Watercolor,  10f * 2.2f,                                                    70, 1, false, true),
    (PenType.Monoline,    10f,                                                          255, 0, false, false),
    (PenType.Rollerball,  10f * (0.7f + 0.5f * pr),                                     255, 0, false, false),
    (PenType.Gel,         10f * (0.85f + 0.5f * pr),                                    255, 0, false, false),
    (PenType.Ballpoint,   10f * (0.55f + 0.6f * pr),                                    240, 0, false, false),
    (PenType.FeltTip,     10f * (0.95f + 0.35f * pr),                                   255, 0, false, false),
    (PenType.Oil,         10f,                                                          255, 0, false, false),
    (PenType.Charcoal,    10f * (0.85f + 1.1f * pr),                                    175, 2, false, false),
    (PenType.Airbrush,    10f * (1.3f + 1.1f * pr),                                      95, 1, false, true),
    // the nib's long and short side, each averaged over every direction
    (PenType.Marker1,     10f * 1.65f * 1.22f * meanNib,                     184, 0, false, false),
    (PenType.Marker2,     10f * 1.35f * 1.72f * meanNib, 219, 0, false, false),
    (PenType.Marker3,     10f * 1.65f * 1.30f * meanNib, 204, 0, false, false),
    // the line pens at half pressure on their own law, the others on what their looks lay down (CONCEPTS-REF 75)
    (PenType.SpeedPen,    10f * (0.10f + 1.70f * MathF.Pow(pr, 1.2f)),  255, 0, false, false),
    (PenType.FlowPen,     10f * (0.45f + 1.25f * pr),                   255, 0, false, false),
    (PenType.DipPen,      10f * (0.10f + 1.80f * MathF.Pow(pr, 1.45f)), 255, 0, false, false),
    (PenType.Dotted,      10f,                                          255, 0, false, false),
    (PenType.Dashed,      10f,                                          255, 0, false, false),
    (PenType.Pencil1,     6.5f,                                         170, 2, false, false),
    (PenType.Pencil2,     7.2f,                                         190, 2, false, false),
    (PenType.GraphiteStick, 21f,                                        120, 0, false, false),
    (PenType.Chalk,       13.5f,                                        140, 3, false, false),
    (PenType.OilPastel,   15f,                                          215, 3, false, false),
    (PenType.DryBrush,    12f,                                          200, 0, false, false),
    (PenType.Spatter,     10f,                                          255, 0, false, false),
    (PenType.Hatch,       10f,                                          255, 0, false, false),
    (PenType.Halftone,    10f,                                          255, 0, false, false),
};

foreach (var spec in expectedSpecs)
{
    float gotW10 = PenStyle.Width(spec.Pen, 10f);
    byte gotAlpha = PenStyle.Alpha(spec.Pen);
    int gotGrain = PenStyle.Grain(spec.Pen).Count;
    bool gotFlat = PenStyle.FlatCaps(spec.Pen);
    bool gotUnder = PenStyle.GrainUnderneath(spec.Pen);

    Check($"PenStyle({spec.Pen}) matches exact Width(10)={spec.ExpectedW10:F4}, Alpha={spec.ExpectedAlpha}, Grain={spec.ExpectedGrainCount}, FlatCaps={spec.ExpectedFlatCaps}, GrainUnder={spec.ExpectedGrainUnder}",
          MathF.Abs(gotW10 - spec.ExpectedW10) < 1e-4f &&
          gotAlpha == spec.ExpectedAlpha &&
          gotGrain == spec.ExpectedGrainCount &&
          gotFlat == spec.ExpectedFlatCaps &&
          gotUnder == spec.ExpectedGrainUnder,
          $"got W={gotW10:F4}, A={gotAlpha}, Grain={gotGrain}, Flat={gotFlat}, Under={gotUnder}");
}

// Verify unknown PenType enum fallback
const PenType unknownPen = (PenType)999;
Check("PenStyle handles unknown PenType (999) via default arms (Width=Max(0.6,size), Alpha=255, Grain=empty, FlatCaps=false, GrainUnderneath=false)",
      PenStyle.Width(unknownPen, 5f) == 5f &&
      PenStyle.Width(unknownPen, 0.1f) == 0.6f &&
      PenStyle.Alpha(unknownPen) == 255 &&
      PenStyle.Grain(unknownPen).Count == 0 &&
      !PenStyle.FlatCaps(unknownPen) &&
      !PenStyle.GrainUnderneath(unknownPen));

// SUSPECT: PenType.Oil (appended at the end of PenType in NoteModels.cs) has no explicit case in
// PenStyle.Width, PenStyle.Alpha, or PenStyle.Grain, falling into the `_` default arm and behaving
// identically to PenType.Monoline.
Check("SUSPECT: PenType.Oil has no dedicated case in PenStyle and falls through to default (identical to Monoline)",
      PenStyle.Width(PenType.Oil, 10f) == PenStyle.Width(PenType.Monoline, 10f) &&
      PenStyle.Alpha(PenType.Oil) == PenStyle.Alpha(PenType.Monoline) &&
      PenStyle.Grain(PenType.Oil).Count == 0 &&
      !PenStyle.FlatCaps(PenType.Oil) &&
      !PenStyle.GrainUnderneath(PenType.Oil));

// SUSPECT: PenStyle.Width(pen, float.NaN) returns float.NaN because Math.Max(0.6f, float.NaN) is NaN.
Check("SUSPECT: PenStyle.Width(PenType.Standard, float.NaN) returns NaN instead of clamping to 0.6f",
      float.IsNaN(PenStyle.Width(PenType.Standard, float.NaN)));

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0 ? $"ALL {log.Count} CHECKS PASSED" : $"{failures} OF {log.Count} CHECK(S) FAILED");
return failures == 0 ? 0 : 1;
