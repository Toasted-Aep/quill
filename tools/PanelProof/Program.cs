using Quill.Controls;
using Quill.Services;
using Windows.UI;

// =====================================================================
// §27's numbers, measured against the SHIPPED arithmetic.
// =====================================================================

static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
static double L(Color c) => PageTheme.Lightness(c);
static double Ratio(Color a, Color b) => PagePlate.Contrast(a, b);

// Composite an alpha mark onto its ground - a muted ink is not a colour, it is
// an alpha, and its contrast has to be measured on what it actually resolves to.
//
// THIS USED TO BE THIS FILE'S OWN COPY of the arithmetic. The whole point of
// this project is that it links the shipping source rather than transcribing
// it, and a harness carrying its own second implementation of a formula it is
// checking is the same defect §30.6 caught here in another form. It now calls
// PageTheme's, which is what the app composites with.
static Color Over(Color mark, Color ground) => PageTheme.Over(mark, ground);

// Job 3: THE ACCEPTANCE GATE. Section 2 sets this when a SHIPPED paper's
// muted caption ink drops under PagePlate.MarkFloor on its own panel, and the
// process exits non-zero at the bottom of this file. Everything above that
// line used to only ever print "UNDER THE FLOOR" - readable in a scrollback
// nobody was tailing, and indistinguishable at a glance from every other line
// this file prints. A run that changes PanelT, PanelSeparation, a base grey
// or the muted alpha and pushes any shipped paper under the floor now fails
// the run, not just the transcript.
bool panelProofFailed = false;

var papers = new (string Name, PaperKind Kind)[]
{
    ("Plain White",  PaperKind.PlainWhite),
    ("Transparent",  PaperKind.Transparent),
    ("Crumpled",     PaperKind.Crumpled),
    ("Lightweight",  PaperKind.Lightweight),
    ("Heavyweight",  PaperKind.Heavyweight),
    ("Rippled",      PaperKind.Rippled),
    ("Blueprint",    PaperKind.Blueprint),
    ("Brown Paper",  PaperKind.BrownPaper),
    ("Darkprint",    PaperKind.Darkprint),
};

static Color GroundOf(PaperKind k)
{
    var (r, g, b) = PaperGrain.GroundRgb(k);
    return Color.FromArgb(255, r, g, b);
}

var extra = new (string Name, Color Ground)[]
{
    ("custom default #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5)),
    ("OLED black #000000",     Color.FromArgb(255, 0x00, 0x00, 0x00)),
    ("pinned dark #0F0E10",    Color.FromArgb(255, 0x0F, 0x0E, 0x10)),
    ("pinned light #F7F6F1",   Color.FromArgb(255, 0xF7, 0xF6, 0xF1)),
    // Read, not retyped: these two used to be a byte-for-byte copy of
    // PagePlate's own base greys, so a future change to either constant would
    // have kept probing the OLD collapse point instead of the shipped one.
    ($"mid grey (LightBase) {Hex(PagePlate.LightBase)}", PagePlate.LightBase),
    ($"mid grey (DarkBase) {Hex(PagePlate.DarkBase)}",   PagePlate.DarkBase),
};

Console.WriteLine($"PanelT = {PagePlate.PanelT:F2}   PanelSeparation = {PagePlate.PanelSeparation:F1} L*   MarkFloor = {PagePlate.MarkFloor:F1}:1");
Console.WriteLine();

// ---- 1. why t = 0.30: the sweep the constant was chosen off -----------
Console.WriteLine("== 1. t sweep: worst separation over the nine shipped papers, clamp DISABLED ==");
Console.WriteLine("   t     worst dL*   paper");
for (double t = 0.50; t >= 0.09; t -= 0.05)
{
    double worst = double.MaxValue; string who = "";
    foreach (var (name, kind) in papers)
    {
        var g = GroundOf(kind);
        double d = Math.Abs(L(PagePlate.Panel(g, t, 0.0)) - L(g));
        if (d < worst) { worst = d; who = name; }
    }
    Console.WriteLine($"  {t:F2}    {worst,7:F2}    {who}{(worst >= PagePlate.PanelSeparation ? "   <= clears the floor" : "")}");
}
// the exact crossing, to two decimals
{
    double lo = 0.0, hi = 1.0;
    for (int i = 0; i < 60; i++)
    {
        double mid = (lo + hi) / 2, worst = double.MaxValue;
        foreach (var (_, kind) in papers)
        {
            var g = GroundOf(kind);
            worst = Math.Min(worst, Math.Abs(L(PagePlate.Panel(g, mid, 0.0)) - L(g)));
        }
        if (worst >= PagePlate.PanelSeparation) lo = mid; else hi = mid;
    }
    Console.WriteLine($"  largest t whose worst shipped-paper gap still clears {PagePlate.PanelSeparation:F1} L*: t = {lo:F3}");
}
Console.WriteLine();

// ---- 2. the nine papers, shipped constants ---------------------------
Console.WriteLine("== 2. THE NINE SHIPPED PAPERS, at the shipped constants ==");
Console.WriteLine("| paper | ground | L* | base | panel | L* | sep dL* | clamp | ink | ink:panel | muted:panel |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|");
// The alpha is READ from the shipped token, not retyped here: this file
// links PageTheme.cs so its numbers are the ones the app uses, and a
// hardcoded copy defeated exactly that - it went on reporting 140 after
// PageTheme.Apply had been raised to 143, which is the harness failing in
// the same way as the code it checks.
int mutedAlpha = PageTheme.OnPanelMuted.A;
double worstSep = double.MaxValue, worstInk = double.MaxValue, worstMuted = double.MaxValue;
string worstSepWho = "", worstInkWho = "", worstMutedWho = "";
foreach (var (name, kind) in papers)
{
    var g = GroundOf(kind);
    var panel = PagePlate.Panel(g);
    var raw = PagePlate.Panel(g, PagePlate.PanelT, 0.0);
    bool clamped = !panel.Equals(raw);
    var ink = PagePlate.PanelInk(panel);
    var muted = Over(Color.FromArgb((byte)mutedAlpha, ink.R, ink.G, ink.B), panel);
    double sep = Math.Abs(L(panel) - L(g));
    double ri = Ratio(ink, panel), rm = Ratio(muted, panel);
    if (sep < worstSep) { worstSep = sep; worstSepWho = name; }
    if (ri < worstInk) { worstInk = ri; worstInkWho = name; }
    if (rm < worstMuted) { worstMuted = rm; worstMutedWho = name; }
    Console.WriteLine($"| {name} | `{Hex(g)}` | {L(g):F2} | {(PagePlate.BaseIsDark(g) ? "**dark**" : "light")} | " +
                      $"`{Hex(panel)}` | {L(panel):F2} | {sep:F2} | {(clamped ? "**fired**" : "-")} | " +
                      $"`{Hex(ink)}` | {ri:F2}:1 | {rm:F2}:1 |");
}
Console.WriteLine();
Console.WriteLine($"  worst separation      : {worstSep:F2} L*  ({worstSepWho})   floor {PagePlate.PanelSeparation:F1}" +
                  $"   {(worstSep >= PagePlate.PanelSeparation ? "PASS" : "**UNDER THE FLOOR**")}");
Console.WriteLine($"  worst ink:panel       : {worstInk:F2}:1  ({worstInkWho})    floor {PagePlate.MarkFloor:F1}:1" +
                  $"   {(worstInk >= PagePlate.MarkFloor ? "PASS" : "**UNDER THE FLOOR**")}");
// The MUTED variant is reported against the same floor and NOT quietly. §27's
// sweep (section 4) reaches 2.726:1 on an arbitrary page colour, which is a
// different question from what the SHIPPED papers do - so this line answers the
// shipped question on its own, and says so when it fails.
Console.WriteLine($"  worst muted:panel     : {worstMuted:F2}:1  ({worstMutedWho})    floor {PagePlate.MarkFloor:F1}:1" +
                  $"   {(worstMuted >= PagePlate.MarkFloor ? "PASS" : "**UNDER THE FLOOR - see §27's flag**")}");
foreach (var (name, kind) in papers)
{
    var g = GroundOf(kind);
    var panel = PagePlate.Panel(g);
    var ink = PagePlate.PanelInk(panel);
    double rm = Ratio(Over(Color.FromArgb((byte)mutedAlpha, ink.R, ink.G, ink.B), panel), panel);
    if (rm < PagePlate.MarkFloor)
        Console.WriteLine($"      FLAG: {name} muted-on-panel {rm:F3}:1 is under {PagePlate.MarkFloor:F1}:1");
}
if (worstMuted < PagePlate.MarkFloor)
{
    // Job 3: the loud half of the flag. Everything below this line is still
    // diagnostic text; this is the one line that makes the run itself fail.
    panelProofFailed = true;
    // What it would take, so the flag is actionable rather than just alarming.
    // OnPanelMuted is OnPanel at alpha `mutedAlpha` - PageTheme.Apply sets it -
    // and that figure is read above, not retyped here, for the same reason the
    // whole file links PageTheme.cs instead of copying it: a hardcoded "140"
    // sat in this very line after PageTheme.Apply had already moved the alpha
    // to 143, and went on reporting the old number silently. `need` below is
    // the smallest alpha that clears the floor on every shipped paper. NOT
    // applied: it is a visual weight decision about secondary text and it
    // belongs to the user, not to the harness.
    int need = mutedAlpha;
    for (int alpha = mutedAlpha; alpha <= 255; alpha++)
    {
        double lo2 = double.MaxValue;
        foreach (var (_, kind) in papers)
        {
            var g = GroundOf(kind);
            var panel = PagePlate.Panel(g);
            var ink = PagePlate.PanelInk(panel);
            lo2 = Math.Min(lo2, Ratio(Over(Color.FromArgb((byte)alpha, ink.R, ink.G, ink.B), panel), panel));
        }
        if (lo2 >= PagePlate.MarkFloor) { need = alpha; break; }
    }
    Console.WriteLine($"      the muted alpha is {mutedAlpha} (PageTheme.Apply); {need} is the smallest that clears " +
                      $"{PagePlate.MarkFloor:F1}:1 on all nine. NOT APPLIED - see §27's flag.");
}
Console.WriteLine();

// ---- 3. the other grounds a user can reach ---------------------------
Console.WriteLine("== 3. THE OTHER GROUNDS A USER CAN REACH ==");
Console.WriteLine("| ground | L* | base | panel | sep dL* | clamp | ink:panel | muted:panel |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
foreach (var (name, g) in extra)
{
    var panel = PagePlate.Panel(g);
    var raw = PagePlate.Panel(g, PagePlate.PanelT, 0.0);
    var ink = PagePlate.PanelInk(panel);
    var muted = Over(Color.FromArgb((byte)mutedAlpha, ink.R, ink.G, ink.B), panel);
    Console.WriteLine($"| {name} | {L(g):F2} | {(PagePlate.BaseIsDark(g) ? "dark" : "light")} | `{Hex(panel)}` | " +
                      $"{Math.Abs(L(panel) - L(g)):F2} | {(panel.Equals(raw) ? "-" : "**fired**")} | " +
                      $"{Ratio(ink, panel):F2}:1 | {Ratio(muted, panel):F2}:1 |");
}
Console.WriteLine();

// ---- 4. the whole gamut ----------------------------------------------
Console.WriteLine("== 4. EVERY PAGE COLOUR IN sRGB, step 3 ==");
{
    double minSep = double.MaxValue, minInk = double.MaxValue, minMuted = double.MaxValue;
    Color sepAt = default, inkAt = default, mutedAt = default;
    long clamped = 0, total = 0;
    for (int r = 0; r < 256; r += 3)
        for (int gg = 0; gg < 256; gg += 3)
            for (int b = 0; b < 256; b += 3)
            {
                var g = Color.FromArgb(255, (byte)r, (byte)gg, (byte)b);
                var panel = PagePlate.Panel(g);
                var raw = PagePlate.Panel(g, PagePlate.PanelT, 0.0);
                if (!panel.Equals(raw)) clamped++;
                total++;
                double sep = Math.Abs(L(panel) - L(g));
                if (sep < minSep) { minSep = sep; sepAt = g; }
                var ink = PagePlate.PanelInk(panel);
                double ri = Ratio(ink, panel);
                if (ri < minInk) { minInk = ri; inkAt = g; }
                var muted = Over(Color.FromArgb((byte)mutedAlpha, ink.R, ink.G, ink.B), panel);
                double rm = Ratio(muted, panel);
                if (rm < minMuted) { minMuted = rm; mutedAt = g; }
            }
    Console.WriteLine($"  colours swept          : {total:N0}");
    Console.WriteLine($"  clamp fired on         : {clamped:N0}  ({100.0 * clamped / total:F2}%)");
    Console.WriteLine($"  worst separation       : {minSep:F2} L*  at page {Hex(sepAt)}");
    Console.WriteLine($"  worst ink:panel        : {minInk:F3}:1  at page {Hex(inkAt)} -> panel {Hex(PagePlate.Panel(inkAt))}");
    Console.WriteLine($"  worst muted:panel      : {minMuted:F3}:1  at page {Hex(mutedAt)} -> panel {Hex(PagePlate.Panel(mutedAt))}");
}
Console.WriteLine();

// ---- 5. THE DEFECT, and what the old code did ------------------------
Console.WriteLine("== 5. THE MARK THAT WAS WRONG: PageTheme.OnSurface on the new panel ==");
Console.WriteLine("   Every panel mark used to be OnSurface, which is picked by the SHELL's");
Console.WriteLine("   luminance. These are the four shells a default install can be in, each");
Console.WriteLine("   over Plain White paper - the user's own case first.");
Console.WriteLine();
var shells = new (string Name, Color G)[]
{
    ("pinned dark  #0F0E10", Color.FromArgb(255, 0x0F, 0x0E, 0x10)),
    ("OLED black   #000000", Color.FromArgb(255, 0x00, 0x00, 0x00)),
    ("pinned light #F7F6F1", Color.FromArgb(255, 0xF7, 0xF6, 0xF1)),
    ("page = paper (Blueprint)", GroundOf(PaperKind.Blueprint)),
};
Console.WriteLine("| shell | page | panel | old mark (OnSurface) | old ratio | new mark (OnPanel) | new ratio |");
Console.WriteLine("|---|---|---|---|---|---|---|");
foreach (var (sname, sg) in shells)
    foreach (var (pname, kind) in new[] { ("Plain White", PaperKind.PlainWhite), ("Darkprint", PaperKind.Darkprint) })
    {
        var pg = GroundOf(kind);
        PageTheme.SetGrounds(sg, pg);
        var old = PageTheme.Luminance(sg) < 0.5 ? PageTheme.InkOnDark : PageTheme.InkOnLight;
        Console.WriteLine($"| {sname} | {pname} | `{Hex(PageTheme.Panel)}` | `{Hex(old)}` | " +
                          $"**{Ratio(old, PageTheme.Panel):F2}:1** | `{Hex(PageTheme.OnPanel)}` | " +
                          $"{Ratio(PageTheme.OnPanel, PageTheme.Panel):F2}:1 |");
    }
Console.WriteLine();

// ---- 6. PageTheme's own wiring ---------------------------------------
Console.WriteLine("== 6. PageTheme wiring ==");
PageTheme.SetGrounds(Color.FromArgb(255, 0x0F, 0x0E, 0x10), GroundOf(PaperKind.PlainWhite));
Console.WriteLine("  " + PageTheme.Describe());
int fired = 0;
void Bump() => fired++;
PageTheme.Changed += Bump;
bool a1 = PageTheme.SetGrounds(PageTheme.Ground, PageTheme.PageGround);
bool a2 = PageTheme.SetGrounds(PageTheme.Ground, GroundOf(PaperKind.Blueprint));
bool a3 = PageTheme.SetGrounds(Color.FromArgb(255, 0xF7, 0xF6, 0xF1), GroundOf(PaperKind.Blueprint));
PageTheme.Changed -= Bump;
Console.WriteLine($"  no move -> raised={a1} | page only -> raised={a2} | shell only -> raised={a3} | Changed fired {fired}x (expect 2)");
Console.WriteLine($"  panel now {Hex(PageTheme.Panel)} on page {Hex(PageTheme.PageGround)} / shell {Hex(PageTheme.Ground)}");

// The two tokens are MEASURED against each other rather than asserted. This
// line used to end "- they DISAGREE here, which is the point", on a state where
// they are both #141414: a light shell over Blueprint puts InkOnLight on the
// shell and PanelInk lands on InkOnLight too. The claim was written from what
// the author expected and never checked against the state above it, which is
// the same defect §27 is fixing one layer down. So it reports what it finds,
// and then goes and finds a state where they really do differ.
static void Agreement(string what)
{
    bool same = PageTheme.OnSurface.Equals(PageTheme.OnPanel);
    Console.WriteLine($"  {what}: shell {Hex(PageTheme.Ground)} -> OnSurface {Hex(PageTheme.OnSurface)} | " +
                      $"page {Hex(PageTheme.PageGround)} -> panel {Hex(PageTheme.Panel)} -> OnPanel {Hex(PageTheme.OnPanel)} | " +
                      (same ? "AGREE" : "DISAGREE"));
}
Agreement("as left by the wiring test");
// Both directions of disagreement, which is what makes the two tokens
// independent rather than one being a rename of the other.
PageTheme.SetGrounds(Color.FromArgb(255, 0x0F, 0x0E, 0x10), GroundOf(PaperKind.PlainWhite));
Agreement("dark shell / light page ");
PageTheme.SetGrounds(Color.FromArgb(255, 0xF7, 0xF6, 0xF1), GroundOf(PaperKind.Darkprint));
Agreement("light shell / dark page ");
Console.WriteLine();

// ---- 7. THE DERIVATION FIGURE, ASSERTED --------------------------------
// PagePlate.PanelT's remarks quote four numbers. They are re-measured here on
// every run, so the comment cannot drift away from the arithmetic it describes -
// which is the failure §24's harness had when it was not committed.
Console.WriteLine("== 7. THE DERIVATION FIGURE IN PagePlate.PanelT, RE-MEASURED ==");
{
    static (double Worst, string Who) WorstAt(double t, (string Name, PaperKind Kind)[] ps)
    {
        double worst = double.MaxValue; string who = "";
        foreach (var (name, kind) in ps)
        {
            var (r, g0, b0) = PaperGrain.GroundRgb(kind);
            var g = Color.FromArgb(255, r, g0, b0);
            double d = Math.Abs(PageTheme.Lightness(PagePlate.Panel(g, t, 0.0)) - PageTheme.Lightness(g));
            if (d < worst) { worst = d; who = name; }
        }
        return (worst, who);
    }
    static void Claim(string text, bool ok) =>
        Console.WriteLine($"  [{(ok ? "OK  " : "FAIL")}] {text}");

    var at30 = WorstAt(0.30, papers);
    var at35 = WorstAt(0.35, papers);
    double lo = 0.0, hi = 1.0;
    for (int i = 0; i < 60; i++)
    {
        double mid = (lo + hi) / 2;
        if (WorstAt(mid, papers).Worst >= PagePlate.PanelSeparation) lo = mid; else hi = mid;
    }
    bool everBinds = true;
    for (double t = 0.10; t <= 0.501; t += 0.05)
        if (WorstAt(t, papers).Who != "Darkprint") everBinds = false;

    Claim("\"Darkprint binds first\" - it is the worst paper at every t in 0.10..0.50", everBinds);
    Claim($"\"crossing the floor at t = 0.328\" - bisected {lo:F3}", Math.Abs(lo - 0.328) < 0.0005);
    Claim($"\"0.30 is the round number under it\" - {PagePlate.PanelT:F2} < {lo:F3}",
          PagePlate.PanelT < lo && PagePlate.PanelT >= lo - 0.05);
    Claim($"\"worst gap 10.23 L* (Darkprint) at 0.30\" - {at30.Worst:F2} ({at30.Who})",
          Math.Abs(at30.Worst - 10.23) < 0.005 && at30.Who == "Darkprint");
    Claim($"\"at 0.35 it would be 9.69\" - {at35.Worst:F2}", Math.Abs(at35.Worst - 9.69) < 0.005);
    Claim($"\"Darkprint ground is L* 17.28\" - {PageTheme.Lightness(GroundOf(PaperKind.Darkprint)):F2}",
          Math.Abs(PageTheme.Lightness(GroundOf(PaperKind.Darkprint)) - 17.28) < 0.005);
    Claim($"\"DarkBase is L* 31.89\" - {PageTheme.Lightness(PagePlate.DarkBase):F2}",
          Math.Abs(PageTheme.Lightness(PagePlate.DarkBase) - 31.89) < 0.005);
    Claim($"\"LightBase is L* 73.31\" - {PageTheme.Lightness(PagePlate.LightBase):F2}",
          Math.Abs(PageTheme.Lightness(PagePlate.LightBase) - 73.31) < 0.005);
    bool noClamp = true;
    foreach (var (_, kind) in papers)
    {
        var g = GroundOf(kind);
        if (!PagePlate.Panel(g).Equals(PagePlate.Panel(g, PagePlate.PanelT, 0.0))) noClamp = false;
    }
    Claim("\"the clamp never fires on shipped stock\"", noClamp);
}
Console.WriteLine();

// ---- 8. THE BEFORE/AFTER BASELINE --------------------------------------
//
// A TRANSCRIPTION, and the only one in this file. Everything else here is
// measured against linked shipping source; this cannot be, because the code it
// measures was DELETED by §27. It is the panel ramp that stood at 8b1050a:
// LightPanelChroma 0.85 / DarkPanelChroma 0.35, bands L* 95..97.5 and 13..29,
// with a gy <= 0.004 escape to pure black - applied, as it was, to the SHELL's
// ground. `git show 8b1050a:src/Quill/Services/PageTheme.cs` is the original.
Console.WriteLine("== 8. BEFORE / AFTER: the superseded shell ramp vs §27's page panel ==");
{
    static (double L, double a, double b) ToLab(Color c)
    {
        static double Lin(double v) { v /= 255.0; return v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        double r = Lin(c.R), g = Lin(c.G), bl = Lin(c.B);
        double x = (0.4124 * r + 0.3576 * g + 0.1805 * bl) / 0.95047;
        double y = 0.2126 * r + 0.7152 * g + 0.0722 * bl;
        double z = (0.0193 * r + 0.1192 * g + 0.9505 * bl) / 1.08883;
        static double F(double t) => t > 0.008856 ? Math.Cbrt(t) : (7.787 * t) + (16.0 / 116.0);
        double fx = F(x), fy = F(y), fz = F(z);
        return (116 * fy - 16, 500 * (fx - fy), 200 * (fy - fz));
    }
    static Color FromLab(double L, double a, double b)
    {
        L = Math.Clamp(L, 0, 100);
        double fy = (L + 16) / 116, fx = fy + a / 500, fz = fy - b / 200;
        static double G(double t) => t * t * t > 0.008856 ? t * t * t : (t - 16.0 / 116.0) / 7.787;
        double x = G(fx) * 0.95047, y = G(fy), z = G(fz) * 1.08883;
        static byte S(double v)
        {
            v = v <= 0.0031308 ? 12.92 * v : 1.055 * Math.Pow(Math.Max(v, 0), 1 / 2.4) - 0.055;
            return (byte)Math.Clamp(Math.Round(v * 255), 0, 255);
        }
        return Color.FromArgb(255,
            S(3.2406 * x - 1.5372 * y - 0.4986 * z),
            S(-0.9689 * x + 1.8758 * y + 0.0415 * z),
            S(0.0557 * x - 0.2040 * y + 1.0570 * z));
    }
    // The deleted ramp, verbatim in behaviour, keyed to the SHELL as it was.
    static Color OldPanel(Color shell)
    {
        var (_, a, b) = ToLab(shell);
        double gy = PageTheme.Luminance(shell);
        if (gy < 0.5)
            return gy <= 0.004
                ? Color.FromArgb(255, 0, 0, 0)
                : FromLab(13.0 + 16.0 * Math.Min(1.0, gy / 0.5), a * 0.35, b * 0.35);
        double t = Math.Clamp((gy - 0.5) / 0.5, 0.0, 1.0);
        return FromLab(95.0 + 2.5 * t, a * 0.85, b * 0.85);
    }

    Console.WriteLine("| shell | page | OLD panel (from shell) | OLD sep from page | NEW panel (from page) | NEW sep | NEW ink | NEW ratio |");
    Console.WriteLine("|---|---|---|---|---|---|---|---|");
    foreach (var (sname, sg) in shells)
        foreach (var (pname, kind) in new[] { ("Plain White", PaperKind.PlainWhite), ("Darkprint", PaperKind.Darkprint) })
        {
            var pg = GroundOf(kind);
            var oldP = OldPanel(sg);
            var newP = PagePlate.Panel(pg);
            var ink = PagePlate.PanelInk(newP);
            Console.WriteLine($"| {sname} | {pname} | `{Hex(oldP)}` L*{L(oldP):F1} | {Math.Abs(L(oldP) - L(pg)):F2} | " +
                              $"`{Hex(newP)}` L*{L(newP):F1} | {Math.Abs(L(newP) - L(pg)):F2} | `{Hex(ink)}` | {Ratio(ink, newP):F2}:1 |");
        }
    Console.WriteLine();
    // The report, in one line.
    {
        var shell = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
        var page = GroundOf(PaperKind.PlainWhite);
        var oldP = OldPanel(shell);
        PageTheme.SetGrounds(shell, page);
        var oldInk = PageTheme.Luminance(shell) < 0.5 ? PageTheme.InkOnDark : PageTheme.InkOnLight;
        Console.WriteLine("  THE REPORT - \"the app theme is black in a white page what is this?\"");
        Console.WriteLine($"    default install: shell {Hex(shell)} pinned dark, page {Hex(page)} Plain White (L* {L(page):F2})");
        Console.WriteLine($"    BEFORE: panel {Hex(oldP)} (L* {L(oldP):F2}) - {Math.Abs(L(oldP) - L(page)):F1} L* below the paper. The black slab.");
        Console.WriteLine($"    AFTER : panel {Hex(PageTheme.Panel)} (L* {L(PageTheme.Panel):F2}) - {Math.Abs(L(PageTheme.Panel) - L(page)):F1} L* below the paper.");
        Console.WriteLine($"    and the mark on it: {Hex(oldInk)} at {Ratio(oldInk, PageTheme.Panel):F2}:1  ->  " +
                          $"{Hex(PageTheme.OnPanel)} at {Ratio(PageTheme.OnPanel, PageTheme.Panel):F2}:1");
    }
}

// ---- 10. ITEM 2.1: A SURFACE WITH NO PLATE AT ALL ---------------------
//
// §27 re-keyed every mark that stands on a PageTheme.Panel and left
// ChromeUi.Ink on the shell's OnSurface, with a reason that was true of every
// consumer it checked: those marks stand on a PageTheme.Surface plate.
//
// CanvasPane is the consumer that breaks it. It is BARE by a measured
// reference - no background, no border, no shadow - so its marks stand on the
// PAPER. On the default install that put #F2F2F2 on #FCFCFC: 1.091:1, the
// whole Precision panel invisible. PageTheme.OnPage / OnPageMuted / PageOutline
// are the re-keyed tokens; this section measures them the way section 2
// measures the panel's.
//
// §59.27 (2026-09-28): the panes are no longer bare - they stand on a solid
// plate in the panel colour (the owner's ruling) and take PaneInk /
// PaneCaption, measured in section 15. These page-keyed tokens stay, and stay
// gated, because SelectionChrome's guides and corner circles are marks drawn
// straight on the page.
//
// THE MUTED INK IS THE ONE THAT CAN FAIL, and that is why it is gated. OnPage
// is PagePlate.Ink, a luminance pick whose own floor over the nine papers is
// 3.66:1 (Brown Paper). OnPageMuted is that ink at alpha 140, which composites
// TOWARD the page and therefore always loses ratio - so Brown Paper is where a
// muted caption would go under the floor first, and nothing but a measurement
// settles whether it does.
//
// The OUTLINE is reported and NOT gated, exactly as §27 leaves PanelOutline
// ungated: an alpha-36 hairline is a rule, not a mark carrying meaning, and
// WCAG's 3:1 is about the second. It is printed so that a change which makes
// it disappear altogether is visible in the transcript.
Console.WriteLine("== 10. item 2.1: the page-keyed ink, on the page itself (the panes' until §59.27) ==");
Console.WriteLine("| page | ground | OnPage | ratio | OnPageMuted (composited) | ratio | outline | ratio | pageIsDark |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|");
bool pageInkFailed = false;
string worstPageInkPaper = "";
double worstPageInk = 999;
{
    // The default install: a pinned dark shell over whatever the paper is. That
    // is the case item 2.1 was reported on, and the case where the OLD token and
    // the NEW one disagree most.
    var shell = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    foreach (var (name, kind) in papers)
    {
        var pg = GroundOf(kind);
        PageTheme.SetGrounds(shell, pg);
        var ink = PageTheme.OnPage;
        var muted = Over(PageTheme.OnPageMuted, pg);
        var rule = Over(PageTheme.PageOutline, pg);
        double ri = Ratio(ink, pg), rm = Ratio(muted, pg), rr = Ratio(rule, pg);
        if (rm < worstPageInk) { worstPageInk = rm; worstPageInkPaper = name + " (muted)"; }
        if (ri < worstPageInk) { worstPageInk = ri; worstPageInkPaper = name + " (ink)"; }
        bool bad = ri < PagePlate.MarkFloor || rm < PagePlate.MarkFloor;
        if (bad) pageInkFailed = true;
        Console.WriteLine($"| {name} | `{Hex(pg)}` | `{Hex(ink)}` | {ri:F2}:1 | `{Hex(muted)}` | {rm:F2}:1 | " +
                          $"`{Hex(rule)}` | {rr:F2}:1 | {(PageTheme.PageIsDark ? 1 : 0)} |{(bad ? "  <- UNDER THE FLOOR" : "")}");
    }
}
Console.WriteLine();
Console.WriteLine($"  worst mark-on-page over the nine shipped papers: {worstPageInk:F3}:1  ({worstPageInkPaper})");
{
    // The report, in one line - the same shape section 8 gives §27's.
    var shell = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    var page = GroundOf(PaperKind.PlainWhite);
    PageTheme.SetGrounds(shell, page);
    Console.WriteLine("  THE REPORT - the Precision panel, every word invisible on the default paper");
    Console.WriteLine($"    default install: shell {Hex(shell)} pinned dark, page {Hex(page)} Plain White");
    Console.WriteLine($"    BEFORE: heading/chip {Hex(PageTheme.OnSurface)} at {Ratio(PageTheme.OnSurface, page):F3}:1   " +
                      $"muted {Hex(Over(PageTheme.OnSurfaceMuted, page))} at {Ratio(Over(PageTheme.OnSurfaceMuted, page), page):F3}:1");
    Console.WriteLine($"    AFTER : heading/chip {Hex(PageTheme.OnPage)} at {Ratio(PageTheme.OnPage, page):F3}:1   " +
                      $"muted {Hex(Over(PageTheme.OnPageMuted, page))} at {Ratio(Over(PageTheme.OnPageMuted, page), page):F3}:1");
}
Console.WriteLine();

// ---- 11. ITEM 2.2: THE TEXT EDITOR'S OWN GROUND -----------------------
//
// A box being edited on a #FCFCFC page drew its words on #606060 - 2.93:1,
// under the floor, the lowest-contrast text on the page being the text the
// user is currently typing.
//
// WHERE THAT GREY CAME FROM, AND WHY THIS SECTION DOES NOT LINK IT.
// InkSurface sets Background = Transparent and Foreground = boxInk on the
// RichEditBox; WinUI's template overrides both from its visual states, and a
// VisualState setter outranks a local value while the state holds.
// TextControlBackgroundFocused resolves to the DARK theme's
// ControlFillColorInputActive, #B31E1E1E, and over the paper that composites to
//     0x1E * (179/255) + 0xFC * (1 - 179/255) = 96.17  ->  #606060
// on all three channels. The theme is dark because MainWindow.ApplyTheme keys
// RootGrid.RequestedTheme to PageTheme.IsDark - the SHELL's darkness.
//
// #B31E1E1E is WinUI'S constant, not ours. It is written here ONCE, in a
// comment, as the identification of a value OBSERVED ON SCREEN - never as a
// number this section computes with. That distinction is the whole of 30.6's
// lesson: a harness that hardcodes a value it also links is checking its own
// transcription. If WinUI ever changes that brush the comment goes stale and
// the fix stays right, because the fix REMOVES the dependency on it.
//
// So this section measures only the shipped answer: the editor now stands on
// the page, and its ink is PageTheme.TextInk of that page - both linked.
Console.WriteLine("== 11. item 2.2: the text editor stands on the page ==");
Console.WriteLine("| page | ground | TextInk | ratio | floor |");
Console.WriteLine("|---|---|---|---|---|");
bool editorFailed = false;
double worstEditor = 999;
string worstEditorPaper = "";
foreach (var (name, kind) in papers)
{
    var pg = GroundOf(kind);
    var ink = PageTheme.TextInk(pg);
    double r = Ratio(ink, pg);
    if (r < worstEditor) { worstEditor = r; worstEditorPaper = name; }
    bool bad = r < PagePlate.MarkFloor;
    if (bad) editorFailed = true;
    Console.WriteLine($"| {name} | `{Hex(pg)}` | `{Hex(ink)}` | {r:F2}:1 | {PagePlate.MarkFloor:F1}:1 |{(bad ? "  <- UNDER THE FLOOR" : "")}");
}
foreach (var (name, g) in extra)
{
    var ink = PageTheme.TextInk(g);
    Console.WriteLine($"| {name} | `{Hex(g)}` | `{Hex(ink)}` | {Ratio(ink, g):F2}:1 | (not gated: not shipped stock) |");
}
Console.WriteLine();
Console.WriteLine($"  worst editor-ink-on-page over the nine shipped papers: {worstEditor:F3}:1  ({worstEditorPaper})");
// TextInk's own remarks claim a floor of 4.183:1 over the WHOLE sRGB gamut, at
// the crossing of the two inks' curves. Nine papers cannot verify a claim about
// a gamut, so it is swept: a 3-step lattice is 636,056 grounds, the same lattice
// 29 used for BestInk, and it is cheap enough to run every time.
{
    double floor = 99; Color at = default;
    for (int r = 0; r < 256; r += 3)
        for (int g = 0; g < 256; g += 3)
            for (int b = 0; b < 256; b += 3)
            {
                var ground = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                double v = Ratio(PageTheme.TextInk(ground), ground);
                if (v < floor) { floor = v; at = ground; }
            }
    Console.WriteLine($"  and over a 3-step sRGB lattice (636,056 grounds): floor {floor:F3}:1 at {Hex(at)}");
    Console.WriteLine($"  -> the editor cannot go under the {PagePlate.MarkFloor:F1}:1 floor on ANY page, not merely on the nine.");
}
Console.WriteLine();

// ---- 12. §59.1 (TODO 8.19): THE STATUS LINE ----------------------------
//
// The status line was bare text on the canvas in App.xaml's InkBrush - the APP
// THEME's ink - at Opacity 0.85. Screen run 26 measured it at 1.06:1 and 1.09:1
// (dark app theme, light page), and its "Show it" action at 1.77:1.
//
// It now stands on PageTheme.StatusPlate (the page-derived Panel) and takes
// PageTheme.StatusInk / StatusAction, both RESOLVED AGAINST THAT PLATE. This
// section sweeps every shipped paper x both app themes (a pinned dark shell and
// a pinned light shell - MainWindow.ApplyTheme keys the app theme to
// PageTheme.IsDark, i.e. to the shell) x ThemeSource "Page" x every accent
// preset Settings offers, and GATES at PageTheme.TextFloor (4.5:1).
//
// NEGATIVE CONTROL: build with -p:Negative=STATUS. That compiles the PRE-FIX
// resolution back in - the app theme's InkBrush read out of App.xaml itself (not
// retyped), at 0.85 opacity, bare on the page, with the raw accent for the
// action - and runs the SAME gate over it. It must exit non-zero.
static string? FindUp(string rel)
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, rel);
        if (File.Exists(p)) return p;
    }
    return null;
}
#if NEGATIVE_STATUS
// App.xaml's InkBrush per theme dictionary, read from the shipping file. Only the
// negative control uses it; the fixed path never reads an app-theme colour.
static Color AppInk(bool dark)
{
    var path = FindUp(Path.Combine("src", "Quill", "App.xaml"))
               ?? throw new FileNotFoundException("src/Quill/App.xaml not found above the harness");
    var xaml = File.ReadAllText(path);
    string dict = dark ? "x:Key=\"Default\"" : "x:Key=\"Light\"";
    int at = xaml.IndexOf(dict, StringComparison.Ordinal);
    int ink = xaml.IndexOf("x:Key=\"InkBrush\"", at, StringComparison.Ordinal);
    int col = xaml.IndexOf("Color=\"#", ink, StringComparison.Ordinal) + 8;
    string hex = xaml.Substring(col, 6);
    return Color.FromArgb(255, Convert.ToByte(hex[..2], 16), Convert.ToByte(hex.Substring(2, 2), 16),
                          Convert.ToByte(hex.Substring(4, 2), 16));
}
#endif
var themeSources = new (string Name, Color? Shell)[]
{
    ("dark app theme (pinned #0F0E10)",  Color.FromArgb(255, 0x0F, 0x0E, 0x10)),
    ("light app theme (pinned #F7F6F1)", Color.FromArgb(255, 0xF7, 0xF6, 0xF1)),
    ("ThemeSource Page (shell = page)",  null),
};
var accents = new[] { "#D97757", "#6A9BCC", "#788C5D", "#7B1FA2", "#2E7D6B", "#FBC02D", "#D32F2F" };
static Color HexColor(string h) => Color.FromArgb(255, Convert.ToByte(h.Substring(1, 2), 16),
    Convert.ToByte(h.Substring(3, 2), 16), Convert.ToByte(h.Substring(5, 2), 16));
var accentWas = PageTheme.Accent;

// What the status line's words and action are drawn in, and on. The fixed path
// reads only PageTheme; the negative control reads what the old XAML did.
static (Color Ground, Color Ink, Color Action, Color Hover) StatusColours(Color page)
{
#if NEGATIVE_STATUS
    var ink = PageTheme.Over(PageTheme.WithAlpha(AppInk(PageTheme.IsDark), 217), page);
    return (page, ink, PageTheme.Accent, page);
#else
    var plate = PageTheme.StatusPlate;
    return (plate, PageTheme.StatusInk, PageTheme.StatusAction, PageTheme.HoverOver(plate, PageTheme.OnPanel));
#endif
}
#if NEGATIVE_STATUS
Console.WriteLine("== 12. §59.1 status line  ***NEGATIVE CONTROL: the pre-fix app-theme ink, bare on the page*** ==");
#else
Console.WriteLine("== 12. §59.1 status line: text and action on the status plate ==");
#endif
Console.WriteLine("| page | app theme | plate | ink | ink ratio | action (accent #D97757) | action ratio | worst over 7 accents, incl. hover |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
bool statusFailed = false;
double worstStatusInk = 99, worstStatusAction = 99;
string worstStatusInkAt = "", worstStatusActionAt = "";
foreach (var (name, kind) in papers)
{
    var pg = GroundOf(kind);
    foreach (var (sname, shell) in themeSources)
    {
        PageTheme.Accent = HexColor("#D97757");
        PageTheme.SetGrounds(shell ?? pg, pg);
        var (ground, ink, action, hover) = StatusColours(pg);
        double ri = Ratio(ink, ground);
        double ra = Math.Min(Ratio(action, ground), Ratio(action, hover));
        double worstAcc = 99; string worstAccName = "";
        foreach (var acc in accents)
        {
            PageTheme.Accent = HexColor(acc);
            var (g2, _, actB, h2) = StatusColours(pg);
            double r = Math.Min(Ratio(actB, g2), Ratio(actB, h2));
            if (r < worstAcc) { worstAcc = r; worstAccName = acc; }
        }
        bool bad = ri < PageTheme.TextFloor || ra < PageTheme.TextFloor || worstAcc < PageTheme.TextFloor;
        if (bad) statusFailed = true;
        if (ri < worstStatusInk) { worstStatusInk = ri; worstStatusInkAt = $"{name}, {sname}"; }
        if (worstAcc < worstStatusAction) { worstStatusAction = worstAcc; worstStatusActionAt = $"{name}, {sname}, accent {worstAccName}"; }
        Console.WriteLine($"| {name} | {sname} | `{Hex(ground)}` | `{Hex(ink)}` | {ri:F2}:1 | `{Hex(action)}` | {ra:F2}:1 | " +
                          $"{worstAcc:F2}:1 ({worstAccName}) |{(bad ? "  <- UNDER 4.5:1" : "")}");
    }
}
PageTheme.Accent = accentWas;
Console.WriteLine();
Console.WriteLine($"  worst status text over 9 papers x 3 theme sources: {worstStatusInk:F3}:1  ({worstStatusInkAt})");
Console.WriteLine($"  worst status action over 9 papers x 3 theme sources x 7 accents (plate and hover): {worstStatusAction:F3}:1  ({worstStatusActionAt})");
{
    // Why a plate and not a re-keyed bare ink: the best any CHROME ink can do
    // bare on each mid-tone paper. §7 rules white chrome on Blueprint and Brown
    // Paper; even the other ink does not reach 4.5 on Blueprint.
    foreach (var k in new[] { PaperKind.Blueprint, PaperKind.BrownPaper })
    {
        var pg = GroundOf(k);
        Console.WriteLine($"  bare on {k} {Hex(pg)}: InkOnDark {Ratio(PageTheme.InkOnDark, pg):F2}:1, InkOnLight {Ratio(PageTheme.InkOnLight, pg):F2}:1, " +
                          $"PagePlate.Ink (the §7 chrome ink) {Ratio(PagePlate.Ink(pg), pg):F2}:1");
    }
}
{
    // Not gated: a custom page colour anywhere in sRGB, default accent. Printed
    // so the limit of LegibleOn's last resort is on the record, not implied.
    double fi = 99, fa = 99; Color ai = default, aa = default;
    var shell = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    for (int r = 0; r < 256; r += 15)
        for (int g = 0; g < 256; g += 15)
            for (int b = 0; b < 256; b += 15)
            {
                var pg = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                PageTheme.SetGrounds(shell, pg);
                var (ground, ink, action, hover) = StatusColours(pg);
                double vi = Ratio(ink, ground), va = Math.Min(Ratio(action, ground), Ratio(action, hover));
                if (vi < fi) { fi = vi; ai = pg; }
                if (va < fa) { fa = va; aa = pg; }
            }
    Console.WriteLine($"  custom pages, 15-step sRGB lattice (not gated): text floor {fi:F3}:1 at {Hex(ai)}, action floor {fa:F3}:1 at {Hex(aa)}");
}
Console.WriteLine();

// ---- 13. §59.3 (TODO 8.24): Settings' Restore Default Settings -----------
//
// The link was the raw accent on the Settings panel (1.75:1 measured, with the
// pointer on it) and its caption OnPanelMuted (3.63:1). Now PageTheme.PanelLink
// and PageTheme.OnPanelCaption, both resolved against PageTheme.Panel - the
// panel the row actually sits on - and gated at 4.5:1 on every shipped paper x
// both app themes x every accent preset. Negative control: -p:Negative=SETTINGS.
static (Color Ground, Color Link, Color Hover, Color Caption) RestoreColours()
{
    var panel = PageTheme.PaneFill;
    var hover = PageTheme.HoverOver(panel, PageTheme.PaneInk);
#if NEGATIVE_SETTINGS
    return (panel, PageTheme.Accent, hover, PageTheme.Over(PageTheme.WithAlpha(PageTheme.PaneInk, 143), panel));
#else
    return (panel, PageTheme.PaneLink, hover, PageTheme.Over(PageTheme.PaneCaption, panel));
#endif
}
#if NEGATIVE_SETTINGS
Console.WriteLine("== 13. §59.3 Restore Default Settings  ***NEGATIVE CONTROL: raw accent and OnPanelMuted*** ==");
#else
Console.WriteLine("== 13. §59.3 Restore Default Settings: link and caption on the Settings panel ==");
#endif
Console.WriteLine("| page | app theme | panel | link (#D97757) | link ratio (worst of rest/hover) | worst over 7 accents | caption | caption ratio |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
bool restoreFailed = false;
double worstLink = 99, worstCaption = 99;
foreach (var (name, kind) in papers)
{
    var pg = GroundOf(kind);
    foreach (var (sname, shell) in themeSources)
    {
        PageTheme.Accent = HexColor("#D97757");
        PageTheme.SetGrounds(shell ?? pg, pg);
        var (ground, link, hover, caption) = RestoreColours();
        double rl = Math.Min(Ratio(link, ground), Ratio(link, hover));
        double rc = Ratio(caption, ground);
        double worstAcc = 99; string worstAccName = "";
        foreach (var acc in accents)
        {
            PageTheme.Accent = HexColor(acc);
            var (g2, l2, h2, _) = RestoreColours();
            double r = Math.Min(Ratio(l2, g2), Ratio(l2, h2));
            if (r < worstAcc) { worstAcc = r; worstAccName = acc; }
        }
        bool bad = rl < PageTheme.TextFloor || rc < PageTheme.TextFloor || worstAcc < PageTheme.TextFloor;
        if (bad) restoreFailed = true;
        worstLink = Math.Min(worstLink, worstAcc);
        worstCaption = Math.Min(worstCaption, rc);
        Console.WriteLine($"| {name} | {sname} | `{Hex(ground)}` | `{Hex(link)}` | {rl:F2}:1 | {worstAcc:F2}:1 ({worstAccName}) | " +
                          $"`{Hex(caption)}` | {rc:F2}:1 |{(bad ? "  <- UNDER 4.5:1" : "")}");
    }
}
PageTheme.Accent = accentWas;
Console.WriteLine();
Console.WriteLine($"  worst link over 9 papers x 3 theme sources x 7 accents (rest and hover): {worstLink:F3}:1");
Console.WriteLine($"  worst caption over 9 papers x 3 theme sources: {worstCaption:F3}:1");
Console.WriteLine();

// ---- 14. SOURCE PINS: the call sites the two sections above assume -----
//
// Sections 12 and 13 prove the TOKENS. They prove nothing if the app stops
// reading them. §59.11 (round 2): round 1's pins here were whole-file
// Contains() over the raw text, so a doc comment's <see cref="PageTheme.StatusPlate"/>
// satisfied them, and the call could be deleted from PaintStatusLine without a
// failure. Now the C# is read as CODE (tools/Shared/SourcePins.cs: comments,
// doc comments and #if false removed) and each needle must sit INSIDE the
// member that uses it, in order; the XAML has its <!-- --> comments removed.
//
// What that buys, and what it does not: a pin catches the DELETION of a wired
// call and GROSS edits to it (removed, commented out, moved to another member,
// reordered, reworded). It runs nothing, and it does not catch an edit that
// leaves the pinned text standing. It is NOT the wiring gate - the screen run
// is: screen run 27 failed two fixes (TODO 8.21, 8.24) that passed every pin.
bool pinsFailed = false;
{
    string Raw(string rel) => File.ReadAllText(FindUp(rel) ?? throw new FileNotFoundException(rel));
    string CodeOf(string rel) => QuillProof.SourcePins.Code(Raw(rel));
    var xaml = System.Text.RegularExpressions.Regex.Replace(
        Raw(Path.Combine("src", "Quill", "MainWindow.xaml")), "<!--.*?-->", "",
        System.Text.RegularExpressions.RegexOptions.Singleline);
    var cs = CodeOf(Path.Combine("src", "Quill", "MainWindow.xaml.cs"));
    var settings = CodeOf(Path.Combine("src", "Quill", "Controls", "SettingsWindow.cs"));
    int st = xaml.IndexOf("x:Name=\"StatusText\"", StringComparison.Ordinal);
    string statusTag = st < 0 ? "" : xaml.Substring(st, Math.Max(0, xaml.IndexOf("/>", st, StringComparison.Ordinal) - st));
    (bool, string) In(string code, string member, params string[] inOrder) => QuillProof.SourcePins.PinIn(code, member, inOrder);
    var pins = new (string What, (bool Ok, string Why) R)[]
    {
        ("MainWindow.xaml: StatusText exists outside a comment", (st >= 0, "")),
        ("MainWindow.xaml: StatusText no longer takes {ThemeResource InkBrush}", (st >= 0 && !statusTag.Contains("InkBrush"), statusTag)),
        ("MainWindow.xaml: the plate StatusPlate and its fill StatusPlateFill exist outside a comment",
            (xaml.Contains("x:Name=\"StatusPlate\"") && xaml.Contains("x:Name=\"StatusPlateFill\""), "")),
        ("PaintStatusLine fills the plate, inks the text and the action from their tokens, and themes the plate",
            In(cs, "private void PaintStatusLine()",
               "StatusPlateFill.Background = new SolidColorBrush(PageTheme.StatusPlate);",
               "StatusText.Foreground = new SolidColorBrush(PageTheme.StatusInk);",
               "if (StatusAction.Content is TextBlock label) label.Foreground = new SolidColorBrush(PageTheme.StatusAction);",
               "StatusPlate.RequestedTheme = PageTheme.PanelIsDark ? ElementTheme.Dark : ElementTheme.Light;")),
        ("ShowStatus gives the action a TextBlock label and then paints the line",
            In(cs, "private void ShowStatusCore(string message, string? actionLabel, Action? action, TimeSpan? duration = null)",
               "StatusAction.Content = withAction ? new TextBlock { Text = actionLabel } : null;",
               "PaintStatusLine();")),
        ("the constructor repaints the line on PageTheme.Changed",
            In(cs, "public MainWindow()", "PageTheme.Changed += () => DispatcherQueue.TryEnqueue(PaintStatusLine);")),
        ("BuildRestoreRow inks the link from PaneLink and the caption from PaneCaption",
            In(settings, "private FrameworkElement BuildRestoreRow()",
               "Foreground = B(PageTheme.PaneLink),",
               "link.Content = text;",
               "caption.Foreground = B(PageTheme.PaneCaption);",
               "col.Children.Add(link); col.Children.Add(caption); return col;")),
        ("BuildWorkspace adds the Restore row",
            In(settings, "private FrameworkElement BuildWorkspace()", "stack.Children.Add(BuildRestoreRow());")),
    };
    Console.WriteLine("== 14. source pins for §59.1 / §59.3 (deletion and gross edits only; the screen run is the wiring gate) ==");
    foreach (var (what, (ok, why)) in pins)
    {
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}{(ok || why.Length == 0 ? "" : "  :: " + why)}");
        if (!ok) pinsFailed = true;
    }
    // The helper itself: a doc comment's cref must not count as a call.
    string probe = "class K { /// <see cref=\"PageTheme.StatusPlate\"/>\nvoid PaintStatusLine() { X(); } }";
    bool probeOk = !QuillProof.SourcePins.PinIn(QuillProof.SourcePins.Code(probe), "void PaintStatusLine()", "PageTheme.StatusPlate").Ok;
    Console.WriteLine($"  {(probeOk ? "PASS" : "FAIL")}  a doc comment's cref does not satisfy a pin");
    if (!probeOk) pinsFailed = true;
    Console.WriteLine();
}

// ---- 15. §59.27: PANES ON A SOLID PLATE (the owner's ruling, 2026-09-28) ----
//
// Layers, Precision, Comments - every pane ChromeBars.MakePane builds - were
// BARE: no fill, words in PageTheme.OnPage straight on the paper, so the
// page's own drawing ran through them (screen run 27: a seeded black bar hid
// the Z row's label) and on Blueprint / Brown Paper no chrome ink reaches
// 4.5:1 bare (section 12). The ruling: "an opaque plate in the theme's panel
// colour behind Layers and every other pane; nothing on the page shows
// through". The plate is PageTheme.PaneFill; the words are PaneInk (rows,
// headings, switch and chip labels, the title), PaneCaption (captions and a
// disabled row's label) and PaneLink (a link, should a pane draw one).
//
// What is measured, for every shipped paper and Quill's default page x both
// app themes and ThemeSource Page (x 7 accents for the link):
//   - the plate is OPAQUE and IS the theme's panel colour (PageTheme.Panel);
//   - what the words stand on, composited over the page AND over the darkest
//     and lightest ink a user can draw under the pane - for an opaque plate
//     that is the plate itself, whatever is under it;
//   - row text, caption, a selected chip's label on its wash, the chip under
//     the pointer, and the link at rest and under the pointer, all >= 4.5:1
//     on every one of those grounds;
//   - the element theme the stock Sliders take agrees with the ink.
// NEGATIVE CONTROL: -p:Negative=PANE compiles the pre-fix pane back in - no
// plate (alpha 0), OnPage / OnPageMuted on the paper - and must exit 1.
//
// The WinUI Slider's own header and track brushes come from the element
// theme, not from PageTheme; they are not measured here (the screen run is).
static (Color Fill, Color Ink, Color Caption, Color Link, bool Dark) PaneColours()
{
#if NEGATIVE_PANE
    // THE PRE-FIX PANE (2.1): bare. Its "fill" is nothing at all.
    return (PageTheme.WithAlpha(PageTheme.PageGround, 0), PageTheme.OnPage,
            PageTheme.OnPageMuted, PageTheme.Accent, PageTheme.PageIsDark);
#else
    return (PageTheme.PaneFill, PageTheme.PaneInk, PageTheme.PaneCaption, PageTheme.PaneLink, PageTheme.PaneIsDark);
#endif
}
#if NEGATIVE_PANE
Console.WriteLine("== 15. §59.27 panes  ***NEGATIVE CONTROL: the pre-fix bare pane (no plate, the page's ink)*** ==");
#else
Console.WriteLine("== 15. §59.27 panes on a solid plate: rows, captions, chips and links at 4.5:1 ==");
#endif
Console.WriteLine("| page | app theme | plate | alpha | = Panel | row ink | worst row | caption | worst caption | chip sel/hover | link worst (7 accents) | theme ok |");
Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|");
bool paneFailed = false;
double worstPaneRow = 99, worstPaneCaption = 99, worstPaneChip = 99, worstPaneLink = 99;
string worstPaneRowAt = "", worstPaneCaptionAt = "", worstPaneChipAt = "", worstPaneLinkAt = "";
{
    var drawnDark = Color.FromArgb(255, 0x00, 0x00, 0x00);
    var drawnLight = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    var pages = papers.Select(p => (p.Name, Ground: GroundOf(p.Kind)))
                      .Append(("default page #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5)))
                      .ToArray();
    foreach (var (name, pg) in pages)
    {
        foreach (var (sname, shell) in themeSources)
        {
            PageTheme.Accent = HexColor("#D97757");
            PageTheme.SetGrounds(shell ?? pg, pg);
            var (fill, ink, caption, _, dark) = PaneColours();
            bool opaque = fill.A == 255;
            var expectedPane = PagePlate.Pane(pg);
            bool isPanel = fill.R == PageTheme.PaneGround.R && fill.G == PageTheme.PaneGround.G && fill.B == PageTheme.PaneGround.B
                           && fill.R == expectedPane.R && fill.G == expectedPane.G && fill.B == expectedPane.B;
            // What the words stand on: the plate over the page, and over the
            // darkest and lightest thing drawn on the page under the pane.
            var grounds = new[] { pg, drawnDark, drawnLight }.Select(u => Over(fill, u)).ToArray();
            double Worst(Color mark) => grounds.Min(g => Ratio(Over(mark, g), g));
            double rRow = Worst(ink);
            double rCap = Worst(caption);
            // A selected chip: its label on ChromeUi.Wash(0x24) inside the pane
            // scope (PageTheme.PaneWash(0x24)), and any chip under the pointer.
            double rChip = grounds.Min(g =>
            {
                var sel = Over(PageTheme.PaneWash(ink, g, 0x24, PageTheme.TextFloor), g);
                return Math.Min(Ratio(ink, sel), Ratio(ink, PageTheme.HoverOver(g, ink)));
            });
            double rLink = 99; string linkAcc = "";
            foreach (var acc in accents)
            {
                PageTheme.Accent = HexColor(acc);
                var (_, _, _, link, _) = PaneColours();
                double r = grounds.Min(g => Math.Min(Ratio(link, g), Ratio(link, PageTheme.HoverOver(g, ink))));
                if (r < rLink) { rLink = r; linkAcc = acc; }
            }
            PageTheme.Accent = HexColor("#D97757");
            // The stock controls' element theme must agree with the ink: a
            // light ink means a dark plate.
            bool themeOk = dark == (PageTheme.Luminance(ink) > PageTheme.Luminance(grounds[0]));
            bool bad = !opaque || !isPanel || !themeOk || rRow < PageTheme.TextFloor || rCap < PageTheme.TextFloor
                       || rChip < PageTheme.TextFloor || rLink < PageTheme.TextFloor;
            if (bad) paneFailed = true;
            string at = $"{name}, {sname}";
            if (rRow < worstPaneRow) { worstPaneRow = rRow; worstPaneRowAt = at; }
            if (rCap < worstPaneCaption) { worstPaneCaption = rCap; worstPaneCaptionAt = at; }
            if (rChip < worstPaneChip) { worstPaneChip = rChip; worstPaneChipAt = at; }
            if (rLink < worstPaneLink) { worstPaneLink = rLink; worstPaneLinkAt = $"{at}, accent {linkAcc}"; }
            Console.WriteLine($"| {name} | {sname} | `{Hex(fill)}` | {fill.A} | {(isPanel ? "yes" : "NO")} | `{Hex(ink)}` | {rRow:F2}:1 | " +
                              $"`{Hex(Over(caption, grounds[0]))}` | {rCap:F2}:1 | {rChip:F2}:1 | {rLink:F2}:1 ({linkAcc}) | {(themeOk ? "yes" : "NO")} |" +
                              $"{(bad ? "  <- FAILS" : "")}");
        }
    }
}
PageTheme.Accent = accentWas;
Console.WriteLine();
Console.WriteLine($"  worst row text: {worstPaneRow:F3}:1 ({worstPaneRowAt})");
Console.WriteLine($"  worst caption: {worstPaneCaption:F3}:1 ({worstPaneCaptionAt})");
Console.WriteLine($"  worst chip label, selected or hovered: {worstPaneChip:F3}:1 ({worstPaneChipAt})");
Console.WriteLine($"  worst link, rest and hover, 7 accents: {worstPaneLink:F3}:1 ({worstPaneLinkAt})");
Console.WriteLine("  grounds per row: the plate over the page, over #000000 and over #FFFFFF drawn under the pane");
{
    // Not gated: a custom page anywhere in sRGB, default accent, dark shell.
    double fr = 99, fc = 99; Color ar = default, ac = default;
    var shell = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    for (int r = 0; r < 256; r += 15)
        for (int g = 0; g < 256; g += 15)
            for (int b = 0; b < 256; b += 15)
            {
                var pg = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                PageTheme.SetGrounds(shell, pg);
                var (fill, ink, caption, _, _) = PaneColours();
                var gr = Over(fill, pg);
                double vr = Ratio(Over(ink, gr), gr), vc = Ratio(Over(caption, gr), gr);
                if (vr < fr) { fr = vr; ar = pg; }
                if (vc < fc) { fc = vc; ac = pg; }
            }
    Console.WriteLine($"  custom pages, 15-step sRGB lattice (not gated): row floor {fr:F3}:1 at {Hex(ar)}, caption floor {fc:F3}:1 at {Hex(ac)}");
}
// §59.27's pins: deletion and gross edits only. They do NOT prove the plate is
// drawn or that the words take these tokens on screen - the screen run does.
{
    string Raw(string rel) => File.ReadAllText(FindUp(rel) ?? throw new FileNotFoundException(rel));
    string CodeOf(string rel) => QuillProof.SourcePins.Code(Raw(rel));
    var pane = CodeOf(Path.Combine("src", "Quill", "Controls", "CanvasPane.cs"));
    var ui = CodeOf(Path.Combine("src", "Quill", "Controls", "ChromeUi.cs"));
    var bars = CodeOf(Path.Combine("src", "Quill", "Controls", "ChromeBars.cs"));
    (bool, string) In(string code, string member, params string[] inOrder) => QuillProof.SourcePins.PinIn(code, member, inOrder);
    (bool Ok, string Why) Absent(string code, string member, params string[] needles) => QuillProof.SourcePins.AbsentIn(code, member, needles);
    var pins = new (string What, (bool Ok, string Why) R)[]
    {
        ("CanvasPane.Repaint paints the plate from PaneFill (a bare pane none, 76.4), outlines with PaneRule, syncs PaneShadow, and themes the stock controls from the scope",
            In(pane, "public void Repaint()",
               "using var _ = _mark == null ? ChromeUi.PaneInk() : ChromeUi.BareInk();",
               "_root.Background = _mark == null ? new SolidColorBrush(PageTheme.PaneFill) : null;",
               "_outline.BorderBrush = new SolidColorBrush(PageTheme.PaneRule);",
               "PaneShadow.Sync(_shadow);",
               "_name.Background = new SolidColorBrush(ChromeUi.Ground);",
               "_root.RequestedTheme = ChromeUi.IsDark ? ElementTheme.Dark : ElementTheme.Light;")),
        // The ruling of 28 Sept, kept without a plate: every line of a bare column has a ground of its own.
        ("(76.4) every line of the bare columns stands on the page's own opaque colour",
            (In(bars, "private static Border PaneLine()", "Background = new SolidColorBrush(ChromeUi.Ground),").Item1
             && In(bars, "private FrameworkElement BuildLayerRow(NotePage page, LayerContent content, bool active, StackPanel? dragIn)", "var row = PaneLine();").Item1
             && In(bars, "private FrameworkElement BuildGridRow(NotePage page, GridType type)", "var row = PaneLine();").Item1
             && In(bars, "private FrameworkElement PrecisionLine(string name, Func<bool?> on, Action<bool>? changed, string tip, Func<string>? value, Action<FrameworkElement>? open)", "var line = PaneLine();").Item1
             && In(bars, "private static Button LayerButton(string? mark, double weight, string label, Action onTap, bool filled = false)", "ChromeUi.Ground) : ChromeUi.Ground),").Item1
             && QuillProof.SourcePins.Count(ui, "public static Color Ground => OnBare ? PageTheme.BareFill : PageTheme.PaneFill;") == 1, "")),
        ("CanvasPane assigns its plate's Background exactly once (an ADDED clear or repaint is caught)",
            (QuillProof.SourcePins.Count(pane, "_root.Background") == 1, "")),
        ("CanvasPane.Rebuild builds the content in the pane scope",
            In(pane, "public void Rebuild()", "using (_mark == null ? ChromeUi.PaneInk() : ChromeUi.BareInk())", "_slot.Child = _build();")),
        ("CanvasPane.Repaint and Rebuild name neither the old page scope nor PageIsDark",
            (Absent(pane, "public void Repaint()", "PageInk", "PageIsDark").Ok && Absent(pane, "public void Rebuild()", "PageInk").Ok, "")),
        ("ChromeUi's Ink / Dim / Hairline / Wash / IsDark read the pane tokens inside the pane scope",
            (QuillProof.SourcePins.Count(ui, "public static Color Ink => OnBare ? PageTheme.BareInk : OnPane ? PageTheme.PaneInk : PageTheme.OnSurface;") == 1
             && QuillProof.SourcePins.Count(ui, "public static Color Dim => OnBare ? PageTheme.BareCaption : OnPane ? PageTheme.PaneCaption : PageTheme.OnSurfaceMuted;") == 1
             && QuillProof.SourcePins.Count(ui, "public static Color Hairline => OnBare ? PageTheme.BareRule : OnPane ? PageTheme.PaneRule : PageTheme.Outline;") == 1
             && QuillProof.SourcePins.Count(ui, ": OnPane ? PageTheme.PaneWash(alpha) : PageTheme.WithAlpha(Ink, alpha);") == 1
             && QuillProof.SourcePins.Count(ui, "public static bool IsDark => OnBare ? PageTheme.BareIsDark : OnPane ? PageTheme.PaneIsDark : PageTheme.IsDark;") == 1, "")),
        ("BuildCommentsPanel sets no Opacity on any word (TODO 8.27)",
            Absent(bars, "private FrameworkElement BuildCommentsPanel()", ".Opacity =")),
        ("BuildLayersPanel and BuildPrecisionPanel set no Opacity on a TextBlock",
            (Absent(bars, "private FrameworkElement BuildLayersPanel()", "Opacity =").Ok
             && Absent(bars, "private FrameworkElement BuildPrecisionPanel()", "Opacity =").Ok, "")),
    };
    Console.WriteLine("  source pins for §59.27 (deletion and gross edits only; the screen run is the wiring gate):");
    foreach (var (what, (ok, why)) in pins)
    {
        Console.WriteLine($"    {(ok ? "PASS" : "FAIL")}  {what}{(ok || why.Length == 0 ? "" : "  :: " + why)}");
        if (!ok) paneFailed = true;
    }
}
Console.WriteLine();

// ---- 16. §59.44: SLIDER TRACKS ON THE PANE PLATE (round 6, screen run 29 E3) -
//
// Screen run 29 measured the stock WinUI Slider's brushes on the pane plate
// (Layers' Opacity, Precision's two): empty track 3.02:1 on Plain White and
// 2.70:1 on Blueprint, filled track (the system accent's shade #BE684C) 2.43:1
// and 1.54:1; Darkprint passed (4.34 and 4.68). WCAG 1.4.11 asks 3:1 of the
// parts of a control, and this section holds both parts to it PLUS 0.05 (round 7:
// PageTheme.TrackTarget = 3.05, so a pair that sat at exactly 3.000 cannot be
// pushed under the floor by rounding), on every shipped
// paper and the default page x both app themes and ThemeSource Page x seven
// accent presets, against the plate (PageTheme.PaneFill). The empty part is
// PageTheme.PaneSliderRail (the pane ink at alpha 140, raised only as far as
// 3:1 needs); the filled part and the thumb are PageTheme.PaneSliderFill (the
// accent, moved along L* only as far as 3:1 needs, untouched where it already
// clears - the way the status pill's StatusAction is moved to 4.5:1).
// NEGATIVE CONTROL: -p:Negative=SLIDER puts the stock brushes back (as run 29
// measured them: the empty track the ink at 0x72 black / 0x8B white over the
// plate, the filled track #BE684C on a light plate and #E49F89 on a dark one
// for the default accent) and must exit 1.
//
// NOT measured here: that the Slider takes these brushes from its Resources
// (ChromeUi.PaneSlider is pinned, which runs nothing) - the screen run is.
// The bar this section holds the brushes to, as a LITERAL (the 3:1 floor plus 0.05): it is not read
// from PageTheme.TrackTarget, so a change to that constant is a measured failure and not a quiet one.
const double SliderMin = 3.05;
static (Color Rail, Color Fill) SliderColours()
{
#if NEGATIVE_SLIDER
    var plate = PageTheme.PaneFill;
    var rail = PageTheme.PaneIsDark
        ? PageTheme.Over(Color.FromArgb(0x8B, 255, 255, 255), plate)
        : PageTheme.Over(Color.FromArgb(0x72, 0, 0, 0), plate);
    bool defaultAccent = PageTheme.Accent.R == 0xD9 && PageTheme.Accent.G == 0x77 && PageTheme.Accent.B == 0x57;
    var fill = defaultAccent ? (PageTheme.PaneIsDark ? Color.FromArgb(255, 0xE4, 0x9F, 0x89) : Color.FromArgb(255, 0xBE, 0x68, 0x4C))
                             : PageTheme.Accent;
    return (rail, fill);
#else
    return (PageTheme.PaneSliderRail, PageTheme.PaneSliderFill);
#endif
}
#if NEGATIVE_SLIDER
Console.WriteLine("== 16. §59.44 slider tracks  ***NEGATIVE CONTROL: the stock brushes screen run 29 measured*** ==");
#else
Console.WriteLine("== 16. §59.44 slider tracks on the pane plate: both parts at 3.05:1 (the 3:1 floor plus 0.05, round 7) ==");
#endif
Console.WriteLine("| page | app theme | plate | empty track | ratio | filled track (accent #D97757) | ratio | worst over 7 accents (both parts) |");
Console.WriteLine("|---|---|---|---|---|---|---|---|");
bool sliderFailed = false;
double worstRail = 99, worstFill = 99;
string worstRailAt = "", worstFillAt = "";
int untouchedChecked = 0, untouchedWrong = 0;
int bareChecked = 0, bareBad = 0;
{
    var pages = papers.Select(p => (p.Name, Ground: GroundOf(p.Kind)))
                      .Append(("default page #FAF9F5", Color.FromArgb(255, 0xFA, 0xF9, 0xF5)))
                      .ToArray();
    foreach (var (name, pg) in pages)
    {
        foreach (var (sname, shell) in themeSources)
        {
            PageTheme.Accent = HexColor("#D97757");
            PageTheme.SetGrounds(shell ?? pg, pg);
            var plate = PageTheme.PaneFill;
            var (rail0, fill0) = SliderColours();
            double rRail0 = Ratio(rail0, plate), rFill0 = Ratio(fill0, plate);
            double worstBoth = Math.Min(rRail0, rFill0);
            string worstAcc = "#D97757";
            foreach (var acc in accents)
            {
                PageTheme.Accent = HexColor(acc);
                var (rail, fill) = SliderColours();
                double r1 = Ratio(rail, plate), r2 = Ratio(fill, plate);
                if (Math.Min(r1, r2) < worstBoth) { worstBoth = Math.Min(r1, r2); worstAcc = acc; }
                if (r1 < worstRail) { worstRail = r1; worstRailAt = $"{name}, {sname}"; }
                if (r2 < worstFill) { worstFill = r2; worstFillAt = $"{name}, {sname}, accent {acc}"; }
#if !NEGATIVE_SLIDER
                // "only as far as needed": an accent that already clears the floor is returned untouched.
                if (Ratio(HexColor(acc), plate) >= SliderMin)
                {
                    untouchedChecked++;
                    if (fill.R != HexColor(acc).R || fill.G != HexColor(acc).G || fill.B != HexColor(acc).B) untouchedWrong++;
                }
#endif
            }
#if !NEGATIVE_SLIDER
            // 76.4: the bare columns, on the page's own colour: words 4.5, marks 3, slider parts 3.05
            foreach (var acc in accents)
            {
                PageTheme.Accent = HexColor(acc);
                var bg = PageTheme.BareFill;
                bareChecked++;
                if (bg.A != 255 || bg.R != pg.R || bg.G != pg.G || bg.B != pg.B
                    || Ratio(PageTheme.BareInk, bg) < 4.5 || Ratio(PageTheme.Over(PageTheme.BareCaption, bg), bg) < 4.5
                    || Ratio(PageTheme.Over(PageTheme.BareMuted, bg), bg) < 3 || Ratio(PageTheme.BareSliderRail, bg) < SliderMin
                    || Ratio(PageTheme.BareSliderFill, bg) < SliderMin
                    || Ratio(PageTheme.BareInk, PageTheme.Over(PageTheme.PaneWash(PageTheme.BareInk, bg, 0x24, PageTheme.TextFloor), bg)) < 4.5)
                { bareBad++; Console.WriteLine($"  FAIL  bare column on {name}, {sname}, accent {acc}: ink {Ratio(PageTheme.BareInk, bg):F2}"); }
            }
#endif
            PageTheme.Accent = HexColor("#D97757");
            bool bad = worstBoth < SliderMin;
            if (bad) sliderFailed = true;
            Console.WriteLine($"| {name} | {sname} | `{Hex(plate)}` | `{Hex(rail0)}` | {rRail0:F2}:1 | `{Hex(fill0)}` | {rFill0:F2}:1 | {worstBoth:F2}:1 ({worstAcc}){(bad ? "  <- FAILS" : "")} |");
        }
    }
}
PageTheme.Accent = accentWas;
Console.WriteLine();
Console.WriteLine($"  worst empty track: {worstRail:F3}:1 ({worstRailAt})");
Console.WriteLine($"  worst filled track and thumb, 7 accents: {worstFill:F3}:1 ({worstFillAt})");
#if !NEGATIVE_SLIDER
if (untouchedWrong > 0) sliderFailed = true;
if (bareBad > 0 || bareChecked == 0) sliderFailed = true;
Console.WriteLine($"  76.4, the bare columns on every paper: {bareChecked - bareBad} of {bareChecked} hold their floors ({(bareBad == 0 ? "PASS" : "FAIL")})");
Console.WriteLine($"  an accent that already clears 3:1 on the plate comes back untouched: {untouchedChecked - untouchedWrong} of {untouchedChecked} ({(untouchedWrong == 0 ? "PASS" : "FAIL")})");
#endif
{
    // The run 29 figures, reproduced from the stock brushes by the same
    // arithmetic, so the table above is comparable with its table (E3).
    string Plain(string label, Color shellC, Color pg, Color expectRail, Color expectFill)
    {
        PageTheme.Accent = HexColor("#D97757");
        PageTheme.SetGrounds(shellC, pg);
        var plate = PageTheme.PaneFill;
        var rail = PageTheme.PaneIsDark ? PageTheme.Over(Color.FromArgb(0x8B, 255, 255, 255), plate) : PageTheme.Over(Color.FromArgb(0x72, 0, 0, 0), plate);
        var fill = PageTheme.PaneIsDark ? Color.FromArgb(255, 0xE4, 0x9F, 0x89) : Color.FromArgb(255, 0xBE, 0x68, 0x4C);
        bool ok = Math.Abs(rail.R - expectRail.R) <= 1 && Math.Abs(rail.G - expectRail.G) <= 1 && Math.Abs(rail.B - expectRail.B) <= 1;
        return $"{label}: plate {Hex(plate)}, stock empty track {Hex(rail)} = {Ratio(rail, plate):F2}:1 (run 29 {Hex(expectRail)}{(ok ? ", reproduced" : ", NOT reproduced")}), stock filled {Hex(fill)} = {Ratio(fill, plate):F2}:1";
    }
    var dark = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    Console.WriteLine("  run 29's stock brushes, reproduced on the plate (info): ");
    Console.WriteLine("    " + Plain("Plain White", dark, GroundOf(PaperKind.PlainWhite), Color.FromArgb(255, 0x70, 0x70, 0x70), Color.FromArgb(255, 0xBE, 0x68, 0x4C)));
    Console.WriteLine("    " + Plain("Blueprint", dark, GroundOf(PaperKind.Blueprint), Color.FromArgb(255, 0x4D, 0x5B, 0x66), Color.FromArgb(255, 0xBE, 0x68, 0x4C)));
    Console.WriteLine("    " + Plain("Darkprint", dark, GroundOf(PaperKind.Darkprint), Color.FromArgb(255, 0xA8, 0xA9, 0xA9), Color.FromArgb(255, 0xE4, 0x9F, 0x89)));
    PageTheme.Accent = accentWas;
}
{
    string Raw(string rel) => File.ReadAllText(FindUp(rel) ?? throw new FileNotFoundException(rel));
    string CodeOf(string rel) => QuillProof.SourcePins.Code(Raw(rel));
    var ui = CodeOf(Path.Combine("src", "Quill", "Controls", "ChromeUi.cs"));
    var bars = CodeOf(Path.Combine("src", "Quill", "Controls", "ChromeBars.cs"));
    var theme = CodeOf(Path.Combine("src", "Quill", "Services", "PageTheme.cs"));
    (bool, string) In(string code, string member, params string[] inOrder) => QuillProof.SourcePins.PinIn(code, member, inOrder);
    int Cnt(string code, string needle) => QuillProof.SourcePins.Count(code, needle);
    var pins = new (string What, (bool Ok, string Why) R)[]
    {
        ("PageTheme.PaneSliderRail is the pane ink's alpha walked to TrackTarget (the 3:1 floor plus 0.05) on the plate, composited; PaneSliderFill is the accent moved by LegibleOn to TrackTarget on the plate",
            (Cnt(theme, "public static Color PaneSliderRail => Over(MutedWithFloor(PaneInk, PaneFill, 140, TrackTarget), PaneFill);") == 1
             && Cnt(theme, "public static Color PaneSliderFill => LegibleOn(Accent, TrackTarget, PaneFill);") == 1
             && Cnt(theme, "public const double TrackFloor = Quill.Controls.PagePlate.MarkFloor;") == 1
             && Cnt(theme, "public const double TrackTarget = TrackFloor + 0.05;") == 1, "")),
        ("ChromeUi.PaneSlider puts the rail on the template's empty-track keys and the fill on the filled-track and thumb keys",
            In(ui, "public static Slider PaneSlider(Slider slider)",
               "\"SliderTrackFill\", \"SliderTrackFillPointerOver\", \"SliderTrackFillPressed\"",
               "slider.Resources[key] = new SolidColorBrush(OnBare ? PageTheme.BareSliderRail : PageTheme.PaneSliderRail);",
               "\"SliderTrackValueFill\", \"SliderTrackValueFillPointerOver\", \"SliderTrackValueFillPressed\"",
               "\"SliderThumbBackground\", \"SliderThumbBackgroundPointerOver\", \"SliderThumbBackgroundPressed\"",
               "slider.Resources[key] = new SolidColorBrush(OnBare ? PageTheme.BareSliderFill : PageTheme.PaneSliderFill);",
               "return slider;")),
        ("every Slider a pane builds goes through ChromeUi.PaneSlider: Layers' Opacity, Precision's Grid spacing and Units per inch (and there are no others in ChromeBars)",
            (Cnt(bars, "new Slider") == 3 && Cnt(bars, "ChromeUi.PaneSlider(opacity);") == 1 && Cnt(bars, "ChromeUi.PaneSlider(spacing);") == 1
             && Cnt(bars, "ChromeUi.PaneSlider(upi);") == 1, $"{Cnt(bars, "new Slider")} sliders")),
    };
    Console.WriteLine("  source pins for §59.44 (deletion and gross edits only; the screen run is the wiring gate):");
    foreach (var (what, (ok, why)) in pins)
    {
        Console.WriteLine($"    {(ok ? "PASS" : "FAIL")}  {what}{(ok || why.Length == 0 ? "" : "  :: " + why)}");
        if (!ok) sliderFailed = true;
    }
}
Console.WriteLine();

// ---- 17. §63 (OWNER RULING, 2026-11-29): PANE COLOURS FOLLOW THE PAGE ----
//
// Supersedes §27 for FloatingWindow (Settings, Export, Brushes, Objects,
// History) and CanvasPane (Layers, Precision, Comments), while leaving
// PageTheme.Panel untouched for non-pane bars and pills (BottomMenu,
// SelectionChrome, GridPointEditor, StatusPlate) and leaving ToolWheel, the
// top glass bars and menus/flyouts unchanged.
Console.WriteLine("== 17. §63 (owner ruling, 2026-11-29): pane colours follow the page, shadow on light pages, all pane inks on floor ==");
bool paneColoursFailed = false;
int sec17Checks = 0, sec17Passed = 0;
void Check17(bool ok, string what, string? detail = null)
{
    sec17Checks++;
    if (ok) { sec17Passed++; Console.WriteLine($"  PASS  {what}"); }
    else { paneColoursFailed = true; Console.WriteLine($"  FAIL  {what}{(detail is { Length: > 0 } ? "  :: " + detail : "")}"); }
}
{
    const double LitTextFloor = 4.5;
    const double LitMarkFloor = 3.0;
    const double LitTrackTarget = 3.05;

    Check17(Math.Abs(PagePlate.PaneStep - 4.0) < 1e-9, $"PagePlate.PaneStep is the named 4.0 L* step ({PagePlate.PaneStep:F1})");

    // 17a. Explicit endpoints: OLED black (#000000) and pure white (#FFFFFF).
    var oledBlack = Color.FromArgb(255, 0x00, 0x00, 0x00);
    var pureWhite = Color.FromArgb(255, 0xFF, 0xFF, 0xFF);
    PageTheme.SetGrounds(Color.FromArgb(255, 0xF7, 0xF6, 0xF1), oledBlack);
    Check17(PageTheme.PaneFill.Equals(oledBlack) && PagePlate.Pane(oledBlack).Equals(oledBlack),
            "OLED black page (#000000) gives an exact #000000 pane", Hex(PageTheme.PaneFill));
    Check17(!PageTheme.PaneHasShadow && !PagePlate.PaneShadow(oledBlack),
            "OLED black page (#000000) has the pane shadow OFF");
    Check17(!Over(PageTheme.PaneRule, oledBlack).Equals(oledBlack),
            "OLED black pane keeps a visible PaneRule outline edge on #000000", Hex(Over(PageTheme.PaneRule, oledBlack)));

    PageTheme.SetGrounds(Color.FromArgb(255, 0x0F, 0x0E, 0x10), pureWhite);
    Check17(PageTheme.PaneFill.Equals(pureWhite) && PagePlate.Pane(pureWhite).Equals(pureWhite),
            "Pure white page (#FFFFFF) gives an exact #FFFFFF pane", Hex(PageTheme.PaneFill));
    Check17(PageTheme.PaneHasShadow && PagePlate.PaneShadow(pureWhite),
            "Pure white page (#FFFFFF) has the pane shadow ON");

    // Plain White paper (#FCFCFC) also clamps to #FFFFFF with shadow ON.
    var plainWhite = GroundOf(PaperKind.PlainWhite);
    PageTheme.SetGrounds(Color.FromArgb(255, 0x0F, 0x0E, 0x10), plainWhite);
    Check17(PageTheme.PaneFill.Equals(pureWhite) && PageTheme.PaneHasShadow,
            "Plain White paper (#FCFCFC) gives a #FFFFFF pane with the shadow ON", Hex(PageTheme.PaneFill));

    // 17b. Table over the nine shipped papers + OLED black + pure white + default/pinned/base grounds.
    Console.WriteLine();
    Console.WriteLine("| page | page hex | page L* | pane hex | pane L* | dL* | shadow | PaneInk | text ratio | caption ratio | muted ratio | link worst | rail | fill | rule hex |");
    Console.WriteLine("|---|---|---|---|---|---|---|---|---|---|---|---|---|---|---|");
    var namedPages = papers.Select(p => (p.Name, Ground: GroundOf(p.Kind)))
                           .Concat(extra)
                           .Append(("pure white #FFFFFF", pureWhite))
                           .ToArray();
    bool namedAllOk = true;
    string namedFailWhy = "";
    foreach (var (name, pg) in namedPages)
    {
        Color? firstPane = null;
        bool? firstShadow = null;
        Color? firstInk = null;
        foreach (var (sname, shell) in themeSources)
        {
            PageTheme.Accent = HexColor("#D97757");
            PageTheme.SetGrounds(shell ?? pg, pg);
            var pane = PageTheme.PaneFill;
            bool sh = PageTheme.PaneHasShadow;
            var ink = PageTheme.PaneInk;
            var cap = Over(PageTheme.PaneCaption, pane);
            var mut = Over(PageTheme.PaneMuted, pane);
            var rule = Over(PageTheme.PaneRule, pane);
            var rail = PageTheme.PaneSliderRail;
            double lg = L(pg), lp = L(pane);
            bool darkPage = lg < PagePlate.BaseSplit;

            firstPane ??= pane;
            firstShadow ??= sh;
            firstInk ??= ink;
            bool themeInv = pane.Equals(firstPane.Value) && sh == firstShadow.Value && ink.Equals(firstInk.Value);
            bool dirOk = darkPage
                ? (pg.Equals(oledBlack) ? pane.Equals(oledBlack) : lp < lg)
                : (pg.Equals(pureWhite) ? pane.Equals(pureWhite) : lp > lg);
            bool shadowOk = sh == !darkPage;
            double rInk = Math.Min(Ratio(ink, pane), Ratio(ink, PageTheme.HoverOver(pane, ink)));
            double rBand = Math.Min(
                Ratio(ink, Over(PageTheme.PaneWash(0x24), pane)),
                Math.Min(Ratio(ink, Over(PageTheme.PaneWash(26), pane)), Ratio(ink, Over(PageTheme.PaneWash(0x14), pane))));
            double rCap = Ratio(cap, pane);
            double rMut = Ratio(mut, pane);
            double rRail = Ratio(rail, pane);
            double rFillWorst = 99, rLinkWorst = 99;
            foreach (var acc in accents)
            {
                PageTheme.Accent = HexColor(acc);
                rFillWorst = Math.Min(rFillWorst, Ratio(PageTheme.PaneSliderFill, pane));
                var lnk = PageTheme.PaneLink;
                rLinkWorst = Math.Min(rLinkWorst, Math.Min(Ratio(lnk, pane), Ratio(lnk, PageTheme.HoverOver(pane, ink))));
            }
            PageTheme.Accent = HexColor("#D97757");
            bool ruleOk = !rule.Equals(pane);
            bool nonPaneKept = PageTheme.Panel.Equals(PagePlate.Panel(pg))
                               && Math.Abs(L(PageTheme.Panel) - lg) >= PagePlate.PanelSeparation - 1e-6;
            bool rowOk = pane.A == 255 && themeInv && dirOk && shadowOk && ruleOk && nonPaneKept
                         && rInk >= LitTextFloor && rBand >= LitTextFloor && rCap >= LitTextFloor
                         && rMut >= LitMarkFloor && rLinkWorst >= LitTextFloor
                         && rRail >= LitTrackTarget - 1e-9 && rFillWorst >= LitTrackTarget - 1e-9;
            if (!rowOk && namedAllOk)
                namedFailWhy = $"{name} ({sname}): pane={Hex(pane)} dir={dirOk} sh={shadowOk} ink={rInk:F2} band={rBand:F2} cap={rCap:F2} mut={rMut:F2} link={rLinkWorst:F2} rail={rRail:F2} fill={rFillWorst:F2}";
            if (!rowOk) namedAllOk = false;

            if (shell != null && sname.StartsWith("dark"))
            {
                Console.WriteLine($"| {name} | `{Hex(pg)}` | {lg:F2} | `{Hex(pane)}` | {lp:F2} | {lp - lg:+0.00;-0.00;0.00} | {(sh ? "on" : "off")} | `{Hex(ink)}` | {Ratio(ink, pane):F2}:1 | {rCap:F2}:1 | {rMut:F2}:1 | {rLinkWorst:F2}:1 | {rRail:F2}:1 | {rFillWorst:F2}:1 | `{Hex(rule)}` |");
            }
        }
    }
    PageTheme.Accent = accentWas;
    Console.WriteLine();
    Check17(namedAllOk, "all 9 shipped papers + OLED black + pure white + default/pinned/base grounds (x 3 theme sources x 7 accents): direction, shadow, non-pane Panel preservation, and all ink/caption/muted/link/slider/wash/outline floors hold", namedFailWhy);

    // 17c. Sweep of page colours across sRGB: 15-step lattice (5,832 colours, hits #000000 and #FFFFFF) x 7 accents,
    // plus 5-step lattice (140,608 colours) for direction, shadow and ink floors.
    int sweep15 = 0, bad15 = 0;
    string firstBad15 = "";
    double minInk15 = 99, minCap15 = 99, minMut15 = 99, minLink15 = 99, minRail15 = 99, minFill15 = 99;
    var shellDark = Color.FromArgb(255, 0x0F, 0x0E, 0x10);
    for (int r = 0; r < 256; r += 15)
        for (int g = 0; g < 256; g += 15)
            for (int b = 0; b < 256; b += 15)
            {
                sweep15++;
                var pg = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                PageTheme.Accent = HexColor("#D97757");
                PageTheme.SetGrounds(shellDark, pg);
                var pane = PageTheme.PaneFill;
                double lg = L(pg), lp = L(pane);
                bool dark = lg < PagePlate.BaseSplit;
                bool dirOk = dark
                    ? (pg.Equals(oledBlack) ? pane.Equals(oledBlack) : lp < lg)
                    : (pg.Equals(pureWhite) ? pane.Equals(pureWhite) : lp > lg);
                bool shOk = PageTheme.PaneHasShadow == !dark;
                var ink = PageTheme.PaneInk;
                var hov = PageTheme.HoverOver(pane, ink);
                double ri = Math.Min(Ratio(ink, pane), Ratio(ink, hov));
                double rc = Ratio(Over(PageTheme.PaneCaption, pane), pane);
                double rm = Ratio(Over(PageTheme.PaneMuted, pane), pane);
                double rr = Ratio(PageTheme.PaneSliderRail, pane);
                bool ruleOk = !Over(PageTheme.PaneRule, pane).Equals(pane);
                minInk15 = Math.Min(minInk15, ri);
                minCap15 = Math.Min(minCap15, rc);
                minMut15 = Math.Min(minMut15, rm);
                minRail15 = Math.Min(minRail15, rr);
                double rf = 99, rl = 99;
                foreach (var acc in accents)
                {
                    PageTheme.Accent = HexColor(acc);
                    rf = Math.Min(rf, Ratio(PageTheme.PaneSliderFill, pane));
                    var lnk = PageTheme.PaneLink;
                    rl = Math.Min(rl, Math.Min(Ratio(lnk, pane), Ratio(lnk, hov)));
                }
                minFill15 = Math.Min(minFill15, rf);
                minLink15 = Math.Min(minLink15, rl);
                if (!dirOk || !shOk || !ruleOk || ri < LitTextFloor - 1e-9 || rc < LitTextFloor - 1e-9
                    || rm < LitMarkFloor - 1e-9 || rl < LitTextFloor - 1e-9
                    || rr < LitTrackTarget - 1e-9 || rf < LitTrackTarget - 1e-9)
                {
                    if (bad15 == 0) firstBad15 = $"{Hex(pg)}->pane {Hex(pane)} dir={dirOk} sh={shOk} ink={ri:F3} cap={rc:F3} mut={rm:F3} lnk={rl:F3} rail={rr:F3} fill={rf:F3}";
                    bad15++;
                }
            }
    PageTheme.Accent = accentWas;
    Check17(bad15 == 0,
            $"15-step sRGB page sweep ({sweep15:N0} pages x 7 accents = {sweep15 * accents.Length:N0} combinations): strict darker/lighter direction, shadow rule, and every floor hold (worst ink {minInk15:F2}:1, caption {minCap15:F2}:1, muted {minMut15:F2}:1, link {minLink15:F2}:1, rail {minRail15:F2}:1, fill {minFill15:F2}:1)",
            firstBad15);

    int sweep5 = 0, inv5 = 0;
    for (int r = 0; r < 256; r += 5)
        for (int g = 0; g < 256; g += 5)
            for (int b = 0; b < 256; b += 5)
            {
                sweep5++;
                var pg = Color.FromArgb(255, (byte)r, (byte)g, (byte)b);
                var pane = PagePlate.Pane(pg);
                double lg = L(pg), lp = L(pane);
                bool dark = lg < PagePlate.BaseSplit;
                if ((dark && lp > lg + 1e-9) || (!dark && lp < lg - 1e-9) || PagePlate.PaneShadow(pg) != !dark)
                    inv5++;
            }
    Check17(inv5 == 0, $"5-step sRGB page sweep ({sweep5:N0} colours): 0 lightness inversions and 0 shadow-side mismatches");

    // 17d. The 9-slice baked shadow (r = 16 FloatingWindow, r = 12 CanvasPane).
    foreach (int rad in new[] { 16, 12 })
    {
        var (bgra, side, slice) = PagePlate.BakePaneShadow(rad);
        int Alpha(int x, int y) => bgra[(y * side + x) * 4 + 3];
        int mid = side / 2;
        int outerMax = 0;
        for (int i = 0; i < side; i++)
        {
            outerMax = Math.Max(outerMax, Math.Max(Alpha(i, 0), Alpha(i, side - 1)));
            outerMax = Math.Max(outerMax, Math.Max(Alpha(0, i), Alpha(side - 1, i)));
        }
        int top1 = Alpha(mid, PagePlate.PaneShadowBleed - 1);
        int side1 = Alpha(PagePlate.PaneShadowBleed - 1, mid);
        int bot1 = Alpha(mid, side - PagePlate.PaneShadowBleed);
        bool centreUniform = true;
        for (int c = 1; c < PagePlate.PaneShadowCentre; c++)
        {
            if (Alpha(slice + c, side - PagePlate.PaneShadowBleed) != Alpha(slice, side - PagePlate.PaneShadowBleed)) centreUniform = false;
            if (Alpha(PagePlate.PaneShadowBleed - 1, slice + c) != Alpha(PagePlate.PaneShadowBleed - 1, slice)) centreUniform = false;
        }
        Check17(outerMax == 0 && bot1 > side1 && side1 > top1 && top1 > 0 && bot1 >= 15 && bot1 <= 32 && centreUniform,
                $"baked 9-slice shadow (r={rad}, {side}x{side}, slice={slice}): outer border 0, downward offset (bot {bot1} > side {side1} > top {top1} > 0), uniform stretch strip");
    }

    var emptyRect = PagePlate.PaneShadowRect(0, 0, 320, 0);
    var liveRect = PagePlate.PaneShadowRect(14, 60, 516, 724);
    Check17(emptyRect == (0, 0, 0, 0)
            && liveRect == (14 - PagePlate.PaneShadowBleed, 60 - PagePlate.PaneShadowBleed,
                            516 + 2 * PagePlate.PaneShadowBleed, 724 + 2 * PagePlate.PaneShadowBleed),
            "PagePlate.PaneShadowRect returns zero size before layout and exact bleed-inflated bounds once measured");

    // 17e. Source pins: touched panes vs untouched bars/dial, plus measure/popup/shadow safety.
    string Raw(string rel) => File.ReadAllText(FindUp(rel) ?? throw new FileNotFoundException(rel));
    string CodeOf(string rel) => QuillProof.SourcePins.Code(Raw(rel));
    (bool Ok, string Why) In(string code, string member, params string[] inOrder) => QuillProof.SourcePins.PinIn(code, member, inOrder);
    (bool Ok, string Why) Absent(string code, string member, params string[] needles) => QuillProof.SourcePins.AbsentIn(code, member, needles);
    int Cnt(string code, string needle) => QuillProof.SourcePins.Count(code, needle);

    var fw = CodeOf(Path.Combine("src", "Quill", "Controls", "FloatingWindow.cs"));
    var cp = CodeOf(Path.Combine("src", "Quill", "Controls", "CanvasPane.cs"));
    var ps = CodeOf(Path.Combine("src", "Quill", "Controls", "PaneShadow.cs"));
    var sw = CodeOf(Path.Combine("src", "Quill", "Controls", "SettingsWindow.cs"));
    var bw = CodeOf(Path.Combine("src", "Quill", "Controls", "BrushesWindow.cs"));
    var ew = CodeOf(Path.Combine("src", "Quill", "Controls", "ExportWindow.cs"));
    var ow = CodeOf(Path.Combine("src", "Quill", "Controls", "ObjectsWindow.cs"));
    var bm = CodeOf(Path.Combine("src", "Quill", "Controls", "BottomMenu.cs"));
    var sc = CodeOf(Path.Combine("src", "Quill", "Controls", "SelectionChrome.cs"));
    var gp = CodeOf(Path.Combine("src", "Quill", "Controls", "GridPointEditor.cs"));
    var tw = CodeOf(Path.Combine("src", "Quill", "Controls", "ToolWheel.cs"));

    Check17(In(fw, "private void PaintPanel()",
               "if (PageTheme.Glass) _glass.Follow();",
               "_panel.Background = PageTheme.Glass ? _glass : new SolidColorBrush(PageTheme.PaneFill);",
               "_panel.BorderBrush = new SolidColorBrush(PageTheme.PaneRule);",
               "SyncShadow();",
               "foreach (var (word, rule) in _tabMarks)",
               "word.Foreground = new SolidColorBrush(PageTheme.PaneInk);",
               "rule.Background = new SolidColorBrush(PageTheme.PaneInk);").Ok
            && Absent(fw, "private void PaintPanel()", "PageTheme.Panel", "PageTheme.OnPanel", "PageTheme.PanelOutline", "PaneShadow.Sync").Ok
            && Cnt(fw, "GlassEdgeBrush") == 0,
            "FloatingWindow.PaintPanel paints glass or PaneFill (§81), PaneRule outline, SyncShadow, and PaneInk (no Panel or GlassEdgeBrush left)");

    Check17(In(fw, "private FloatingWindow(Panel host, double width, double height)",
               "_panel = new Border { Width = width, Height = height, MinWidth = MinW, MinHeight = MinH, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, CornerRadius = new CornerRadius(Radius), BorderThickness = new Thickness(PanelBorder), };",
               "_shadow = PaneShadow.Create((int)Radius, hollow: true);",
               "_shadowHost = PaneShadow.CreateHost(_shadow);",
               "Canvas.SetZIndex(_shadowHost, ShadowZIndex);",
               "_host.Children.Add(_shadowHost);",
               "_popup = new Popup { Child = _panel, ShouldConstrainToRootBounds = true, };",
               "_popup.Opened += (_, _) => SyncShadow();",
               "_popup.Closed += (_, _) => SyncShadow();",
               "_panel.SizeChanged += (_, _) => { SyncShadow(); PlaceRim(); Resized?.Invoke(); };",
               "_panel.RegisterPropertyChangedCallback(UIElement.VisibilityProperty, (_, _) => SyncShadow());").Ok
            && In(fw, "private void ApplyGeometry()",
                  "_panel.Width = w; _panel.Height = h; _popup.HorizontalOffset = org.X + left; _popup.VerticalOffset = org.Y + top; SyncShadow();").Ok
            && In(fw, "private void SyncShadow()",
                  "if (_host.ActualWidth <= 0 || _host.ActualHeight <= 0 || ShadowRect is not { Width: > 0, Height: > 0 } b)",
                  "_shadow.Visibility = Visibility.Collapsed;",
                  "PaneShadow.Place(_shadow, b.X, b.Y, b.Width, b.Height);",
                  "PaneShadow.Sync(_shadow);").Ok
            && In(fw, "public void Hide()", "_closing = true;", "_panel.IsHitTestVisible = false;", "Fade(1, 0, 120, () =>",
                  "_popup.IsOpen = false;", "_closing = false;", "SyncShadow();", "Closed?.Invoke();").Ok
            // the fade cannot leave a window open or see-through: End runs on completion and on failure
            && In(fw, "private void Fade(double from, double to, int ms, Action after)",
                  "void End() { _anim = null; _panel.Opacity = 1; _shadow.Opacity = 1; after(); }",
                  "if (ReferenceEquals(_anim, run)) End();", "catch { End(); }").Ok
            && Cnt(fw, "public bool IsOpen => _popup?.IsOpen == true && !_closing;") == 1
            && In(fw, "public void Show()", "_closing = false;", "_panel.IsHitTestVisible = true;", "_popup.IsOpen = true;").Ok
            && Cnt(fw, "_popupRoot") == 0 && Cnt(fw, "ShadowBleed") == 0,
            "FloatingWindow popup Child is _panel itself (exact panel size, zero bleed margin), and _shadow lives in _host as a non-hit-testable Canvas child synced from Bounds");

    Check17(In(fw, "private void ShowTab(int index, double? scrollTo = null)",
               "using (ChromeUi.PaneInk())",
               "content = _tabs[index].Build();").Ok
            && In(ew, "private void Sync()", "using var scope = ChromeUi.PaneInk();").Ok,
            "FloatingWindow.ShowTab and ExportWindow.Sync build inside ChromeUi.PaneInk() so Export, Objects and History take PaneInk/PaneCaption/PaneRule");

    Check17(In(ps, "public static Canvas CreateHost(Image shadow)",
               "Width = 0, Height = 0, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Children = { shadow },").Ok
            && In(ps, "public static Image Create(int cornerRadius, bool hollow = false)",
                  "Width = 0, Height = 0, NineGrid = new Thickness(slice), Stretch = Stretch.Fill, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed,").Ok
            && In(ps, "public static void Sync(Image shadow)",
                  "if (!PageTheme.PaneHasShadow || shadow.Width <= 0 || shadow.Height <= 0)",
                  "shadow.Visibility = Visibility.Collapsed;").Ok
            && Cnt(ps, "NineGrid = new Thickness(slice)") == 1
            && Cnt(ps, "HorizontalAlignment.Stretch") == 0 && Cnt(ps, "VerticalAlignment.Stretch") == 0
            && Cnt(ps, "IsHitTestVisible = true") == 0 && Cnt(ps, "IsHitTestVisible = false") == 2
            && In(cp, "public CanvasPane(Panel host, PanelLayout layout, string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)",
                  "_shadow = PaneShadow.Create((int)PlateRadius);",
                  "var shadowHost = PaneShadow.CreateHost(_shadow);",
                  "_root.SizeChanged +=",
                  "PaneShadow.Place(_shadow, 0, 0, e.NewSize.Width, e.NewSize.Height);",
                  "Children = { shadowHost, _root },").Ok
            && Absent(cp, "public CanvasPane(Panel host, PanelLayout layout, string id, string title, Func<FrameworkElement> build, PanelLayout.Anchor home, int order, double width = 300)",
                      "Children = { _shadow, _root }").Ok,
            "PaneShadow and CanvasPane never place an unsized Stretch.Fill Image in a measuring parent: _shadow has explicit Width/Height (Left/Top, IsHitTestVisible = false) inside a 0x0 Canvas");

    Check17(Cnt(sw, "PageTheme.Panel") == 0 && Cnt(sw, "PageTheme.OnPanel") == 0
            && Cnt(bw, "PageTheme.Panel") == 0 && Cnt(bw, "PageTheme.OnPanel") == 0 && Cnt(bw, "PageTheme.SurfaceAlt") == 0
            && Cnt(ow, "PageTheme.Ground") == 0,
            "SettingsWindow, BrushesWindow and ObjectsWindow have zero leftover PageTheme.Panel/OnPanel/SurfaceAlt/Ground references");

    Check17(Cnt(bm, "new SolidColorBrush(PageTheme.BareFill)") == 2 && Cnt(bm, "PageTheme.Panel") == 0 && Cnt(bm, "PageTheme.OnPanel") == 0
            && Cnt(sc, "new SolidColorBrush(PageTheme.BareFill)") == 1 && Cnt(sc, "PageTheme.Panel") == 0 && Cnt(sc, "PageTheme.OnPanel") == 0
            && Cnt(gp, "new SolidColorBrush(PageTheme.Panel)") == 2
            && Cnt(tw, "Shadow") == 0 && Cnt(tw, "PaneShadow") == 0,
            "the selection's two rows (BottomMenu, SelectionChrome) stand on the page's own colour (76.8), GridPointEditor stays on PageTheme.Panel and ToolWheel keeps zero shadow");

    // 17f. §81: glass. The page is seen through the window, and everything written on it is still read.
    {
        var refInk = PageTheme.PaneInk; var refCap = PageTheme.PaneCaption; var refLink = PageTheme.PaneLink; var refWash = PageTheme.PaneWash(0x24);
        PageTheme.SetGlass(true); PageTheme.SetGlass(false);
        Check17(PageTheme.PaneInk.Equals(refInk) && PageTheme.PaneCaption.Equals(refCap) && PageTheme.PaneLink.Equals(refLink) && PageTheme.PaneWash(0x24).Equals(refWash)
                && PageTheme.GlassLimit.Equals(PageTheme.PaneFill) && PageTheme.PanePlate.Equals(PageTheme.PaneFill) && PageTheme.PaneBand(refWash).Equals(Over(refWash, PageTheme.PaneFill)),
                "§81: with the glass off every colour of a pane is what it was");

        int seen = 0, bad = 0, blankOff = 0; string firstBad = "";
        double gInk = 99, gCap = 99, gLink = 99, gWash = 99;
        var steps = new byte[] { 0, 32, 64, 96, 128, 160, 192, 224, 255 };
        void Page(string name, Color pg)
        {
            PageTheme.SetGrounds(shellDark, pg);
            Color ink = PageTheme.PaneInk, cap = PageTheme.PaneCaption, link = PageTheme.PaneLink, wash = PageTheme.PaneWash(0x24);
            var blank = PageTheme.ThroughGlass(pg); var pane = PageTheme.PaneFill;
            if (Math.Abs(blank.R - pane.R) > 1 || Math.Abs(blank.G - pane.G) > 1 || Math.Abs(blank.B - pane.B) > 1) { blankOff++; if (firstBad == "") firstBad = $"{name}: blank paper {Hex(blank)}, pane {Hex(pane)}"; }
            double pInk = 99, pCap = 99, pLink = 99; Color dark = pane, light = pane;
            foreach (var r in steps) foreach (var g in steps) foreach (var b in steps)
            {
                seen++;
                var on = PageTheme.ThroughGlass(Color.FromArgb(255, r, g, b));
                double i = Ratio(ink, on), c = Ratio(Over(cap, on), on), l = Ratio(link, on), w = Ratio(ink, Over(wash, on));
                pInk = Math.Min(pInk, i); pCap = Math.Min(pCap, c); pLink = Math.Min(pLink, l);
                gInk = Math.Min(gInk, i); gCap = Math.Min(gCap, c); gLink = Math.Min(gLink, l); gWash = Math.Min(gWash, w);
                if (L(on) < L(dark)) dark = on; if (L(on) > L(light)) light = on;
                if (i < LitTextFloor - 0.02 || c < LitTextFloor - 0.02 || w < LitTextFloor - 0.02 || l < LitMarkFloor - 0.02)
                { if (bad++ == 0) firstBad = $"{name}: behind #{r:X2}{g:X2}{b:X2} seen {Hex(on)} ink {i:F2} caption {c:F2} link {l:F2} washed {w:F2}"; }
            }
            if (name.Length > 0) Console.WriteLine($"| {name} | `{Hex(pane)}` | `{Hex(PageTheme.GlassLimit)}` | `{Hex(dark)}` to `{Hex(light)}` | {pInk:F2}:1 | {pCap:F2}:1 | {pLink:F2}:1 |");
        }
        PageTheme.SetGlass(true);
        Console.WriteLine();
        Console.WriteLine("| page | pane | furthest the glass goes | seen over any ink | words, worst | captions, worst | links, worst |");
        Console.WriteLine("|---|---|---|---|---|---|---|");
        foreach (var (name, pg) in namedPages) Page(name, pg);
        for (int r = 0; r < 256; r += 51) for (int g = 0; g < 256; g += 51) for (int b = 0; b < 256; b += 51) Page("", Color.FromArgb(255, (byte)r, (byte)g, (byte)b));
        PageTheme.SetGlass(false);
        Console.WriteLine();
        Check17(bad == 0 && blankOff == 0, $"§81: over {seen:N0} pairs of page and ink behind the glass the words keep {LitTextFloor}:1, links {LitMarkFloor}:1, and blank paper looks like the pane (worst words {gInk:F2}, captions {gCap:F2}, washed {gWash:F2}, links {gLink:F2})", firstBad);

        bool rimOk = true; string rimWhy = "";
        foreach (var on in Enum.GetValues<GlassEdge.Ground>())
            foreach (double dpi in new[] { 1.0, 1.25, 1.5, 2.0, 2.5 })
            {
                var (p, side) = GlassEdge.Bake(dpi, on);
                int A(int x, int y) => p[(y * side + x) * 4 + 3]; int W(int x, int y) => p[(y * side + x) * 4];
                int mid = side / 2, near = (int)(dpi * .5), far = side - 1 - near, corner = Enumerable.Range(0, side / 2).Max(k => Math.Max(W(k, k), W(k + 1, k)));
                bool still = true;   // the stretched part is the same all along
                for (int k = 0; k < side; k++) if (A(mid - 1, k) != A(mid + 1, k) || A(k, mid - 1) != A(k, mid + 1)) still = false;
                bool whole = true; for (int k = 0; k < p.Length; k += 4) if (p[k] > p[k + 3]) whole = false;
                bool ok = A(0, 0) == 0 && A(side - 1, side - 1) == 0 && A(mid, mid) == 0 && still && whole
                          && W(mid, near) > W(mid, far) && W(near, mid) > W(far, mid) && corner >= .8 * W(mid, near) && side == GlassEdge.SlicePixels(dpi) * 2 + 4;
                if (!ok) { rimOk = false; rimWhy = $"{on} at {dpi}: top {W(mid, near)} bottom {W(mid, far)} left {W(near, mid)} right {W(far, mid)} corner {corner} middle {A(mid, mid)} still {still} whole {whole}"; }
            }
        Check17(rimOk, "§81: the light on the edge is brightest at the upper left, nothing in the middle and outside, the same along each side", rimWhy);

        var (full, fs, _) = PagePlate.BakePaneShadow(16); var cut = (byte[])full.Clone(); GlassEdge.Hollow(cut, fs, PagePlate.PaneShadowBleed, 16);
        int mid2 = fs / 2, edge = PagePlate.PaneShadowBleed; int At(byte[] b, int x, int y) => b[(y * fs + x) * 4 + 3];
        Check17(At(cut, mid2, mid2) == 0 && At(cut, mid2, edge + 3) == 0 && At(full, mid2, mid2) > 20
                && Enumerable.Range(0, edge).All(y => At(cut, mid2, y) == At(full, mid2, y) && At(cut, mid2, fs - 1 - y) == At(full, mid2, fs - 1 - y)),
                "§81: the shadow under a glass window is hollow, and unchanged outside it");

        var lg = CodeOf(Path.Combine("src", "Quill", "Helpers", "LiquidGlass.cs"));
        Check17(Cnt(lg, "Timer") == 0 && Cnt(lg, "Rendering") == 0 && Cnt(lg, "Storyboard") == 0 && Cnt(lg, "Animation") == 0
                && Cnt(fw, "GlassPolicy.Start();") == 1
                && In(lg, "private static bool Wanted()", "AdvancedEffectsEnabled: false", "return false;", "HighContrast: true", "return false;", "EnergySaverStatus.On", "return false;", "return true;").Ok
                && In(lg, "private void Build()", "CreateBackdropBrush()", "PageTheme.GlassLimit", "catch", "CompositionBrush = null;").Ok
                && In(fw, "private void PlaceRim()", "if (!PageTheme.Glass) { _rim.Visibility = Visibility.Collapsed; return; }").Ok
                && In(fw, "public void Show()", "if (_scroller.Content == null || !_built.ContainsKey(_active)) ShowTab(_active);").Ok,
                "§81: nothing on the glass moves, it gives way to Windows' own switches, and a window opened after a page turn is built in the new page's ink");
    }

    Console.WriteLine($"  section 17 checks: {sec17Passed}/{sec17Checks} passed");
}
Console.WriteLine();

// ---- 9. THE GATE, and it is loud -------------------------------------
//
// Job 3: a non-zero exit, not a printed line. Section 2's per-paper FLAG loop
// and its "worst muted:panel" summary already said this in text; text is what
// a screen run reads and a CI step does not. Only the NINE SHIPPED PAPERS gate
// the exit code - section 4's whole-gamut sweep is EXPECTED to reach under the
// floor on an arbitrary custom page colour (§27 measured 2.726:1 there) and
// that is a stated, accepted limit rather than a regression, so it stays a
// printed number and nothing here reads it.
Console.WriteLine("== 9. GATE ==");
if (panelProofFailed)
{
    Console.WriteLine("  FAIL: muted-on-panel is under the 3:1 floor on a shipped paper - see section 2.");
    Console.Error.WriteLine("PanelProof FAILED: muted-on-panel is under the 3:1 floor on a shipped paper - see section 2.");
    return 1;
}
// Item 2.1 gates the same way and for the same reason. A section that only
// PRINTS "UNDER THE FLOOR" is a section nobody reads on the run that breaks it.
if (pageInkFailed)
{
    Console.WriteLine("  FAIL: the page-keyed ink is under the 3:1 floor on a shipped paper - see section 10.");
    Console.Error.WriteLine("PanelProof FAILED: the page-keyed ink is under the 3:1 floor on a shipped paper - see section 10.");
    return 1;
}
if (editorFailed)
{
    Console.WriteLine("  FAIL: the text editor's ink is under the 3:1 floor on a shipped paper - see section 11.");
    Console.Error.WriteLine("PanelProof FAILED: the text editor's ink is under the 3:1 floor on a shipped paper - see section 11.");
    return 1;
}
if (statusFailed)
{
    Console.WriteLine("  FAIL: the status line's text or action is under 4.5:1 on a shipped paper - see section 12.");
    Console.Error.WriteLine("PanelProof FAILED: the status line's text or action is under 4.5:1 on a shipped paper - see section 12.");
    return 1;
}
if (restoreFailed)
{
    Console.WriteLine("  FAIL: Restore Default Settings' link or caption is under 4.5:1 on a shipped paper - see section 13.");
    Console.Error.WriteLine("PanelProof FAILED: Restore Default Settings' link or caption is under 4.5:1 on a shipped paper - see section 13.");
    return 1;
}
if (pinsFailed)
{
    Console.WriteLine("  FAIL: a §59 call site no longer reads its token - see section 14.");
    Console.Error.WriteLine("PanelProof FAILED: a §59 call site no longer reads its token - see section 14.");
    return 1;
}
if (paneFailed)
{
    Console.WriteLine("  FAIL: a pane's plate is not opaque panel colour, or a word on it is under 4.5:1, or a §59.27 pin broke - see section 15.");
    Console.Error.WriteLine("PanelProof FAILED: a pane's plate is not opaque panel colour, or a word on it is under 4.5:1, or a §59.27 pin broke - see section 15.");
    return 1;
}
if (sliderFailed)
{
    Console.WriteLine("  FAIL: a pane slider's track (empty or filled) is under 3.05:1 (the 3:1 floor plus 0.05) on the plate, or a §59.44 pin broke - see section 16.");
    Console.Error.WriteLine("PanelProof FAILED: a pane slider's track is under 3.05:1 on the plate, or a §59.44 pin broke - see section 16.");
    return 1;
}
if (paneColoursFailed)
{
    Console.WriteLine("  FAIL: a §63 pane-colour, shadow, ink-floor or wiring check failed - see section 17.");
    Console.Error.WriteLine("PanelProof FAILED: a §63 pane-colour, shadow, ink-floor or wiring check failed - see section 17.");
    return 1;
}
Console.WriteLine("  PASS: muted-on-panel clears the 3:1 floor on all nine shipped papers.");
Console.WriteLine("  PASS: the status line's text and action clear 4.5:1 on all nine shipped papers, both app themes and Page, every accent preset.");
Console.WriteLine("  PASS: Restore Default Settings' link and caption clear 4.5:1 on the Settings panel, same sweep.");
Console.WriteLine("  PASS: the §59 call sites still name their tokens inside the members that use them (a pin, not a wiring proof).");
Console.WriteLine("  PASS: the page-keyed ink and muted ink (section 10; SelectionChrome's guides, no longer the panes') clear the 3:1 floor on all nine shipped papers.");
Console.WriteLine("  PASS: every pane stands on an opaque plate in the pane colour, and its rows, captions, chips and links clear 4.5:1 on it over anything drawn under it, on every shipped paper and the default page, both app themes and Page, every accent.");
Console.WriteLine("  PASS: the text editor's ink clears the 3:1 floor on all nine shipped papers, and over the gamut.");
Console.WriteLine("  PASS: both parts of a pane slider's track (empty and filled) clear 3.05:1 (the 3:1 floor plus 0.05) on the pane plate, on every shipped paper and the default page, both app themes and Page, every accent.");
Console.WriteLine("  PASS: §63 pane colours follow the page (±4.0 L*, #000000 on black, #FFFFFF on white), light-page 9-slice shadow on and dark-page shadow off, and all pane inks clear their floors across all papers and the sRGB sweep.");
return 0;
