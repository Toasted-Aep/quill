using System;

namespace Quill.Controls;

/// <summary>
/// §60 (the owner's ruling of 2026-09-29, "Dial pinch"): THE DIAL'S SIZE - the
/// pure half, with no WinUI in it, so that <c>tools/DialProof</c> links this file
/// and checks the very clamp, scale and placement arithmetic
/// <see cref="ToolWheel"/> runs.
///
/// <para><b>The ruling.</b> "Two fingers that START ON THE DIAL resize it,
/// 70%-160%; a pinch on the page still zooms the page. The size is remembered;
/// Settings gets a dial-size slider with a reset (mouse/trackpad)." 100% is
/// today's size, so a library written before this existed (no
/// <c>DialScale</c>) means exactly what it meant.</para>
///
/// <para><b>How the user's size and touch mode's 1.1 combine.</b> They MULTIPLY.
/// Touch mode has always drawn the dial 10% larger for a finger, and it still
/// does: the size the user chose (the slider, or a pinch) is the size in normal
/// use, and touch mode adds its tenth on top - 100% is 110% on a touch setup,
/// 160% is 176%. The product is held to what the window can hold
/// (<see cref="Effective"/>): above today's size it never grows past the point
/// where the popped dial would not fit between the chrome above and the mode bar
/// below, and it never shrinks BELOW today's size to do it (a window already too
/// small for 100% gets what it got before). At the maximized sizes the fit never
/// binds, so 160% is 160% and 176% is 176%; on a small window the product gives
/// way and the stored size is untouched.</para>
/// </summary>
public static class DialSize
{
    public const double Min = 0.70;
    public const double Max = 1.60;
    public const double Default = 1.0;

    /// <summary>Touch mode's own factor (<c>ToolWheel</c> and <c>PenBar</c> have
    /// always used 1.1).</summary>
    public const double TouchFactor = 1.1;

    /// <summary>The padding <see cref="PanelPlacement.DialDockCentre"/> keeps
    /// between the dial's footprint and the window's edge. Negative since §76.4: the
    /// footprint's outer air may hang over the edge, its painted parts may not.</summary>
    public const double DockPad = -10;

    /// <summary>A stored value, made safe. Absent, zero, negative, NaN or
    /// infinite means 100% (an older or hand-edited file); anything else is
    /// clamped to 70%..160%.</summary>
    public static double FromStored(double stored) =>
        double.IsNaN(stored) || double.IsInfinity(stored) || stored <= 0 ? Default : Clamp(stored);

    /// <summary>The range, and nothing else.</summary>
    public static double Clamp(double v) =>
        double.IsNaN(v) ? Default : Math.Clamp(v, Min, Max);

    /// <summary>What is written to the library: a whole percent, so a slider's
    /// 100 reads back as exactly 1.0 and a pinch's float noise never reaches
    /// the file.</summary>
    public static double ForStore(double v) => Math.Round(Clamp(v), 2);

    /// <summary>What a lifted pinch or a moved slider writes: the size as a whole
    /// percent (<see cref="ForStore"/>) and whether it differs from what the
    /// library already holds. <c>ToolWheel.EndPinch</c> and
    /// <c>ToolWheel.SetUserScale</c> both ask this and write, save and announce
    /// ONLY when <c>Changed</c>: a pinch that ends where it began writes
    /// nothing, and one that moved is never forgotten (the reviewer's P7 mutant
    /// - <c>bool changed = false;</c> - kept the size on screen and lost it on
    /// the next launch). tools/DialProof runs this and pins both call
    /// sites.</summary>
    public static (double Value, bool Changed) Commit(double stored, double scale)
    {
        double v = ForStore(scale);
        return (v, Math.Abs(stored - v) > 1e-9);
    }

    /// <summary>A5 (screen run, d321298): whether a transform that is drawn at
    /// <paramref name="drawn"/> must be written to show <paramref name="want"/>.
    /// <c>ToolWheel.SyncScale</c> asks this of the TRANSFORM ITSELF on every call,
    /// not of the last size it computed - the size can already be the stored 135%
    /// while the transform still reads 1.0, which is what a relaunch drew (the
    /// dial placed as 135% and painted as 100%). Half a thousandth is the dial's
    /// own tolerance everywhere else.</summary>
    public static bool NeedsDraw(double drawn, double want) => !(Math.Abs(drawn - want) <= 0.0005);

    public static int ToPercent(double scale) => (int)Math.Round(Clamp(scale) * 100);
    public static double FromPercent(double percent) => Clamp(percent / 100.0);

    /// <summary>A pinch: the size the two fingers ask for, given the size when
    /// they went down and their distance then and now. Proportional - the
    /// gap doubling doubles the size - and held to the range, so a long pinch
    /// parks at the end instead of running away. A degenerate start (two
    /// fingers on one point) asks for nothing.</summary>
    public static double FromPinch(double startScale, double startDist, double nowDist)
    {
        if (!(startDist >= 1) || double.IsNaN(nowDist) || double.IsInfinity(nowDist)) return Clamp(startScale);
        return Clamp(startScale * Math.Max(0, nowDist) / startDist);
    }

    /// <summary>The largest scale at which the dial's footprint (the full
    /// <paramref name="half"/> either side of its centre, at scale 1) and the
    /// dock's own padding fit in the host, between the top inset and the bottom
    /// reserve - the same room <see cref="PanelPlacement.DialDockCentre"/> places
    /// it in.</summary>
    public static double FitScale(double half, double hostW, double hostH, double topInset, double bottomReserve)
    {
        double byW = (hostW - 2 * DockPad) / (2 * half);
        double byH = (hostH - topInset - bottomReserve - 2 * DockPad) / (2 * half);
        return Math.Min(byW, byH);
    }

    /// <summary>The scale the dial is DRAWN at: the user's size times touch
    /// mode's factor, held to the window's fit, and never below today's size for
    /// that touch state unless the user asked for smaller.</summary>
    public static double Effective(double user, bool touch, double half, double hostW, double hostH,
                                   double topInset, double bottomReserve)
    {
        user = Clamp(user);
        double f = touch ? TouchFactor : 1.0;
        double want = user * f;
        double today = Math.Min(want, f);          // the size this window got before the slider existed
        double fit = FitScale(half, hostW, hostH, topInset, bottomReserve);
        return Math.Clamp(Math.Min(want, double.IsNaN(fit) ? want : fit), today, want);
    }
}
