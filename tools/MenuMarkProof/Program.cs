using System.Text.RegularExpressions;
using System.Xml.Linq;
using Quill.Controls;
using Quill.Models;
using Quill.Services;
using Windows.UI;
using static QuillProof.SourcePins;

// =====================================================================
// §60.8 (the owner's rulings of 2026-09-29, "Dial, menus, pen row"), part B1:
// THE MENU TRIANGLE on every square button that opens a dropdown. Measured
// against the SHIPPED arithmetic: MenuMarkModel.cs and PageTheme.cs are
// compiled in, not copied.
//
//   1. THE REFERENCES   the token against the owner's two pictures (#CBCCCD on
//                       white, #26282A on black): within a few levels of each.
//   2. THE SHAPE        leg, inset, the squareness rule, clearance of the glyph
//                       on every real button size, the right angle inside the
//                       rounded corner.
//   3. THE COLOUR       one token, on every paper x both app themes x
//                       ThemeSource Page, on all four grounds a menu button
//                       stands on (the shell, a panel, the page-keyed bars, the
//                       accent): about 20% of the way from the plate to the
//                       ink, never more saturated than the plate, visible and
//                       quiet.
//   4. THE SITES        every flyout-owning button in the source is either
//                       marked or excluded with a reason, a pin per site, and
//                       a COUNT - a button that opens a menu and is neither
//                       fails the build of this harness.
//
// 60.17 (screen run of d321298, fixes 2026-10-29): the shell triangle is computed against the
// plate the shell button REALLY stands on (PageTheme.ShellPlate: #242225 dark, #FCFCFB light),
// held to the literal 1.26..1.69:1 band of the owner's pictures on every paper x theme; the
// triangle is in the BUTTON's own bottom-right corner (the host fills the button) and is cut
// back so it never touches the glyph; every menu button that is not round carries one.
//
// SOURCE PINS CATCH DELETION AND GROSS EDITS; THEY DO NOT PROVE WIRING. The
// screen run (maximized) is the wiring gate.
// =====================================================================

bool failed = false;
void Fail(string why) { failed = true; Console.WriteLine("  FAIL  " + why); }
void Pass(string what) => Console.WriteLine("  PASS  " + what);
void Check(bool ok, string what, string? detail = null)
{
    if (ok) Pass(what); else Fail(what + (detail != null ? "  :: " + detail : ""));
}

static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
static double L(Color c) => PageTheme.Lightness(c);
static double Ratio(Color a, Color b) => PagePlate.Contrast(a, b);
static Color GroundOf(PaperKind k) { var (r, g, b) = PaperGrain.GroundRgb(k); return Color.FromArgb(255, r, g, b); }
static int Spread(Color c) => Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B));
static string Src(params string[] rel) =>
    File.ReadAllText(FindUp(Path.Combine(rel)) ?? throw new FileNotFoundException(Path.Combine(rel)));

// ---- the token, and the three controls that break it -------------------
Color MarkOf(Color plate, Color ink)
{
#if NEGATIVE_INK
    return ink;                         // the full ink: a second glyph, not a corner cue
#elif NEGATIVE_MIX20
    {                                   // the first round's token: 20% on every plate
        plate = PageTheme.WithAlpha(plate, 255);
        double lp = L(plate), li = L(PageTheme.WithAlpha(ink, 255));
        Color Cool(Color m) => Color.FromArgb(255, (byte)Math.Max(0, m.R - 1), m.G, (byte)Math.Min(255, m.B + 1));
        var old = Cool(PageTheme.WithLightness(plate, lp + (li - lp) * 0.20));
        for (double t = 0.21; t < 0.95 && Ratio(old, plate) < PageTheme.MenuMarkFloor; t += 0.01)
            old = Cool(PageTheme.WithLightness(plate, lp + (li - lp) * t));
        return old;
    }
#elif NEGATIVE_PLATE
    return plate;                       // the plate's own colour: invisible
#else
    return PageTheme.MenuMark(plate, ink);
#endif
}

Color PaneMarkOf(Color plate, Color ink)
{
#if NEGATIVE_INK || NEGATIVE_MIX20 || NEGATIVE_PLATE
    return MarkOf(plate, ink);
#else
    return PageTheme.PaneMenuMark(plate, ink);
#endif
}

bool QualifiesOf(double w, double h)
{
#if NEGATIVE_WIDE
    return Math.Min(w, h) >= MenuMarkModel.MinSide;      // no squareness rule: a wide button qualifies
#elif NEGATIVE_SMALL
    if (!(w > 0) || !(h > 0)) return false;               // the first round: a 24 DIP floor, no small tier
    return Math.Min(w, h) >= 24 && Math.Max(w, h) / Math.Min(w, h) <= MenuMarkModel.MaxAspect;
#elif NEGATIVE_ASPECT
    if (!(w > 0) || !(h > 0)) return false;               // the d321298 rule: a 16 DIP floor and 1.25:1 - Search, Order, Highlight, the gallery buttons and the + show none
    return Math.Min(w, h) >= 16 && Math.Max(w, h) / Math.Min(w, h) <= 1.25;
#else
    return MenuMarkModel.Qualifies(w, h);
#endif
}

double LegOf(double w, double h)
{
#if NEGATIVE_GLYPH
    return Math.Min(w, h) * 0.5;                          // half the button: runs into the glyph
#else
    return MenuMarkModel.Leg(w, h);
#endif
}

// the leg the wrapper draws for a button whose glyph's ink box ends at (inkR, inkB)
double LegForOf(double w, double h, double inkR, double inkB)
{
#if NEGATIVE_NOROOM
    return MenuMarkModel.Leg(w, h);                       // the size's leg whatever the glyph leaves: 0.5 DIP from the glyph on a 30 DIP button, on it on Search and Order
#elif NEGATIVE_GLYPH
    return Math.Min(w, h) * 0.5;
#else
    return MenuMarkModel.LegFor(w, h, inkR, inkB);
#endif
}

#if NEGATIVE_INK
Console.WriteLine("***NEGATIVE CONTROL: the triangle is the full ink***");
#elif NEGATIVE_PLATE
Console.WriteLine("***NEGATIVE CONTROL: the triangle is the plate's own colour***");
#elif NEGATIVE_DROP
Console.WriteLine("***NEGATIVE CONTROL: one flyout-owning button loses its triangle***");
#elif NEGATIVE_WIDE
Console.WriteLine("***NEGATIVE CONTROL: the squareness rule is gone (a wide button qualifies)***");
#elif NEGATIVE_GLYPH
Console.WriteLine("***NEGATIVE CONTROL: the leg is half the button***");
#elif NEGATIVE_MIX20
Console.WriteLine("***NEGATIVE CONTROL: the first round's token, 20% on a dark plate too***");
#elif NEGATIVE_SMALL
Console.WriteLine("***NEGATIVE CONTROL: no small tier (a button under 24 DIP carries no triangle)***");
#elif NEGATIVE_WRAP
Console.WriteLine("***NEGATIVE CONTROL: MenuMark.cs with the reviewer's T7, T9 and T12 mutants applied***");
#elif NEGATIVE_STRETCH
Console.WriteLine("***NEGATIVE CONTROL: the host does not fill the button (the content alignment stays Center): the triangle lands in the content box's corner (B1b)***");
#elif NEGATIVE_ASPECT
Console.WriteLine("***NEGATIVE CONTROL: the d321298 qualifying rule (16 DIP floor, 1.25:1): Search, Order, Highlight, the gallery buttons and the + show none (B1c)***");
#elif NEGATIVE_NOROOM
Console.WriteLine("***NEGATIVE CONTROL: the leg ignores the room the glyph leaves (B1b)***");
#elif NEGATIVE_SURFACE
Console.WriteLine("***NEGATIVE CONTROL: the shell triangle is computed against PageTheme.Surface, not the plate the shell button stands on (B1a)***");
#endif

// =====================================================================
// 1. THE TOKEN AGAINST THE OWNER'S TWO PICTURES
// =====================================================================
Console.WriteLine("== 1. THE TOKEN AGAINST THE REFERENCE PICTURES ==");
Console.WriteLine("measured off images/1.png (light) and 2.png (dark) by scratchpad/ui29/meas2.py and meas4.py: the triangle is flat #CBCCCD on");
Console.WriteLine("white (plate 255,255,255; the glyph's ink is #1D2022) and flat #262829 on black; 16 x 16 px light and 15 x 15 px dark beside a");
Console.WriteLine("glyph 31 px wide, i.e. half the glyph's width; the right angle is bottom-right.");
Console.WriteLine();
var lightRef = Color.FromArgb(255, 0xCB, 0xCC, 0xCD);
var darkRef = Color.FromArgb(255, 0x26, 0x28, 0x29);
var lightMark = MarkOf(Color.FromArgb(255, 255, 255, 255), Color.FromArgb(255, 0x1D, 0x20, 0x22));
var darkMark = MarkOf(Color.FromArgb(255, 0, 0, 0), Color.FromArgb(255, 255, 255, 255));
int lightDelta = Math.Max(Math.Abs(lightMark.R - lightRef.R), Math.Max(Math.Abs(lightMark.G - lightRef.G), Math.Abs(lightMark.B - lightRef.B)));
int darkDelta = Math.Max(Math.Abs(darkMark.R - darkRef.R), Math.Max(Math.Abs(darkMark.G - darkRef.G), Math.Abs(darkMark.B - darkRef.B)));
Console.WriteLine($"  light: token {Hex(lightMark)}  reference {Hex(lightRef)}  worst channel off by {lightDelta}   (ratio on the plate {Ratio(lightMark, Color.FromArgb(255, 255, 255, 255)):F2}:1, the picture's {Ratio(lightRef, Color.FromArgb(255, 255, 255, 255)):F2}:1)");
Console.WriteLine($"  dark : token {Hex(darkMark)}  reference {Hex(darkRef)}  worst channel off by {darkDelta}   (ratio on the plate {Ratio(darkMark, Color.FromArgb(255, 0, 0, 0)):F2}:1, the picture's {Ratio(darkRef, Color.FromArgb(255, 0, 0, 0)):F2}:1)");
Console.WriteLine($"  the L* walk the pictures imply is 20.5% on white and 16% on black; the token walks {PageTheme.MenuMarkMixOf(Color.FromArgb(255, 255, 255, 255)) * 100:0}% on a light plate and {PageTheme.MenuMarkMixOf(Color.FromArgb(255, 0, 0, 0)) * 100:0}% on a dark one (MenuMarkMix / MenuMarkMixDark, orchestrator default 2).");
Check(lightDelta <= 2, "light: the token is within 2 levels of #CBCCCD", $"off by {lightDelta}");
Check(darkDelta <= 2, "dark: the token is within 2 levels of #262829 (the first round's single 20% was 9 levels paler)", $"off by {darkDelta}");
Check(Math.Abs(PageTheme.MenuMarkMix - 0.20) < 1e-9 && Math.Abs(PageTheme.MenuMarkMixDark - 0.16) < 1e-9, "the walk is the ruling's 'about 20%' on a light plate and the black picture's own 16% on a dark one");
Check(Math.Abs(PageTheme.MenuMarkDarkBelow - 50) < 1e-9 && PageTheme.MenuMarkMixOf(Color.FromArgb(255, 0x26, 0x28, 0x29)) == 0.16 && PageTheme.MenuMarkMixOf(Color.FromArgb(255, 0xF2, 0xF2, 0xF2)) == 0.20,
      "a plate under L* 50 is dark: the walk is chosen by the plate, not by the app theme");
Check(lightMark.B >= lightMark.R + 1, "slightly cool: blue is above red on a grey plate (#CBCCCD has B 2 above R)");
Console.WriteLine();

// =====================================================================
// 2. THE SHAPE: leg, inset, squareness, clearance of the glyph
// =====================================================================
Console.WriteLine("== 2. THE SHAPE: LEG, SQUARENESS, CLEARANCE OF THE GLYPH ==");
Console.WriteLine($"leg = {MenuMarkModel.LegFraction} x the shorter side, held to {MenuMarkModel.MinLeg}..{MenuMarkModel.MaxLeg} DIP, the right angle {MenuMarkModel.Inset} DIP in from the button's edges; a SMALL button (shorter side under {MenuMarkModel.FullSide}) gets a {MenuMarkModel.SmallLeg} DIP leg {MenuMarkModel.SmallInset} DIP in;");
Console.WriteLine($"a button qualifies when its shorter side is >= {MenuMarkModel.MinSide} DIP and it is at most {MenuMarkModel.MaxAspect}:1. The ink boxes are the glyphs' real extents (assumptions in the table).");
Console.WriteLine();
Console.WriteLine("| button | size (DIP) | square | leg | glyph ink corner | clearance (sum of offsets - leg) | plain distance from the long edge |");
Console.WriteLine("|---|---|---|---|---|---|---|");
// (name, w, h, expected qualifies, ink right, ink bottom)
var shapes = new (string Name, double W, double H, bool Square, double InkR, double InkB)[]
{
    ("top bar button, FontIcon 14 (Export, Page settings)", 30, 30, true, 22, 22),
    ("top bar app menu: 16 DIP mark", 30, 30, true, 23, 23),
    ("Shape button: 24 DIP box, ink 3.1..20.9 x 4.8..19.2", 34, 30, true, 5 + 20.9, 3 + 19.2),
    ("AI button: sparkle 14.5 DIP", 30, 30, true, 15 + 7.25, 15 + 7.25),
    ("writing bar 'A' (text 14 pt), WinUI default metrics", 32, 32, true, 21, 21),
    ("writing bar omega / highlight, 36 x 32", 36, 32, true, 18 + 6, 16 + 7),
    ("gallery app menu / search: 38 x 32, FontIcon 14", 38, 32, true, 19 + 8, 16 + 8),
    ("chrome bar plate (AI, Import): 34 plate, 16 DIP glyph", 34, 34, true, 25, 25),
    ("Settings page-size ellipsis: 38 x 32, 18 DIP mark", 38, 32, true, 19 + 9, 16 + 9),
    ("touch mode minimum 44 x 42, FontIcon 14", 44, 42, true, 22 + 7, 21 + 7),
    ("notebook panel search / order: about 21 x 20 by arithmetic (11 DIP FontIcon, padding 4,2): SMALL tier", 21, 20, true, 10.5 + 5.5, 10 + 5.5),
    ("notebook panel search / order AS THE SCREEN RUN MEASURED THEM: 19 x 15, 11 DIP FontIcon centred (the least it can be)", 19, 15, true, 9.5 + 5.5, 7.5 + 5.5),
    ("notebook panel search / order, the least it can be: 19 x 19", 19, 19, true, 9.5 + 5.5, 9.5 + 5.5),
    ("writing bar highlight 'ab' AS MEASURED: 47.5 x 32 (1.48:1), a yellow plate about 27 x 19 centred", 47.5, 32, true, (47.5 + 27) / 2, (32 + 19) / 2),
    ("gallery app menu AS MEASURED: 40 x 29 (1.38:1), the 16 DIP app icon", 40, 29, true, 20 + 8, 14.5 + 8),
    ("gallery search AS MEASURED: 38 x 27 (1.41:1), FontIcon 14 (a 14 DIP square of ink in its line box)", 38, 27, true, 19 + 7, 13.5 + 7),
    ("notebook panel accent '+' AS MEASURED: 34 x 22 (1.55:1), 12 DIP FontIcon", 34, 22, true, 17 + 6, 11 + 6),
    ("an 11 x 11 button: under MinSide, none", 11, 11, false, 0, 0),
    ("Zoom drop-down AS MEASURED: 66 x 30 (also has its own chevron)", 66, 30, false, 0, 0),
    ("text button 'Save...': about 60 x 32 (1.88:1)", 60, 32, false, 0, 0),
    ("a button that is not laid out yet: 0 x 0", 0, 0, false, 0, 0),
};
foreach (var s in shapes)
{
    bool q = QualifiesOf(s.W, s.H);
    double leg = q ? LegForOf(s.W, s.H, s.InkR, s.InkB) : 0;
    string clr = "-", dist = "-";
    if (s.Square)
    {
        double clear = (s.W - MenuMarkModel.InsetOf(s.W, s.H) - s.InkR) + (s.H - MenuMarkModel.InsetOf(s.W, s.H) - s.InkB) - leg;
        if (!(leg >= MenuMarkModel.MinShownLeg)) Fail($"{s.Name}: no triangle is drawn (leg {leg}) on a button the rule says carries one");
        clr = $"{clear:F1}"; dist = $"{clear / Math.Sqrt(2):F1} DIP";
        if (!(clear >= MenuMarkModel.GlyphGap - 1e-9)) Fail($"{s.Name}: the leg {leg} comes within {clear:F1} (summed offsets) of the glyph's ink corner (room kept: {MenuMarkModel.GlyphGap})");
    }
    if (q != s.Square) Fail($"{s.Name}: qualifies = {q}, expected {s.Square}");
    Console.WriteLine($"| {s.Name} | {s.W} x {s.H} | {(q ? "yes" : "no")} | {(q ? leg.ToString("F0") : "-")} | {(s.Square ? $"({s.InkR:F1}, {s.InkB:F1})" : "-")} | {clr} | {dist} |");
}
Console.WriteLine();
// the right angle is inside a rounded corner of radius r when sqrt(2) (r - inset) <= r
foreach (double r in new[] { 4.0, 6.0 })
{
    bool inside = Math.Sqrt(2) * (r - MenuMarkModel.Inset) <= r;
    Check(inside, $"the right angle ({MenuMarkModel.Inset} DIP in) is inside a corner of radius {r} DIP");
}
Check(MenuMarkModel.PlateMargin(42, 34) == 6, "on the chrome bars' 34 DIP plate in a 42 DIP target the margin from the target is 6 (4 + the inset)");
var c8 = MenuMarkModel.Corners(8);
Check(c8[0] == (8, 0) && c8[1] == (8, 8) && c8[2] == (0, 8), "the corners are top-right, bottom-right (the right angle), bottom-left");
Check(MenuMarkModel.Leg(30, 30) == 7 && MenuMarkModel.Leg(34, 34) == 8 && MenuMarkModel.Leg(44, 42) == 10 && MenuMarkModel.Leg(24, 24) == 6,
      "the leg is 7 / 8 / 10 / 6 DIP at 30 / 34 / 44x42 / 24");
{
    // LegFor and InkCorner: the leg is cut back to what the glyph leaves, never drawn under 3 DIP, and never on the glyph
    Check(MenuMarkModel.MinSide == 12 && MenuMarkModel.MaxAspect == 1.6 && MenuMarkModel.MinShownLeg == 3 && MenuMarkModel.GlyphGap == 1,
          "MinSide is 12, MaxAspect 1.6, MinShownLeg 3 and GlyphGap 1 DIP (literals gated here)");
    Check(MenuMarkModel.Qualifies(19, 15) && MenuMarkModel.Qualifies(47.5, 32) && MenuMarkModel.Qualifies(40, 29) && MenuMarkModel.Qualifies(38, 27) && MenuMarkModel.Qualifies(34, 22),
          "Search / Order (19 x 15), Highlight (47.5 x 32), the gallery menu (40 x 29) and search (38 x 27) and the + (34 x 22) all qualify");
    Check(MenuMarkModel.Qualifies(16, 16) && MenuMarkModel.Qualifies(16.0, 25.6) && !MenuMarkModel.Qualifies(16.0, 25.61) && MenuMarkModel.Qualifies(15.99, 15.99),
          "Qualifies at exactly 16.0 DIP (the old floor, parked as untested): a 16 x 16 button qualifies, 16 x 25.6 is exactly 1.6:1 and qualifies, 16 x 25.61 does not; and 15.99 now qualifies too (the floor moved to 12)");
    Check(!MenuMarkModel.Qualifies(66, 30) && !MenuMarkModel.Qualifies(60, 32) && !MenuMarkModel.Qualifies(11.99, 11.99) && MenuMarkModel.Qualifies(12, 12) && !MenuMarkModel.Qualifies(48.1, 30) && MenuMarkModel.Qualifies(48, 30),
          "the Zoom button (66 x 30) and a text button (60 x 32) do not qualify; the floor is exactly 12 DIP and the aspect exactly 1.6:1");
    Check(MenuMarkModel.LegFor(30, 30, 22, 22) == 7 && MenuMarkModel.LegFor(19, 15, 15, 13) == 3 && MenuMarkModel.LegFor(19, 15, 17, 14) == 0 && MenuMarkModel.LegFor(30, 30, double.NaN, 20) == 7,
          "LegFor: 7 DIP on a 30 DIP button, 3 on a 19 x 15 one, none where the glyph leaves no room, the size's own leg while the glyph is unmeasured");
    var ic = MenuMarkModel.InkCorner(8, 5, 14, 19, true);
    var ib = MenuMarkModel.InkCorner(8, 5, 14, 19, false);
    Check(Math.Abs(ic.Right - 22) < 1e-9 && Math.Abs(ic.Bottom - 21.5) < 1e-9 && ib == (22, 24), "InkCorner: a text glyph is a square as wide as its box in the middle of its line box; a picture fills its box");
    Check(MenuMarkModel.MarginFor(2, 1) == 1 && MenuMarkModel.MarginFor(1, 0) == 1 && MenuMarkModel.MarginFor(1, 3) == 0, "MarginFor takes the border off the inset and never goes negative");
}
Check(MenuMarkModel.Leg(21, 20) == 4 && MenuMarkModel.Leg(19, 19) == 4 && MenuMarkModel.Leg(23.9, 40) == 4 && MenuMarkModel.InsetOf(21, 20) == 1 && MenuMarkModel.InsetOf(30, 30) == 2,
      "a small button (shorter side under 24) has a 4 DIP leg 1 DIP in; the others keep their leg and the 2 DIP inset (default 3: Search and Order carry a smaller triangle)");
{
    // every plausible Search / Order size from the 19 x 15 the screen run measured up to 24 x 24 (the glyph is an 11 DIP FontIcon, centred): a triangle is drawn
    // (at least MinShownLeg) and it keeps the room GlyphGap from the ink box's corner
    int n = 0, bad = 0;
    for (double sw = 19; sw <= 24; sw += 0.5)
        for (double sh = 15; sh <= 24; sh += 0.5)
        {
            if (!QualifiesOf(sw, sh)) { bad++; continue; }
            double leg = LegForOf(sw, sh, sw / 2 + 5.5, sh / 2 + 5.5);
            double clear = (sw - MenuMarkModel.InsetOf(sw, sh) - (sw / 2 + 5.5)) + (sh - MenuMarkModel.InsetOf(sw, sh) - (sh / 2 + 5.5)) - leg;
            n++;
            if (!(leg >= MenuMarkModel.MinShownLeg) || !(clear >= MenuMarkModel.GlyphGap - 1e-9)) bad++;
        }
    Check(bad == 0 && n > 100, $"for all {n} sizes from 19 x 15 (what the screen run measured) to 24 x 24 a notebook-panel button qualifies, shows at least a {MenuMarkModel.MinShownLeg} DIP triangle, and it keeps {MenuMarkModel.GlyphGap} (summed) from the 11 DIP glyph's ink box", $"{bad} sizes do not");
    var xamlText = File.ReadAllText(FindUp(Path.Combine("src", "Quill", "MainWindow.xaml")) ?? throw new FileNotFoundException("MainWindow.xaml"));
    foreach (var nm in new[] { "SearchBtn", "OrderBtn" })
        Check(Regex.IsMatch(xamlText, "x:Name=\"" + nm + "\" Padding=\"4,2\" Background=\"Transparent\" BorderThickness=\"0\""),
              $"{nm} is a transparent, borderless 4,2-padded button with an 11 DIP FontIcon: no plate edge for the 1 DIP inset to cross, and the least size is 19 wide");
}
Console.WriteLine();

// =====================================================================
// 3. THE COLOUR ON EVERY GROUND
// =====================================================================
const double FloorGate = 1.25;          // a LITERAL: a mutant that lowers PageTheme.MenuMarkFloor must not lower the gate with it
Check(PageTheme.MenuMarkFloor == FloorGate, "PageTheme.MenuMarkFloor is 1.25:1");
Console.WriteLine("== 3. ONE TOKEN, ON EVERY PAPER x BOTH APP THEMES x THEMESOURCE PAGE, ON FOUR GROUNDS ==");
Console.WriteLine("the ground classes: SHELL (PageTheme.Surface / OnSurface - the top bar, writing bar, notebook panel, gallery), PANEL (PageTheme.Panel /");
Console.WriteLine("OnPanel - Settings' ellipsis), BARS (PagePlate.Of(ground, Full) / PagePlate.Ink(ground) - the two code-built chrome bars), ACCENT (the");
Console.WriteLine("accent '+' in the notebook panel: PageTheme.Accent under white). Gated per (ground x paper x theme): the mark is 1.25:1..2.5:1 against the");
Console.WriteLine("plate (a quiet cue, not lost and not a second glyph - the owner's two pictures are 1.59 and 1.42), its L* is 20% (16% on a plate under L* 50) +- 4 of the way from the");
Console.WriteLine("plate's to the ink's - or, where 20% would be under the 1.25:1 floor (a mid-tone plate with a white ink), the least walk that reaches it -");
Console.WriteLine("it is not more saturated than the plate (channel spread <= the plate's + 3), and it is not the plate.");
Console.WriteLine();
var papers = Enum.GetValues<PaperKind>().Select(k => (Name: k.ToString(), Ground: GroundOf(k)))
                 .Append(("default page #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5)))
                 .ToArray();
var themeSources = new (string Name, Color? Shell)[]
{
    ("dark app theme (pinned #0F0E10)",  Color.FromArgb(255, 0x0F, 0x0E, 0x10)),
    ("light app theme (pinned #F7F6F1)", Color.FromArgb(255, 0xF7, 0xF6, 0xF1)),
    ("ThemeSource Page (shell = page)",  null),
};
var white = Color.FromArgb(255, 255, 255, 255);
var grounds = new (string Class, Func<Color, (Color Plate, Color Ink)> Of)[]
{
    ("shell", pg => (PageTheme.ShellPlate(PageTheme.IsDark), PageTheme.ShellInk(PageTheme.IsDark))),
    ("panel", pg => (PageTheme.PaneFill, PageTheme.PaneInk)),
    ("bars",  pg => (PagePlate.Of(pg, PagePlate.Full), PagePlate.Ink(pg))),
    ("accent", pg => (PageTheme.Accent, white)),
};
const double BandLo = 1.26, BandHi = 1.69;                  // LITERALS: the band the owner's two pictures set (1.42 and 1.61:1), not what PageTheme computes
var shellMarks = new HashSet<string>();
Check(Hex(PageTheme.ShellPlate(true)) == "#242225" && Hex(PageTheme.ShellPlate(false)) == "#FCFCFB",
      "the shell plates are the two the screen run read off the real bars (#242225 under the dark theme, #FCFCFB under the light one), not PageTheme.Surface");
Console.WriteLine("| ground | min ratio (where) | max ratio (where) | L* walk of the plate-to-ink distance, min..max | max spread over the plate | cases |");
Console.WriteLine("|---|---|---|---|---|---|");
foreach (var (cls, of) in grounds)
{
    double rmin = 99, rmax = 0, wmin = 99, wmax = -99; int smax = -99, cases = 0, bad = 0, floored = 0;
    string rminAt = "", rmaxAt = "";
    foreach (var (pname, pg) in papers)
        foreach (var (tname, shell) in themeSources)
        {
            PageTheme.SetGrounds(shell ?? pg, pg);
            var (plate, ink) = of(pg);
#if NEGATIVE_SURFACE
            var mark = cls == "shell" ? MarkOf(PageTheme.Surface, PageTheme.OnSurface)
                     : cls == "panel" ? PaneMarkOf(plate, ink)
                     : MarkOf(plate, ink);   // the first round: keyed to Surface, judged on the plate the button stands on
#else
            var mark = cls == "panel" ? PaneMarkOf(plate, ink) : MarkOf(plate, ink);
#endif
            if (cls == "shell") shellMarks.Add(Hex(mark));
            double ratio = Ratio(mark, plate);
            double lp = L(plate), li = L(ink), lm = L(mark);
            double mixP = PageTheme.MenuMarkMixOf(plate);
            double walk = Math.Abs(li - lp) < 1 ? mixP : (lm - lp) / (li - lp);
            int over = Spread(mark) - Spread(plate);
            cases++;
            if (ratio < rmin) { rmin = ratio; rminAt = $"{pname}, {tname}"; }
            if (ratio > rmax) { rmax = ratio; rmaxAt = $"{pname}, {tname}"; }
            wmin = Math.Min(wmin, walk); wmax = Math.Max(wmax, walk); smax = Math.Max(smax, over);
            string what = $"{cls} / {pname} / {tname}: plate {Hex(plate)} ink {Hex(ink)} mark {Hex(mark)}";
            bool floorBound = walk > mixP + 0.04;          // the plate's own walk was under the floor, so it went further
            if (floorBound) floored++;
            bool okRatio = ratio >= FloorGate - 0.005 && ratio <= 2.5;
            bool okWalk = floorBound ? (walk <= 0.70 && ratio <= FloorGate + 0.04)
                                     : Math.Abs(lm - (lp + (li - lp) * mixP)) <= 4.0;
            bool okSat = over <= 3;
            bool okDistinct = mark != plate;
            if (!okRatio) { Fail($"{what}: ratio {ratio:F2}:1 is outside {FloorGate}..2.5"); bad++; }
            if (cls == "shell" && (ratio < BandLo || ratio > BandHi)) { Fail($"{what}: the shell triangle is {ratio:F2}:1 on the real plate, outside the owner's {BandLo}..{BandHi}:1"); bad++; }
            if (!okWalk) { Fail($"{what}: L* {lm:F1} is not {mixP * 100:0}% of the way from {lp:F1} to {li:F1}"); bad++; }
            if (!okSat) { Fail($"{what}: the mark is {over} channel-levels MORE saturated than its plate"); bad++; }
            if (!okDistinct) { Fail($"{what}: the mark IS the plate"); bad++; }
        }
    Console.WriteLine($"| {cls} | {rmin:F2}:1 ({rminAt}) | {rmax:F2}:1 ({rmaxAt}) | {wmin * 100:F0}%..{wmax * 100:F0}% | {smax} | {cases} ({floored} floor-bound){(bad > 0 ? $"  <- {bad} FAIL" : "")} |");
}
Console.WriteLine();
Check(shellMarks.Count == 2, $"the shell triangle takes exactly TWO colours across 10 papers x 3 theme sources - the plate it stands on is the app theme's, not the page's (found {shellMarks.Count}: {string.Join(", ", shellMarks)})");
foreach (bool dk in new[] { true, false })
{
    // the real plate is an acrylic over whatever is behind the window: the mark, fixed, stays quiet over a plate a few L* either side
    var plate = PageTheme.ShellPlate(dk); var mk = MarkOf(plate, PageTheme.ShellInk(dk));
    double worstLo = 99, worstHi = 0;
    foreach (double dl in new[] { -4.0, -2, 0, 2, 4 })
    {
        var p2 = PageTheme.WithLightness(plate, Math.Clamp(L(plate) + dl, 0, 100));
        double r = Ratio(mk, p2); worstLo = Math.Min(worstLo, r); worstHi = Math.Max(worstHi, r);
    }
    Check(worstLo >= 1.2 && worstHi <= 1.8, $"{(dk ? "dark" : "light")} shell: the triangle {Hex(mk)} stays {worstLo:F2}..{worstHi:F2}:1 over a plate within 4 L* of {Hex(plate)} (gated 1.2..1.8)");
}
{
    // §63 review fix: PageTheme.MenuMark(plate, ink) must stay BYTE-IDENTICAL to main (189b6f4)
    // for the shell, accent and status-bar callers across all shipped papers and a plate sweep.
    static Color MainMenuMark(Color plate, Color ink)
    {
        plate = PageTheme.WithAlpha(plate, 255);
        double lp = PageTheme.Lightness(plate), li = PageTheme.Lightness(PageTheme.WithAlpha(ink, 255));
        static Color Cool(Color m) => Color.FromArgb(255, (byte)Math.Max(0, m.R - 1), m.G, (byte)Math.Min(255, m.B + 1));
        double mix = PageTheme.MenuMarkMixOf(plate);
        var mark = Cool(PageTheme.WithLightness(plate, lp + (li - lp) * mix));
        for (double t = mix + 0.01; t < 0.95 && PageTheme.Contrast(mark, plate) < 1.25; t += 0.01)
            mark = Cool(PageTheme.WithLightness(plate, lp + (li - lp) * t));
        return mark;
    }

    var defaultAccent = Color.FromArgb(255, 0xD9, 0x77, 0x57);
    var bpGround = GroundOf(PaperKind.Blueprint);
    var brGround = GroundOf(PaperKind.BrownPaper);
    var accHex = Hex(PageTheme.MenuMark(defaultAccent, white));
    var bpHex = Hex(PageTheme.MenuMark(PagePlate.Of(bpGround, PagePlate.Full), PagePlate.Ink(bpGround)));
    var brHex = Hex(PageTheme.MenuMark(PagePlate.Of(brGround, PagePlate.Full), PagePlate.Ink(brGround)));
    Check(accHex == "#F08C6C" && bpHex == "#4C97DC" && brHex == "#C18755",
          $"non-pane MenuMark exact spot-checks match main: accent '+' {accHex} (#F08C6C), Blueprint bars {bpHex} (#4C97DC), Brown Paper bars {brHex} (#C18755)");

    int callerPairs = 0, callerDiffs = 0;
    string firstCallerDiff = "";
    foreach (var (cls, of) in grounds)
    {
        if (cls == "panel") continue;
        foreach (var (pname, pg) in papers)
            foreach (var (tname, shell) in themeSources)
            {
                PageTheme.SetGrounds(shell ?? pg, pg);
                var (plate, ink) = of(pg);
                var got = PageTheme.MenuMark(plate, ink);
                var exp = MainMenuMark(plate, ink);
                callerPairs++;
                if (!got.Equals(exp))
                {
                    if (callerDiffs == 0) firstCallerDiff = $"{cls}/{pname}/{tname}: got {Hex(got)} want {Hex(exp)}";
                    callerDiffs++;
                }
            }
    }
    int sweepPairs = 0, sweepDiffs = 0;
    string firstSweepDiff = "";
    var sweepInks = new[] { PageTheme.ShellInk(true), PageTheme.ShellInk(false), white, PageTheme.InkOnLight, PageTheme.InkOnDark };
    for (int r = 0; r < 256; r += 15)
        for (int g = 0; g < 256; g += 15)
            for (int b = 0; b < 256; b += 15)
            {
                var plate = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                foreach (var ink in sweepInks.Append(PagePlate.Ink(plate)))
                {
                    var got = PageTheme.MenuMark(plate, ink);
                    var exp = MainMenuMark(plate, ink);
                    sweepPairs++;
                    if (!got.Equals(exp))
                    {
                        if (sweepDiffs == 0) firstSweepDiff = $"plate {Hex(plate)} ink {Hex(ink)}: got {Hex(got)} want {Hex(exp)}";
                        sweepDiffs++;
                    }
                }
            }
    Check(callerDiffs == 0 && sweepDiffs == 0,
          $"PageTheme.MenuMark is byte-identical to main across all {callerPairs} shell/bars/accent caller states and {sweepPairs:N0} swept (plate, ink) pairs",
          callerDiffs > 0 ? firstCallerDiff : firstSweepDiff);
}
Console.WriteLine("  reported, not gated: the 'accent' row assumes the stock accent button's white ink on PageTheme.Accent (#D97757 by default); WinUI's");
Console.WriteLine("  AccentButtonStyle also picks a darker accent shade in a light theme and a lighter one in a dark theme, which the screen run can see.");
Console.WriteLine();

// =====================================================================
// 4. THE SITES: every flyout-owning button, marked or excluded with a reason
// =====================================================================
Console.WriteLine("== 4. THE SITES: EVERY BUTTON THAT OPENS A DROPDOWN IS MARKED OR EXCLUDED WITH A REASON ==");
var xamlPath = FindUp(Path.Combine("src", "Quill", "MainWindow.xaml")) ?? throw new FileNotFoundException("MainWindow.xaml");
var xdoc = XDocument.Load(xamlPath);
XNamespace xns = "http://schemas.microsoft.com/winfx/2006/xaml";
var owners = new List<(string Name, string Type, XElement El)>();
foreach (var el in xdoc.Descendants())
{
    if (!el.Name.LocalName.EndsWith(".Flyout", StringComparison.Ordinal)) continue;
    var parent = el.Parent!;
    string name = (string?)parent.Attribute(xns + "Name") ?? "(unnamed " + ((string?)parent.Attribute("ToolTipService.ToolTip") ?? "?") + ")";
    owners.Add((name, parent.Name.LocalName, parent));
}
Console.WriteLine($"  MainWindow.xaml: {owners.Count} elements own a Flyout property: " + string.Join(", ", owners.Select(o => o.Name)));

// the table of decisions. Marked XAML sites carry MenuMark.Attach in MainWindow.AttachMenuMarks.
var markedXaml = new[]
{
    "TopBarAppMenuBtn", "ShapeBtn", "BtnAi", "PageSettingsBtn", "ExportBtn", "TextColourBtn", "HighlightBtn", "SymbolBtn",
    "SearchBtn", "OrderBtn", "AddMenuBtn", "GalleryAppMenuBtn",
};
const string ClickOpened = "GallerySearchBtn";            // opens SearchBtn's flyout from its Click
var excludedXaml = new Dictionary<string, string>
{
    ["ZoomBtn"] = "a DropDownButton: wide (a 34 DIP readout and its chevron, about 75 x 30) and it ALREADY carries WinUI's own drop-down chevron; not square",
};
var excludedText = new Dictionary<string, string>
{
    ["GallerySaveBtn"] = "Content=\"Save...\": a text button, not square; opens its menu from Click (ShowAt)",
    ["CalcConstBtn"] = "Content=\"Const\": a text button, not square; opens its menu from Click (ShowAt)",
};

var main = CodeOf("src", "Quill", "MainWindow.xaml.cs");
var bars = CodeOf("src", "Quill", "Controls", "ChromeBars.cs");
var settings = CodeOf("src", "Quill", "Controls", "SettingsWindow.cs");
var chromeUi = CodeOf("src", "Quill", "Controls", "ChromeUi.cs");

var attached = markedXaml.Concat(new[] { ClickOpened, "GalleryAddBtn" /* 76.9: the gallery's +, opens its menu from Click */ }).ToList();
#if NEGATIVE_DROP
attached.RemoveAt(3);               // the control: one site is one short
#endif

// 4a. every Flyout owner in the XAML is accounted for
foreach (var o in owners)
{
    bool known = attached.Contains(o.Name) || excludedXaml.ContainsKey(o.Name);
    Check(known, $"XAML flyout owner '{o.Name}' ({o.Type}) is marked or excluded with a reason",
          "a button that opens a dropdown was added without deciding on its triangle: mark it in AttachMenuMarks or exclude it here with a reason");
}
foreach (var n in markedXaml)
    Check(owners.Any(o => o.Name == n), $"marked site '{n}' still owns a Flyout in the XAML");
foreach (var (n, why) in excludedXaml)
    Check(owners.Any(o => o.Name == n), $"excluded site '{n}' still owns a Flyout in the XAML ({why})");

// 4b. the marked ones are not round and not explicitly non-square
foreach (var n in markedXaml)
{
    var o = owners.First(x => x.Name == n).El;
    string? cr = (string?)o.Attribute("CornerRadius"), ws = (string?)o.Attribute("Width"), hs = (string?)o.Attribute("Height");
    bool round = cr != null && double.TryParse(cr.Split(',')[0], out var r) && ws != null && double.TryParse(ws, out var w0) && r >= w0 / 2;
    Check(!round, $"'{n}' is not a round button");
    if (ws != null && hs != null && double.TryParse(ws, out var w1) && double.TryParse(hs, out var h1))
        Check(MenuMarkModel.Qualifies(w1, h1), $"'{n}' has an explicit {w1} x {h1} box that is square");
}
Check(Regex.IsMatch(File.ReadAllText(xamlPath), "x:Name=\"GallerySaveBtn\"[^>]*Content=\"Save…\""), "GallerySaveBtn is a text button ('Save...')");
Check(Regex.IsMatch(File.ReadAllText(xamlPath), "x:Name=\"CalcConstBtn\"\\s+Content=\"Const\""), "CalcConstBtn is a text button ('Const')");

// 4c. a pin per XAML site, in AttachMenuMarks, and the count
Console.WriteLine();
Console.WriteLine("  pins (a pin catches deletion and gross edits only; the screen run is the wiring gate):");
foreach (var n in attached)
{
    string grounds2 = n == "AddMenuBtn" ? "AccentGrounds" : "ShellGrounds";
    var (ok, why) = PinIn(main, "private void AttachMenuMarks()", $"MenuMark.Attach({n}, {grounds2});");
    Check(ok, $"AttachMenuMarks marks {n} on {grounds2}", why);
}
int attachCount = Count(main, "MenuMark.Attach(");
Check(attachCount == attached.Count, $"MainWindow carries exactly {attached.Count} MenuMark.Attach calls (found {attachCount}) - one per marked XAML site",
      "a site gained or lost its triangle without the table above");
{
    var (ok, why) = PinIn(main, "public MainWindow()", "AttachMenuMarks();");
    Check(ok, "the constructor calls AttachMenuMarks", why);
}
{
    var (ok, why) = PinIn(main, "private static (Color Plate, Color Ink) ShellGrounds()", "(PageTheme.ShellPlate(PageTheme.IsDark), PageTheme.ShellInk(PageTheme.IsDark));");
    Check(ok, "the shell sites are coloured from the plate the shell button stands on, PageTheme.ShellPlate / ShellInk by the app theme (B1a)", why);
    var (ok0, why0) = AbsentIn(main, "private static (Color Plate, Color Ink) ShellGrounds()", "PageTheme.Surface", "PageTheme.OnSurface");
    Check(ok0, "ShellGrounds no longer reads PageTheme.Surface / OnSurface, which are the PAGE's tones under ThemeSource Page (the first round: 1.96:1, 2.49:1, 8.8:1)", why0);
    var (ok2, why2) = PinIn(main, "private static (Color Plate, Color Ink) AccentGrounds()", "(PageTheme.Accent, Colors.White);");
    Check(ok2, "the accent '+' is coloured from PageTheme.Accent under white", why2);
}

// 4d. the code-built sites
Console.WriteLine();
Console.WriteLine("  code-built sites:");
{
    var (ok, why) = PinIn(bars, "private void Build()", "var ai = BarButton(Icons.Ai,", "() => { }, menu: true);", "ai.Flyout = _h.AiMenu();",
                          "BarMenuButton(Icons.Import, \"Import\", Dress(BuildImportMenu()))");
    Check(ok, "ChromeBars: the AI button is built with menu: true and carries the flyout; Import is a BarMenuButton", why);
    var (ok2, why2) = PinIn(bars, "private Button BarMenuButton(string geometry, string tip, FlyoutBase flyout)", "BarButton(geometry, tip, () => { }, menu: true);", "b.Flyout = flyout;");
    Check(ok2, "ChromeBars.BarMenuButton builds its button with menu: true", why2);
    var (ok3, why3) = PinIn(bars, "private Button BarButton(string geometry, string tip, Action click, bool stroked = false, bool menu = false)", "Bare(Slot(art, tip, underline: false, menu: menu), tip);");
    Check(ok3, "ChromeBars.BarButton hands menu to Slot", why3);
    var (ok4, why4) = PinIn(bars, "private Grid Slot(FrameworkElement? art, string tip, bool underline, bool menu = false)",
                            "cell.Children.Add(art);", "if (menu)", "MenuMark.OnPlate(Metrics.IconPitch, Metrics.GroundDiameter,",
                            "PageTheme.MenuMark(PagePlate.Of(PageGround(), PagePlate.Full), BarInk())", "if (underline)");
    Check(ok4, "ChromeBars.Slot draws the triangle on the PLATE, after the glyph, coloured by PageTheme.MenuMark over the page-keyed plate and ink", why4);
    Check(Count(bars, "menu: true") == 2, "ChromeBars has exactly 2 'menu: true' call sites (the AI button, and BarMenuButton which builds Import)", $"found {Count(bars, "menu: true")}");
    var (ok5, why5) = PinIn(settings, "private UIElement BuildArtboard()", "more.Flyout = flyout;", "MenuMark.Attach(more, () => (PageTheme.PaneFill, PageTheme.PaneInk), onPane: true);", "chips.Children.Add(more);");
    Check(ok5, "SettingsWindow: the page-size ellipsis is marked on PaneFill / PaneInk via onPane: true (PageTheme.PaneMenuMark)", why5);
}

// 4e. every `.Flyout =` assignment and every ShowAt in the source is known
var srcRoot = Path.GetDirectoryName(Path.GetDirectoryName(xamlPath))!;     // src
var csFiles = Directory.EnumerateFiles(srcRoot, "*.cs", SearchOption.AllDirectories)
    .Where(f => !f.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar) && !f.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar)).ToList();
var assigns = new SortedSet<string>();
var showAt = new SortedDictionary<string, int>();
foreach (var f in csFiles)
{
    string code = Code(File.ReadAllText(f));
    foreach (Match m in Regex.Matches(code, @"(\w+)\.Flyout=(?!=)"))
        assigns.Add(Path.GetFileName(f) + ":" + m.Groups[1].Value);
    int n = Regex.Matches(code, @"\.ShowAt\(").Count;
    if (n > 0) showAt[Path.GetFileName(f)] = n;
}
var expectAssigns = new SortedSet<string> { "ChromeBars.cs:ai", "ChromeBars.cs:b", "ChromeUi.cs:b", "SettingsWindow.cs:more" };
Check(assigns.SetEquals(expectAssigns), "the `.Flyout = ...` assignments in the source are exactly: " + string.Join(", ", expectAssigns),
      "found: " + string.Join(", ", assigns) + " - a button gained a flyout in code: mark it or exclude it with a reason");
Console.WriteLine("    ChromeBars:ai (marked, menu: true), ChromeBars:b (BarMenuButton: Import, marked), SettingsWindow:more (marked),");
Console.WriteLine("    ChromeUi:b (IconMenuButton: a ROUND button - CornerRadius box/2 - with no caller; out of scope)");
{
    var (ok, why) = PinIn(chromeUi, "public static Button IconButton(", "CornerRadius = new CornerRadius(box / 2),");
    Check(ok, "ChromeUi.IconButton (what IconMenuButton builds) is a round button, so it carries no triangle", why);
    int callers = csFiles.Sum(f => Count(Code(File.ReadAllText(f)), "IconMenuButton("));
    Check(callers == 1, "ChromeUi.IconMenuButton has no caller (its own definition is the one occurrence)", $"{callers} occurrences: a use needs a decision");
}
var expectShowAt = new SortedDictionary<string, int> { ["ChromeBars.cs"] = 2 /* §76.2: the three lines, a menu mark by themselves; §76.4: a Precision value or the grid's row, words and not a square */, ["InkSurface.cs"] = 1, ["MainWindow.Gallery.cs"] = 2 /* 76.9: the group and sort plates, words and not a square; the menu of new things, from the + (marked) and from the pill's own chevron */, ["MainWindow.xaml.cs"] = 9, ["PenBar.cs"] = 1, ["ToolWheel.cs"] = 5 };
Check(showAt.Count == expectShowAt.Count && showAt.All(kv => expectShowAt.TryGetValue(kv.Key, out var e) && e == kv.Value),
      "the ShowAt calls are the reviewed ones: " + string.Join(", ", expectShowAt.Select(kv => $"{kv.Key} x{kv.Value}")),
      "found: " + string.Join(", ", showAt.Select(kv => $"{kv.Key} x{kv.Value}")));
Console.WriteLine("    reviewed: InkSurface x1 the canvas right-click menu; PenBar x1 the colour picker of the pen settings; ToolWheel x5 the ROUND dial's");
Console.WriteLine("    own flyouts, and the same ones beside a cell of the pen bar (§76.6); MainWindow x9: the notebook tree and canvas right-click menus, the comment and ruler flyouts, the gallery search (GallerySearchBtn,");
Console.WriteLine("    marked) and Ctrl+F opening SearchBtn's flyout, GallerySaveBtn and CalcConstBtn (text buttons, excluded). ContextFlyouts (pens, the eraser chip,");
Console.WriteLine("    cards, pages) open on right-click, not on click: no triangle.");
Console.WriteLine();
Console.WriteLine($"  THE LIST: {attached.Count + 3} buttons are WIRED to carry the triangle ({attached.Count} in MainWindow.xaml incl. GallerySearchBtn, 3 built in code: ChromeBars AI,");
Console.WriteLine($"  ChromeBars Import, Settings' ellipsis); {excludedXaml.Count + excludedText.Count + 1} are excluded with a reason (ZoomBtn, GallerySaveBtn, CalcConstBtn, ChromeUi.IconMenuButton).");
Console.WriteLine("  WIRED is not SHOWN: a wired button shows one only when its MEASURED size qualifies (MenuMarkModel.Qualifies: a shorter side of 12 DIP or more and at most 1.6:1) and its");
Console.WriteLine("  glyph leaves room for at least a 3 DIP leg (MenuMarkModel.LegFor). Since the screen run of d321298 (orchestrator default 12, owner may overrule) that takes in Search and Order");
Console.WriteLine("  (19 x 15), Highlight (47.5 x 32), the gallery app menu (40 x 29) and search (38 x 27) and the accent '+' (34 x 22), which showed none; the Zoom button (66 x 30, its own");
Console.WriteLine("  chevron) and the text buttons stay out. 1.6 is the builders' own number: between the + (1.55) and the text buttons (1.88).");
Console.WriteLine();

// =====================================================================
// 5. THE WRAP: what MenuMark.cs does to a button, pinned as one contiguous run each
// =====================================================================
Console.WriteLine("== 5. THE WRAP (MenuMark.cs): the size rule, the zeroed padding, the corner, the click-through ==");
Console.WriteLine("  The reviewer's first-round mutants T7 (the size rule skipped), T12 (the button's padding left on, so every wrapped button changes size) and T9");
Console.WriteLine("  (the triangle hit-testable) edited MenuMark.cs and survived because nothing read it. Each is now one contiguous needle: a statement slipped into");
Console.WriteLine("  the run, a deletion or a rewording fails it. A pin proves no wiring - whether the wrapped buttons keep their size is for the maximized screen run.");
{
    string wrapSrc = Src("src", "Quill", "Controls", "MenuMark.cs").Replace("\r\n", "\n");
#if NEGATIVE_STRETCH
    wrapSrc = wrapSrc.Replace("b.HorizontalContentAlignment = HorizontalAlignment.Stretch;", "").Replace("b.VerticalContentAlignment = VerticalAlignment.Stretch;", "");
#endif
#if NEGATIVE_WRAP
    wrapSrc = wrapSrc.Replace("bool show = MenuMarkModel.Qualifies(w, h);", "bool show = true;")
                     .Replace("        b.Padding = new Thickness(0);\n", "")
                     .Replace("new Polygon { IsHitTestVisible = false,", "new Polygon { IsHitTestVisible = true,");
#endif
    var wrap = Code(wrapSrc);
    var wpins = new (string What, string Sig, string[] Needles)[]
    {
        ("Wrap moves the button's padding onto its content as a margin, centres it, then ZEROES the button's own padding before the triangle joins (T12)",
            "private static void Wrap(Button b, Mark mark)",
            new[] { "var pad = b.Padding;", "fe.Margin = new Thickness(fe.Margin.Left + pad.Left, fe.Margin.Top + pad.Top, fe.Margin.Right + pad.Right, fe.Margin.Bottom + pad.Bottom);",
                    "host.Children.Add(inner); b.Padding = new Thickness(0); host.Children.Add(tri);" }),
        ("Wrap lets the host FILL the button: Stretch on both content alignments before the content is set, or the triangle lands in the content box's corner, 4 to 12 DIP in (B1b)",
            "private static void Wrap(Button b, Mark mark)",
            new[] { "b.HorizontalContentAlignment = HorizontalAlignment.Stretch; b.VerticalContentAlignment = VerticalAlignment.Stretch; b.Content = host;" }),
        ("Fit measures the glyph: the ink corner of the content, the model's LegFor over it, hidden at 0, the margin by MarginFor",
            "private static (double Right, double Bottom) InkCorner(Button b, UIElement inner)",
            new[] { "fe.TransformToVisual(b).TransformPoint(new Point(0, 0));", "return MenuMarkModel.InkCorner(tl.X, tl.Y, fe.ActualWidth, fe.ActualHeight, fe is TextBlock or FontIcon);" }),
        ("Wrap's Fit decides on the MEASURED size through MenuMarkModel.Qualifies, takes the leg from MenuMarkModel.Leg, and shows or collapses the triangle by it (T7)",
            "private static void Wrap(Button b, Mark mark)",
            new[] { "double w = b.ActualWidth, h = b.ActualHeight; bool show = MenuMarkModel.Qualifies(w, h); double leg = 0; if (show) { var (inkR, inkB) = InkCorner(b, inner); leg = MenuMarkModel.LegFor(w, h, inkR, inkB); show = leg > 0; } if (show) { double inset = MenuMarkModel.InsetOf(w, h); if (tri.Width != leg) { Resize(tri, leg); } tri.Margin = new Thickness(0, 0, MenuMarkModel.MarginFor(inset, b.BorderThickness.Right), MenuMarkModel.MarginFor(inset, b.BorderThickness.Bottom)); } tri.Visibility = show ? Visibility.Visible : Visibility.Collapsed;",
                    "b.SizeChanged += (_, _) => Fit(); if (inner is FrameworkElement glyph) glyph.SizeChanged += (_, _) => Fit();" }),
        ("the triangle is drawn geometry that a click goes through (T9) and stands in the bottom-right corner, MenuMarkModel.Inset in",
            "private static Polygon Triangle(double leg)",
            new[] { "var tri = new Polygon { IsHitTestVisible = false, Width = leg, Height = leg };" }),
        ("Attach puts it bottom-right with the model's inset, collapsed until the first Fit",
            "public static bool Attach(Button b, Func<(Color Plate, Color Ink)> grounds, bool onPane = false)",
            new[] { "tri.HorizontalAlignment = HorizontalAlignment.Right; tri.VerticalAlignment = VerticalAlignment.Bottom; tri.Margin = new Thickness(0, 0, MenuMarkModel.Inset, MenuMarkModel.Inset); tri.Visibility = Visibility.Collapsed;" }),
        ("Attach waits for Loaded before it wraps (the styled padding is the one moved), and a second Attach only swaps the colour source",
            "public static bool Attach(Button b, Func<(Color Plate, Color Ink)> grounds, bool onPane = false)",
            new[] { "if (_marks.TryGetValue(b, out var again)) { again.Grounds = grounds; again.OnPane = onPane; again.Tint(); return true; }", "if (b.IsLoaded) Wrap(b, mark);", "b.Loaded += once;" }),
        ("the triangle is tinted by PageTheme.PaneMenuMark on panes and PageTheme.MenuMark everywhere else",
            "public void Tint()",
            new[] { "var (plate, ink) = Grounds(); Shape.Fill = new SolidColorBrush(OnPane ? PageTheme.PaneMenuMark(plate, ink) : PageTheme.MenuMark(plate, ink));" }),
    };
    foreach (var (what, sig, needles) in wpins)
    {
        // the Mark class's Tint is a member of a nested class; Member() finds it by signature all the same
        var (ok, why) = PinIn(wrap, sig, needles);
        Check(ok, what, why);
    }
    Check(Count(wrap, "IsHitTestVisible = true") == 0 && Count(wrap, "IsHitTestVisible = false") == 1,
          "MenuMark.cs makes exactly one element and it is click-through (no IsHitTestVisible = true anywhere)");
}
Console.WriteLine();

if (failed)
{
    Console.WriteLine("RESULT: FAILED");
    Console.Error.WriteLine("MenuMarkProof FAILED - see the FAIL lines above.");
    return 1;
}
Console.WriteLine("RESULT: PASS");
return 0;
