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

// SUSPECT: ParseFactor parses its base via ParseUnary, so unary '-' binds tighter
// than '^' and "-2^2" evaluates (-2)^2 = +4 instead of -(2^2) = -4.
EvalEq("-2^2", true, 4, 1e-12, "SUSPECT: ");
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

// SUSPECT: SkipWs() before Peek() in ParseTerm treats space-separated numbers
// as implicit multiplication ("2 3" -> 2 * 3 = 6).
EvalEq("2 3", true, 6, 1e-12, "SUSPECT: ");

// SUSPECT: ParsePrimary only scans digits and '.' for numeric literals, so
// scientific notation "1e5" is parsed as implicit multiplication 1 * e * 5,
// and "1e-3" is parsed as (1 * e) - 3 rather than 0.001.
EvalEq("1e5", true, 5 * Math.E, 1e-12, "SUSPECT: ");
EvalEq("1e-3", true, Math.E - 3, 1e-12, "SUSPECT: ");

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

// SUSPECT: Because '√' is replaced with "sqrt" and function calls require '(',
// "√9" without parentheses fails as "Unexpected 's'" whereas "√(9)" succeeds.
EvalFail("\u221A9", true, "Unexpected 's'");

// SUSPECT: ParsePrimary only consumes a closing ')' with `if (Peek() == ')') _i++;`
// instead of requiring it, so unclosed parentheses at the end of an expression succeed.
EvalEq("(2 + 3", true, 5, 1e-12, "SUSPECT: ");
EvalEq("sin(30", true, 0.5, 1e-12, "SUSPECT: ");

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

// SUSPECT: ProgCalc.ParseUnary handles '~', 'not', '-' and '−', but does not handle
// unary '+', so "+5" fails in ProgCalc even though "+5" succeeds in CalcEngine.
ProgFail("+5", 10, "Unexpected '+'", "SUSPECT: ");

// SUSPECT: ProgCalc.ParsePrimary also consumes closing ')' with an `if` without
// requiring it, so an unclosed parenthesis at the end of the expression succeeds.
ProgEq("(1 + 2", 10, 3, "SUSPECT: ");

foreach (var l in log) Console.WriteLine(l);
Console.WriteLine();
Console.WriteLine(failures == 0
    ? $"ALL {log.Count} CHECKS PASSED"
    : $"{failures} OF {log.Count} CHECK(S) FAILED");

return failures == 0 ? 0 : 1;
