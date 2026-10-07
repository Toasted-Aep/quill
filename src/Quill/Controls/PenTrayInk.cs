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
    /// meaning, so it is held to a visible 1.3:1 rather than 3:1 (the same
    /// reasoning as <c>PageTheme.PageOutline</c>, which is not floored at all).
    /// *The builders' own number (overrulable).*</summary>
    public const double RuleFloor = 1.3;

    /// <summary>Where the hairline's alpha search starts: <c>PageTheme.PageOutline</c>'s
    /// 36 (14%).</summary>
    public const byte RuleAlpha0 = 36;

    /// <summary>App.xaml's <c>CardBrushFloat</c>: the tint and its opacity, light
    /// and dark.</summary>
    public static (Color Tint, double Opacity) Acrylic(bool shellDark) =>
        shellDark ? (Color.FromArgb(255, 0x1A, 0x19, 0x1D), 0.18)
                  : (Color.FromArgb(255, 0xFB, 0xFA, 0xF6), 0.26);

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
            if (PagePlate.Contrast(PageTheme.Over(line, plate), plate) >= RuleFloor
                && PagePlate.Contrast(PageTheme.Over(line, page), page) >= RuleFloor) return line;
        }
        return PageTheme.WithAlpha(ink, 255);
    }
}
