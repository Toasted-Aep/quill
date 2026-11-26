using System;
using Quill.Services;
using Windows.UI;

namespace Quill.Controls;

/// <summary>
/// §60.9 (orchestrator default 4, 2026-10-07; the owner may overrule): THE PEN
/// TRAY'S DIVIDERS, GRIP AND ARROWS FOLLOW THE PAGE - the pure half, with no WinUI
/// in it, so that <c>tools/PenTrayProof</c> links this file and checks the very
/// colours <c>MainWindow.PenTray.cs</c> draws them with.
///
/// <para><b>What it replaces.</b> The first round drew them from stock WinUI
/// theme brushes (<c>DividerStrokeColorDefaultBrush</c>,
/// <c>TextFillColorPrimaryBrush</c>, <c>TextFillColorSecondaryBrush</c>), which
/// are keyed to the APP THEME. Over a page on the other side of the line (the
/// default dark shell over a white paper) a white-ish arrow stands on a
/// near-white tray. The house rule is that every colour comes from
/// <see cref="PageTheme"/> / <see cref="PagePlate"/>; the marks are now the
/// PAGE's ink (<see cref="PagePlate.Ink"/>, i.e. <c>PageTheme.OnPage</c>), moved
/// along L* only as far as <see cref="MarkFloor"/> needs.</para>
///
/// <para><b>What they are measured against.</b> The tray's plate is
/// <c>CardBrushFloat</c> (App.xaml), an acrylic: the app theme's tint at 18%
/// (dark) or 26% (light) over what is behind it. What is behind it is not known
/// statically, so the plate is ESTIMATED as that tint over the page
/// (<see cref="Plate"/>) and every mark is also held against the bare page: it
/// has to read on both. <i>Whether the real acrylic agrees with that estimate is
/// for the maximized screen run.</i></para>
/// </summary>
public static class PenTrayInk
{
    /// <summary>A non-text mark (the grip's dots, the hide arrow, the end arrows):
    /// WCAG's 3:1 (<see cref="PagePlate.MarkFloor"/>).</summary>
    public const double MarkFloor = PagePlate.MarkFloor;

    /// <summary>The divider between groups is a hairline, not a mark that carries
    /// meaning, so it is held to a visible 1.5:1 rather than 3:1 (the same
    /// reasoning as <c>PageTheme.PageOutline</c>, which is not floored at all).
    /// *Was 1.3 (the builders' own number); the screen run (d321298) read four
    /// paper/theme cases at 1.26 to 1.29 on the real plate. Orchestrator default 13
    /// (accepted by the owner 2026-10-19): at least 1.5:1, a divider is not
    /// text.*</summary>
    public const double RuleFloor = 1.5;

    /// <summary>What the divider search actually aims at: a little above the floor.
    /// The plate is an estimate that the screen run found within 1 L* of the real
    /// one; at the tones of a divider that is 0.03 to 0.06 of contrast, and the
    /// estimate alone left Darkprint under a light theme at 1.48:1 on the real
    /// plate. Aiming 0.06 above keeps the REAL plate at the floor.</summary>
    public const double RuleAim = RuleFloor + 0.06;

    /// <summary>Where the hairline's alpha search starts: <c>PageTheme.PageOutline</c>'s
    /// 36 (14%).</summary>
    public const byte RuleAlpha0 = 36;

    /// <summary>App.xaml's <c>CardBrushFloat</c>: the tint, and the EFFECTIVE cover
    /// it has over the page. *The brush says 18 % (dark) and 26 % (light); the
    /// screen run (d321298) read the real plates off ten paper/theme cases and a
    /// plain tint-over-page fits them to under 0.9 L* at 32 % (dark) and 31 %
    /// (light) - the acrylic's luminosity layer does the rest - where 18 % / 26 %
    /// put the plate up to 24 L* too pale (#D2D1CE against the real #B2B1AF on the
    /// default page, dark). tools/PenTrayProof holds the estimate to the measured
    /// plates.*</summary>
    public static (Color Tint, double Opacity) Acrylic(bool shellDark) =>
        shellDark ? (Color.FromArgb(255, 0x1A, 0x19, 0x1D), 0.32)
                  : (Color.FromArgb(255, 0xFB, 0xFA, 0xF6), 0.31);

    /// <summary>The tray's plate as estimated: the app theme's acrylic tint over
    /// the page.</summary>
    public static Color Plate(Color page, bool shellDark)
    {
        var (tint, opacity) = Acrylic(shellDark);
        return PageTheme.Over(PageTheme.WithAlpha(tint, (byte)Math.Round(255 * opacity)), page);
    }

    /// <summary>The colour of the grip's dots and of every arrow: the page's ink,
    /// moved along L* only as far as it takes to stand <see cref="MarkFloor"/> off
    /// both the estimated plate and the bare page.</summary>
    public static Color Mark(Color page, bool shellDark) =>
        PageTheme.LegibleOn(PagePlate.Ink(page), MarkFloor, Plate(page, shellDark), page);

    /// <summary>The colour of a divider: the page's ink at the least alpha (from
    /// <see cref="RuleAlpha0"/>) whose composite stands <see cref="RuleFloor"/> off
    /// both the estimated plate and the bare page. Carries its alpha: it is
    /// drawn over the acrylic.</summary>
    public static Color Rule(Color page, bool shellDark)
    {
        var ink = PagePlate.Ink(page);
        var plate = Plate(page, shellDark);
        for (int a = RuleAlpha0; a <= 255; a++)
        {
            var line = PageTheme.WithAlpha(ink, (byte)a);
            if (PagePlate.Contrast(PageTheme.Over(line, plate), plate) >= RuleAim
                && PagePlate.Contrast(PageTheme.Over(line, page), page) >= RuleAim) return line;
        }
        return PageTheme.WithAlpha(ink, 255);
    }
}
