using System.Globalization;
using Quill.Services;

int failures = 0;
var log = new List<string>();

void Check(string label, bool ok, string detail = "")
{
    log.Add($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    if (!ok) failures++;
}

void EvalEq(string expr, bool deg, double expected, double tol = 1e-12, string prefix = "")
{
    bool ok = CalcEngine.TryEvaluate(expr, deg, out double got, out string err);
    bool match = ok && Math.Abs(got - expected) <= tol;
    string mode = deg ? "deg" : "rad";
    Check($"{prefix}CalcEngine(\"{expr}\", {mode}) == {expected.ToString("G17", CultureInfo.InvariantCulture)}",
          match,
          ok ? $"got={got.ToString("G17", CultureInfo.InvariantCulture)}" : $"failed: {err}");
}

void EvalXEq(string expr, bool deg, double x, double expected, double tol = 1e-12)
{
    bool ok = CalcEngine.TryEvaluate(expr, deg, x, out double got, out string err);
    bool match = ok && Math.Abs(got - expected) <= tol;
    string mode = deg ? "deg" : "rad";
    Check($"CalcEngine(\"{expr}\", {mode}, x={x.ToString(CultureInfo.InvariantCulture)}) == {expected.ToString("G17", CultureInfo.InvariantCulture)}",
          match,
          ok ? $"got={got.ToString("G17", CultureInfo.InvariantCulture)}" : $"failed: {err}");
}

void EvalFail(string? expr, bool deg, string? expectedErrorSubstring = null)
{
    bool threw = false;
    bool ok = false;
    double got = 0;
    string err = "";
    try
    {
        ok = CalcEngine.TryEvaluate(expr!, deg, out got, out err);
    }
    catch (Exception ex)
    {
        threw = true;
        err = ex.GetType().Name + ": " + ex.Message;
    }
    bool pass = !threw && !ok && (expectedErrorSubstring == null || err.Contains(expectedErrorSubstring, StringComparison.Ordinal));
    string shown = expr == null ? "<null>" : $"\"{expr}\"";
    Check($"CalcEngine({shown}) fails cleanly{(expectedErrorSubstring != null ? $" with \"{expectedErrorSubstring}\"" : "")}",
          pass,
          threw ? $"THREW {err}" : ok ? $"unexpectedly returned {got}" : $"err=\"{err}\"");
}

void EvalXFail(string expr, bool deg, double x, string? expectedErrorSubstring = null)
{
    bool threw = false;
    bool ok = false;
    double got = 0;
    string err = "";
    try
    {
        ok = CalcEngine.TryEvaluate(expr, deg, x, out got, out err);
    }
    catch (Exception ex)
    {
        threw = true;
        err = ex.GetType().Name + ": " + ex.Message;
    }
    bool pass = !threw && !ok && (expectedErrorSubstring == null || err.Contains(expectedErrorSubstring, StringComparison.Ordinal));
    Check($"CalcEngine(\"{expr}\", x={x.ToString(CultureInfo.InvariantCulture)}) fails cleanly{(expectedErrorSubstring != null ? $" with \"{expectedErrorSubstring}\"" : "")}",
          pass,
          threw ? $"THREW {err}" : ok ? $"unexpectedly returned {got}" : $"err=\"{err}\"");
}

void ProgEq(string expr, int numBase, long expected, string prefix = "")
{
    bool ok = ProgCalc.TryEvaluate(expr, numBase, out long got, out string err);
    Check($"{prefix}ProgCalc(\"{expr}\", base {numBase}) == {expected}",
          ok && got == expected,
          ok ? $"got={got}" : $"failed: {err}");
}

void ProgFail(string? expr, int numBase, string? expectedErrorSubstring = null, string prefix = "")
{
    bool threw = false;
    bool ok = false;
    long got = 0;
    string err = "";
    try
    {
        ok = ProgCalc.TryEvaluate(expr!, numBase, out got, out err);
    }
    catch (Exception ex)
    {
        threw = true;
        err = ex.GetType().Name + ": " + ex.Message;
    }
    bool pass = !threw && !ok && (expectedErrorSubstring == null || err.Contains(expectedErrorSubstring, StringComparison.Ordinal));
    string shown = expr == null ? "<null>" : $"\"{expr}\"";
    Check($"{prefix}ProgCalc({shown}, base {numBase}) fails cleanly{(expectedErrorSubstring != null ? $" with \"{expectedErrorSubstring}\"" : "")}",
          pass,
          threw ? $"THREW {err}" : ok ? $"unexpectedly returned {got}" : $"err=\"{err}\"");
}

// ---------------------------------------------------------------------------
// 1. Operator precedence, associativity, parentheses, and Unicode symbols
// ---------------------------------------------------------------------------
EvalEq("0", true, 0);
EvalEq("42", true, 42);
EvalEq("3.14159265", true, 3.14159265);
EvalEq(".5 + .25", true, 0.75);
EvalEq("2 + 3 * 4", true, 14);
EvalEq("(2 + 3) * 4", true, 20);
EvalEq("20 - 12 / 3", true, 16);
EvalEq("(20 - 12) / 4", true, 2);
EvalEq("10 - 3 - 2", true, 5);
EvalEq("10 - 3 + 2", true, 9);
EvalEq("24 / 6 / 2", true, 2);
EvalEq("24 / (6 / 2)", true, 8);
EvalEq("24 / 6 * 2", true, 8);
EvalEq("17 mod 5", true, 2);
EvalEq("17.5 mod 5", true, 2.5);
EvalEq("2 + 17 mod 5 * 3", true, 8);
EvalEq("((1 + 2) * (3 + 4) - 5) / 4", true, 4);

// Unicode operator replacements: ×, ÷, −, π, √, ∛
EvalEq("6 \u00D7 7", true, 42);
EvalEq("84 \u00F7 12", true, 7);
EvalEq("15 \u2212 23", true, -8);
EvalEq("2 \u00D7 \u03C0", true, 2 * Math.PI);
EvalEq("\u221A(49)", true, 7);
EvalEq("\u221B(27)", true, 3);

// ---------------------------------------------------------------------------
// 2. Unary minus, unary plus, powers (right-associative), and factorials
// ---------------------------------------------------------------------------
EvalEq("-5", true, -5);
EvalEq("+5", true, 5);
EvalEq("--5", true, 5);
EvalEq("-+5", true, -5);
EvalEq("+-5", true, -5);
EvalEq("---5", true, -5);
EvalEq("-(3 + 4)", true, -7);
EvalEq("10 + -3", true, 7);
EvalEq("10 - -3", true, 13);
EvalEq("4 * -2.5", true, -10);

EvalEq("2^10", true, 1024);
EvalEq("2^3^2", true, 512);         // right-associative: 2^(3^2) = 2^9 = 512
EvalEq("(2^3)^2", true, 64);
EvalEq("2^-3", true, 0.125);
EvalEq("2^--2", true, 4);
EvalEq("9^0.5", true, 3);
EvalEq("5^0", true, 1);
EvalEq("0 - 2^2", true, -4);
EvalEq("-(2^2)", true, -4);

// Unary '-' binds before '^' (owner ruling: -2^2 evaluates (-2)^2 = 4).
EvalEq("-2^2", true, 4);
EvalEq("(-2)^2", true, 4);
EvalEq("2^-1", true, 0.5);
EvalEq("-2^-2", true, 0.25);
EvalEq("-(2^-2)", true, -0.25);
EvalEq("-2^3", true, -8);

EvalEq("0!", true, 1);
EvalEq("1!", true, 1);
EvalEq("5!", true, 120);
EvalEq("3!!", true, 720);           // (3!)! = 6! = 720
EvalEq("-3!", true, -6);            // -(3!) = -6
EvalEq("2 * 3!", true, 12);
EvalEq("2^3!", true, 64);           // 2^(3!) = 2^6 = 64

// ---------------------------------------------------------------------------
// 3. Constants, implicit multiplication, and variable x
// ---------------------------------------------------------------------------
EvalEq("pi", true, Math.PI);
EvalEq("PI", true, Math.PI);
EvalEq("e", true, Math.E);
EvalEq("E", true, Math.E);
EvalEq("2pi", true, 2 * Math.PI);
EvalEq("3(4 + 1)", true, 15);
EvalEq("(2 + 1)(3 + 2)", true, 15);
EvalEq("2sin(30)", true, 1);
EvalEq("3sqrt(16)", true, 12);

// Bare numbers separated by space are rejected, while implicit multiplication works.
EvalFail("2 3", true, "Unexpected input");
EvalFail("10 20", true, "Unexpected input");
EvalFail("1.5 2.5", true, "Unexpected input");
EvalFail("1e5 2", true, "Unexpected input");
EvalFail("2 3 + 4", true, "Unexpected input");
EvalFail("(2 3)", true, "Unexpected input");
EvalEq("2(3+1)", true, 8);
EvalEq("(2)(3)", true, 6);
EvalEq("(2)(3)(4)", true, 24);
EvalEq("(2)pi", true, 2 * Math.PI);
EvalXEq("2sin(x)", true, 30, 1);
EvalXEq("2sin(x)", false, Math.PI / 6, 1);
EvalXEq("2x", true, 6.5, 13);
EvalXEq("2x(x + 1)", true, 3, 24);

// 3b. Implicit multiplication with numbers after non-numbers (owner ruling 2026-11-08)
// Core expressions from ruling
EvalEq("(2)3", true, 6);
EvalEq("(2+1)3", true, 9);
EvalEq("pi2", true, 2 * Math.PI);
EvalXEq("x2", true, 4, 8);
EvalEq("2pi3", true, 6 * Math.PI);
EvalEq("e2", true, 2 * Math.E);
EvalXEq("x 2", true, 4, 8);
EvalXEq("x  2", true, 4, 8);

// Boundary checks: brackets followed by numbers
EvalEq("(2) 3", true, 6);
EvalEq("(2+1) 3", true, 9);
EvalEq("(2)(3)4", true, 24);
EvalEq("(2)(3) 4", true, 24);
EvalEq("(2)3(4)", true, 24);
EvalEq("(2) 3 (4)", true, 24);
EvalEq("(2)1.5", true, 3);
EvalEq("(2) 1.5", true, 3);
EvalEq("(2).5", true, 1);
EvalEq("(2) .5", true, 1);
EvalEq("(2)3^2", true, 18);
EvalEq("(2+1)3^2", true, 27);
EvalEq("(2)3(3 + 1)", true, 24);
EvalEq("(2)3pi", true, 6 * Math.PI);
EvalXEq("(2)3x", true, 4, 24);
EvalEq("(2)3e", true, 6 * Math.E);
EvalEq("(1 + 2)3 + 4", true, 13);
EvalEq("(2)3 * 4", true, 24);
EvalEq("24 / (2)3", true, 36);
EvalEq("(2)3 mod 5", true, 1);

// Boundary checks: constants and Unicode pi followed by numbers
EvalEq("pi 2", true, 2 * Math.PI);
EvalEq("2 pi 3", true, 6 * Math.PI);
EvalEq("2pi 3", true, 6 * Math.PI);
EvalEq("2 pi3", true, 6 * Math.PI);
EvalEq("pi.5", true, 0.5 * Math.PI);
EvalEq("pi .5", true, 0.5 * Math.PI);
EvalEq("pi2^3", true, 8 * Math.PI);
EvalEq("2pi3^2", true, 18 * Math.PI);
EvalEq("π2", true, 2 * Math.PI);
EvalEq("π 2", true, 2 * Math.PI);
EvalEq("2π3", true, 6 * Math.PI);
EvalEq("2π 3", true, 6 * Math.PI);
EvalEq("2 π 3", true, 6 * Math.PI);

// Boundary checks: constant e and E
EvalEq("e 2", true, 2 * Math.E);
EvalEq("2 e 3", true, 6 * Math.E);
EvalEq("2e 3", true, 6 * Math.E);
EvalEq("E2", true, 2 * Math.E);
EvalEq("E 2", true, 2 * Math.E);
EvalEq("e2^3", true, 8 * Math.E);

// Boundary checks: variable x followed by numbers
EvalXEq("2x3", true, 4, 24);
EvalXEq("2 x 3", true, 4, 24);
EvalXEq("x.5", true, 4, 2);
EvalXEq("x .5", true, 4, 2);
EvalXEq("x2^3", true, 4, 32);

// Boundary checks: function calls and postfix followed by numbers
EvalEq("sin(30)2", true, 1);
EvalEq("sin(30) 2", true, 1);
EvalEq("cos(60)4", true, 2);
EvalEq("3!2", true, 12);
EvalEq("3! 2", true, 12);
EvalEq("(3)!2", true, 12);
EvalEq("1.5(2)", true, 3);
EvalEq("(2)! .5", true, 1);
EvalEq("2! .5", true, 1);
EvalEq("2!.5", true, 1);
EvalEq("sin(30).25", true, 0.125);
EvalEq("sin(30) .25", true, 0.125);
EvalEq("2^3! 2", true, 128);
EvalEq("2^3!2", true, 128);

// Boundary checks: roots and powers followed by numbers/brackets
EvalEq("√(9) .5", true, 1.5);
EvalEq("√(9) 2", true, 6);
EvalEq("(2^3) 2", true, 16);
EvalEq("(2^3) .5", true, 4);
EvalEq("2^(3) 2", true, 16);
EvalEq("2^(3) .5", true, 4);
EvalXEq("x^(2) 3", true, 4, 48);

// Boundary checks: constant e followed by fractional decimals
EvalEq("e.5", true, 0.5 * Math.E);
EvalEq("e .5", true, 0.5 * Math.E);
EvalEq("E.5", true, 0.5 * Math.E);
EvalEq("E .5", true, 0.5 * Math.E);

// Boundary checks: space-separated numbers that must fail cleanly
EvalFail("2 .5", true, "Unexpected input");
EvalFail("2. 5", true, "Unexpected input");
EvalFail("1 .5", true, "Unexpected input");
EvalFail("2^3 2", true, "Unexpected input");
EvalFail("2^3 .5", true, "Unexpected input");
EvalFail("√9 .5", true, "Unexpected input");
EvalFail("√9 2", true, "Unexpected input");
EvalXFail("x^2 3", true, 4, "Unexpected input");
EvalXFail("(x)^2 3", true, 4, "Unexpected input");

// Scientific notation literals vs Euler's constant e
EvalEq("1e5", true, 100000);
EvalEq("1e-3", true, 0.001);
EvalEq("2.5E+3", true, 2500);
EvalEq("2.5e-3", true, 0.0025);
EvalEq("1E0", true, 1);
EvalEq("1e+0", true, 1);
EvalEq("1e-0", true, 1);
EvalEq(".5e2", true, 50);
EvalEq(".25E-1", true, 0.025);
EvalEq("1.e3", true, 1000);
EvalEq("-1e5", true, -100000);
EvalEq("+1.5e2", true, 150);
EvalEq("1e2 + 2.5e1", true, 125);
EvalEq("1e5 * 1e-3", true, 100);
EvalEq("6e6 / 2e3", true, 3000);
EvalEq("1e2^2", true, 10000);
EvalEq("2^1e1", true, 1024);
EvalEq("1e1!", true, 3628800);
EvalEq("2e", true, 2 * Math.E);
EvalEq("2E", true, 2 * Math.E);
EvalEq("2e + 1", true, 2 * Math.E + 1);
EvalEq("2e - 3", true, 2 * Math.E - 3);
EvalEq("2e^2", true, 2 * Math.Pow(Math.E, 2));
EvalEq("2exp(1)", true, 2 * Math.E);
EvalEq("1e2e", true, 100 * Math.E);
EvalEq("1e2pi", true, 100 * Math.PI);
EvalEq("1e2(3 + 4)", true, 700);
EvalFail(".e5", true);
EvalFail("1e+", true);
EvalFail("1e-", true);
EvalFail("1e309", true, "Undefined");

EvalXEq("x", true, 7.5, 7.5);
EvalXEq("3x^2 - 2x + 1", true, 4, 41);
EvalXEq("sin(x) + cos(x)", true, 0, 1);
EvalFail("x", true, "Unexpected 'x'");

// ---------------------------------------------------------------------------
// 4. Trig & inverse trig functions in Degrees vs Radians, plus hyperbolics
// ---------------------------------------------------------------------------
// Degrees mode
EvalEq("sin(0)", true, 0);
EvalEq("sin(30)", true, 0.5);
EvalEq("sin(90)", true, 1);
EvalEq("cos(0)", true, 1);
EvalEq("cos(60)", true, 0.5);
EvalEq("cos(180)", true, -1);
EvalEq("tan(0)", true, 0);
EvalEq("tan(45)", true, 1);
EvalEq("sec(60)", true, 2);
EvalEq("csc(30)", true, 2);
EvalEq("cot(45)", true, 1);
EvalEq("asin(0.5)", true, 30);
EvalEq("acos(0.5)", true, 60);
EvalEq("atan(1)", true, 45);
EvalEq("asec(2)", true, 60);
EvalEq("acsc(2)", true, 30);
EvalEq("acot(1)", true, 45);

// Radians mode
EvalEq("sin(pi / 6)", false, 0.5);
EvalEq("sin(pi / 2)", false, 1);
EvalEq("cos(pi / 3)", false, 0.5);
EvalEq("cos(pi)", false, -1);
EvalEq("tan(pi / 4)", false, 1);
EvalEq("sec(pi / 3)", false, 2);
EvalEq("csc(pi / 6)", false, 2);
EvalEq("cot(pi / 4)", false, 1);
EvalEq("asin(0.5)", false, Math.PI / 6);
EvalEq("acos(0.5)", false, Math.PI / 3);
EvalEq("atan(1)", false, Math.PI / 4);
EvalEq("asec(2)", false, Math.PI / 3);
EvalEq("acsc(2)", false, Math.PI / 6);
EvalEq("acot(1)", false, Math.PI / 4);

// Hyperbolic and inverse hyperbolic functions
EvalEq("sinh(0)", true, 0);
EvalEq("sinh(1)", false, Math.Sinh(1));
EvalEq("cosh(0)", true, 1);
EvalEq("cosh(1)", false, Math.Cosh(1));
EvalEq("tanh(0)", true, 0);
EvalEq("tanh(1)", false, Math.Tanh(1));
EvalEq("sech(0)", true, 1);
EvalEq("sech(1)", false, 1.0 / Math.Cosh(1));
EvalEq("csch(1)", false, 1.0 / Math.Sinh(1));
EvalEq("coth(1)", false, 1.0 / Math.Tanh(1));
EvalEq("asinh(0)", true, 0);
EvalEq("asinh(2)", false, Math.Asinh(2));
EvalEq("acosh(1)", true, 0);
EvalEq("acosh(2)", false, Math.Acosh(2));
EvalEq("atanh(0)", true, 0);
EvalEq("atanh(0.5)", false, Math.Atanh(0.5));
EvalEq("asech(0.5)", false, Math.Acosh(2));
EvalEq("acsch(0.5)", false, Math.Asinh(2));
EvalEq("acoth(2)", false, Math.Atanh(0.5));

// Algebraic / logarithmic / exponential functions
EvalEq("sqrt(144)", true, 12);
EvalEq("cbrt(-27)", true, -3);
EvalEq("abs(-42.5)", true, 42.5);
EvalEq("abs(42.5)", true, 42.5);
EvalEq("exp(0)", true, 1);
EvalEq("exp(2)", true, Math.Exp(2));
EvalEq("log(1000)", true, 3);
EvalEq("log(0.01)", true, -2);
EvalEq("ln(e)", true, 1);
EvalEq("ln(e^3)", true, 3);

// ---------------------------------------------------------------------------
// 5. Very large and very small numbers
// ---------------------------------------------------------------------------
EvalEq("10^300", true, 1e300, 1e288);
EvalEq("10^-300", true, 1e-300, 1e-312);
EvalEq("170!", true, 7.257415615307994e306, 1e294);
EvalEq("10^-325", true, 0); // clean double underflow to 0
EvalEq("0.000000001 * 1000000000", true, 1);
EvalFail("10^309", true, "Undefined");
EvalFail("-10^309", true, "Undefined");
EvalFail("exp(1000)", true, "Undefined");

// ---------------------------------------------------------------------------
// 6. Division by zero and domain errors (must fail cleanly with Undefined)
// ---------------------------------------------------------------------------
EvalFail("1 / 0", true, "Undefined");
EvalFail("-1 / 0", true, "Undefined");
EvalFail("0 / 0", true, "Undefined");
EvalFail("5 mod 0", true, "Undefined");
EvalFail("1 / (3 - 3)", true, "Undefined");
EvalFail("sqrt(-1)", true, "Undefined");
EvalFail("ln(0)", true, "Undefined");
EvalFail("ln(-5)", true, "Undefined");
EvalFail("log(0)", true, "Undefined");
EvalFail("log(-10)", true, "Undefined");
EvalFail("asin(2)", true, "Undefined");
EvalFail("acos(-2)", true, "Undefined");
EvalFail("acosh(0.5)", true, "Undefined");
EvalFail("atanh(1)", true, "Undefined");
EvalFail("csc(0)", true, "Undefined");
EvalFail("cot(0)", true, "Undefined");
EvalFail("csch(0)", true, "Undefined");
EvalFail("coth(0)", true, "Undefined");
EvalFail("asech(2)", true, "Undefined");
EvalFail("171!", true, "n! needs a whole number");
EvalFail("(-1)!", true, "n! needs a whole number");
EvalFail("(2.5)!", true, "n! needs a whole number");

// ---------------------------------------------------------------------------
// 7. Malformed input in CalcEngine (must fail cleanly, never hang or throw)
// ---------------------------------------------------------------------------
EvalFail("", true);
EvalFail("   ", true);
EvalFail(null, true);
EvalFail("+", true);
EvalFail("-", true);
EvalFail("*", true);
EvalFail("/", true);
EvalFail("^", true);
EvalFail("!", true);
EvalFail("()", true);
EvalFail("2 + * 3", true);
EvalFail("2 + )", true);
EvalFail("(2 + 3))", true, "Unexpected input");
EvalFail("sin()", true);
EvalFail("sin", true);
EvalFail("sin 30", true);
EvalFail("unknown(5)", true);
EvalFail("1.2.3", true);
EvalFail(".", true);
EvalFail("2 @ 3", true);

// Unicode square and cube root symbols with and without brackets
EvalEq("\u221A9", true, 3);
EvalEq("\u221B27", true, 3);
EvalEq("\u221A(9)", true, 3);
EvalEq("\u221A144", true, 12);
EvalEq("\u221B64", true, 4);
EvalEq("\u221A0.25", true, 0.5);
EvalEq("\u221A.25", true, 0.5);
EvalEq("\u221A1e4", true, 100);
EvalEq("\u221B1e-3", true, 0.1);
EvalEq("\u221A(16 + 9)", true, 5);
EvalEq("\u221B(-27)", true, -3);
EvalEq("2\u221A9", true, 6);
EvalEq("3\u221B27", true, 9);
EvalEq("-\u221A9", true, -3);
EvalEq("\u221A9 + \u221B27", true, 6);
EvalEq("\u221A\u221A81", true, 3);
EvalEq("2^\u221A9", true, 8);
EvalEq("\u221A9^2", true, 9);
EvalFail("\u221A", true);
EvalFail("\u221B", true);
EvalFail("\u221A+", true);

// Unclosed parentheses fail with "Missing )"
EvalFail("(2 + 3", true, "Missing )");
EvalFail("sin(30", true, "Missing )");
EvalFail("((1 + 2)", true, "Missing )");
EvalFail("2 * (3 + (4 * 5)", true, "Missing )");
EvalFail("sqrt(9", true, "Missing )");
EvalFail("\u221A(9", true, "Missing )");
EvalFail("cos(60", true, "Missing )");

// ---------------------------------------------------------------------------
// 8. ProgCalc: bases 2/8/10/16, bitwise/shift/arithmetic precedence, errors
// ---------------------------------------------------------------------------
// Base 2
ProgEq("0", 2, 0);
ProgEq("1010 + 0101", 2, 15);
ProgEq("1100 and 1010", 2, 8);
ProgEq("1100 or 1010", 2, 14);
ProgEq("1100 xor 1010", 2, 6);
ProgEq("1 << 100", 2, 16); // in base 2, "100" is 4, so 1 << 4 = 16
ProgEq("10000 >> 10", 2, 4); // in base 2, "10000" is 16 and "10" is 2, so 16 >> 2 = 4
ProgFail("102", 2);

// Base 8
ProgEq("77 + 1", 8, 64);
ProgEq("755 and 644", 8, 420);
ProgEq("10 * 10", 8, 64);
ProgFail("78", 8);

// Base 10 and C-style operator precedence
ProgEq("10 + 20 * 3", 10, 70);
ProgEq("(10 + 20) * 3", 10, 90);
ProgEq("100 - 30 - 10", 10, 60);
ProgEq("100 / 8 / 2", 10, 6);
ProgEq("-7 / 2", 10, -3);
ProgEq("17 mod 5", 10, 2);
ProgEq("-17 mod 5", 10, -2);
ProgEq("6 \u00D7 7", 10, 42);
ProgEq("84 \u00F7 12", 10, 7);
ProgEq("15 \u2212 23", 10, -8);

// Bitwise and shift precedence: | < ^ < & < << >> < + - < * / mod < unary ~ not -
ProgEq("1 | 2 ^ 3 & 6", 10, 1);
ProgEq("1 or 2 xor 3 and 6", 10, 1);
ProgEq("(1 | 2) ^ (3 & 6)", 10, 1);
ProgEq("3 << 2 + 1", 10, 24);
ProgEq("32 >> 1 + 2", 10, 4);
ProgEq("8 & 4 + 4", 10, 8);
ProgEq("7 ^ 3 | 8", 10, 12);
ProgEq("~0", 10, -1);
ProgEq("not 0", 10, -1);
ProgEq("~5", 10, -6);
ProgEq("not -6", 10, 5);
ProgEq("--10", 10, 10);
ProgEq("-~0", 10, 1);

// Base 16
ProgEq("FF + 1", 16, 256);
ProgEq("deadbeef", 16, 3735928559L);
ProgEq("FF and 0F", 16, 15);
ProgEq("A0 or 05", 16, 165);
ProgEq("FF xor AA", 16, 85);
ProgEq("10 << 4", 16, 256); // 0x10 << 4 = 256
ProgFail("1G", 16);

// ProgCalc errors and edge cases
ProgFail("10 / 0", 10, "Division by zero");
ProgFail("10 mod 0", 10, "Division by zero");
ProgFail("1 && 1", 10);
ProgFail("", 10);
ProgFail("   ", 10);
ProgFail(null, 10);
ProgFail("(1 + 2))", 10, "Unexpected input");
ProgFail("99999999999999999999999999999", 10);

// ProgCalc unary '+' and unclosed parentheses
ProgEq("+5", 10, 5);
ProgEq("++5", 10, 5);
ProgEq("+-5", 10, -5);
ProgEq("-+5", 10, -5);
ProgEq("+(3 + 4)", 10, 7);
ProgEq("10 + +5", 10, 15);
ProgEq("4 * +3", 10, 12);
ProgEq("+FF", 16, 255);
ProgEq("+1010", 2, 10);
ProgEq("+77", 8, 63);
ProgFail("+", 10);

ProgFail("(1 + 2", 10, "Missing )");
ProgFail("((10 | 2)", 10, "Missing )");
ProgFail("(FF & 0F", 16, "Missing )");
ProgFail("(1010 ^ 0101", 2, "Missing )");

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"ALL {log.Count} CHECKS PASSED"
    : $"{failures} OF {log.Count} CHECK(S) FAILED");

return failures == 0 ? 0 : 1;
