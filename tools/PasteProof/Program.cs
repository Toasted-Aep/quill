using System.Text.RegularExpressions;
using Quill.Services;

// =====================================================================
// §59.4 and §59.5, measured against the SHIPPED functions.
//
//   Part A  (TODO 8.20) one Ctrl+V, one paste: every clipboard shape and
//           focus state through a model of the two handlers that both get
//           the key - the window's accelerator and the box's own paste -
//           with the box's Paste event firing or not, and Quill's own
//           Selection.Paste(0) re-raising that event or not.
//   Part B  (TODO 8.20) the markdown conversion: no paragraph mark added,
//           read back with RtfPlainText.
//   Part C  (TODO 8.22) a box's words from the RTF shapes RichEdit and Quill
//           write, including screen run 26's own boxes, byte for byte.
//   Part D  source pins: the app still routes through all three.
// =====================================================================

int fails = 0, checks = 0;
void Check(string name, bool ok, string detail = "")
{
    checks++;
    if (ok) return;
    fails++;
    Console.WriteLine($"  FAIL  {name}{(detail.Length > 0 ? "  :: " + detail : "")}");
}
static string Show(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\0", "\\0");

static string? FindUp(string rel)
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
    {
        var p = Path.Combine(d.FullName, rel);
        if (File.Exists(p)) return p;
    }
    return null;
}
static string Src(params string[] rel) =>
    File.ReadAllText(FindUp(Path.Combine(rel)) ?? throw new FileNotFoundException(Path.Combine(rel)));

// ---------------------------------------------------------------------
// Part A - the dispatch model
// ---------------------------------------------------------------------
// What the app does with one Ctrl+V, stated as a count of INSERTS:
//  * the window accelerator runs Accel(...) and performs its action;
//  * if a box has the key, the RichEditBox handles the key too. If its Paste
//    event fires, BoxEvent(...) decides: BoxDefault lets the box's own paste
//    run (one insert, when the clipboard has anything a box takes); any other
//    action marks the event handled - the default does not run - and performs
//    that action. If the event does not fire, the default runs.
//  * TextIntoBox is one insert: markdown text through SetText, anything else
//    through Selection.Paste(0). If Paste(0) re-raises the box's Paste event,
//    BoxEvent(selfPaste: true) must let the paste in progress through.
// The ORDER of the two handlers does not enter: the count is a sum, and the
// point of the fix is that only one of them can ever insert.
Console.WriteLine("Part A: one Ctrl+V, one paste (TODO 8.20)");

#if NEGATIVE_PASTE
// The pre-fix routing, restated from PasteAccel_Invoked at 3aaa9dc: bitmap
// first, then "TextBoxFocused || (HasPendingText && hasText)" pastes text into
// the box, then the canvas clipboard. The box had no Paste handler.
static PasteAction Accel(bool boxFocused, bool pending, ClipboardShape c) =>
    c.HasBitmap ? PasteAction.CanvasImage
    : (boxFocused || (pending && c.HasText)) ? PasteAction.TextIntoBox
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard
    : PasteAction.NotMine;
static PasteAction BoxEvent(ClipboardShape c, bool self) => PasteAction.BoxDefault;
Console.WriteLine("  NEGATIVE CONTROL: the pre-fix routing");
#else
static PasteAction Accel(bool boxFocused, bool pending, ClipboardShape c) => PasteRoute.ForAccelerator(boxFocused, pending, c);
static PasteAction BoxEvent(ClipboardShape c, bool self) => PasteRoute.ForBoxPasteEvent(c, self);
#endif

int Inserts(bool boxFocused, bool pending, ClipboardShape clip, string text, bool eventFires, bool reraises)
{
    int n = 0;
    void Perform(PasteAction a, bool depth)
    {
        switch (a)
        {
            case PasteAction.CanvasImage:
            case PasteAction.CanvasClipboard:
                n++;
                break;
            case PasteAction.TextIntoBox:
                if (!clip.HasText) break;                               // nothing to insert
                if (PasteRoute.ForText(text) == TextInsert.Markdown) { n++; break; }
                // Selection.Paste(0)
                if (reraises && eventFires && !depth)
                {
                    var again = BoxEvent(clip, true);
                    if (again == PasteAction.BoxDefault) n++;           // the paste in progress
                    else Perform(again, true);                          // handled: this one replaces it
                }
                else n++;
                break;
        }
    }
    Perform(Accel(boxFocused, pending, clip), false);
    if (boxFocused)
    {
        bool boxTakes = clip.HasText || clip.HasBitmap;
        if (eventFires)
        {
            var a = BoxEvent(clip, false);
            if (a == PasteAction.BoxDefault) { if (boxTakes) n++; }
            else Perform(a, false);
        }
        else if (boxTakes) n++;
    }
    return n;
}

int scen = 0, scenFail = 0;
foreach (bool boxFocused in new[] { true, false })
foreach (bool pending in new[] { false, true })
foreach (bool bmp in new[] { false, true })
foreach (bool txt in new[] { false, true })
foreach (bool canvasClip in new[] { false, true })
foreach (string text in new[] { "!", "#", "plain words", "**bold**" })
foreach (bool fires in new[] { true, false })
foreach (bool reraises in new[] { false, true })
{
    if (boxFocused && pending) continue;   // a focused box ends the pending caret
    var clip = new ClipboardShape(bmp, txt, canvasClip);
    int expected = boxFocused ? ((txt || bmp) ? 1 : 0)
                 : (bmp || (pending && txt) || canvasClip) ? 1 : 0;
    int got = Inserts(boxFocused, pending, clip, text, fires, reraises);
    scen++;
    if (got != expected)
    {
        scenFail++;
        if (scenFail <= 12)
            Check($"A1 scenario box={boxFocused} caret={pending} bitmap={bmp} text={txt}(\"{text}\") canvasClip={canvasClip} eventFires={fires} reraise={reraises}",
                  false, $"inserts {got}, expected {expected}");
    }
}
Check($"A1 every scenario inserts exactly what one paste should ({scen} scenarios)", scenFail == 0, $"{scenFail} wrong");
Console.WriteLine($"  {scen} scenarios, {scenFail} wrong");

// The owner's case and run 26's, named.
Check("A2 '!' Ctrl+V into a focused box inserts once (run 26 launch C: '!!')",
      Inserts(true, false, new(false, true, false), "!", true, false) == 1);
Check("A3 '#' Ctrl+V into a focused box inserts once (run 26 launch D: '##')",
      Inserts(true, false, new(false, true, false), "#", true, false) == 1);
Check("A4 an image on the clipboard with a box focused: one insert",
      Inserts(true, false, new(true, false, false), "", true, false) == 1);
Check("A5 a canvas paste with no box focused: one insert",
      Inserts(false, false, new(false, false, true), "", true, false) == 1);
Check("A6 text at a pending Text caret: one insert",
      Inserts(false, true, new(false, true, false), "plain words", true, false) == 1);
// The fix does not depend on the order: with a box focused the accelerator
// never acts, whatever the clipboard holds.
foreach (bool b in new[] { false, true })
foreach (bool t in new[] { false, true })
foreach (bool c in new[] { false, true })
    Check($"A7 accelerator with a box focused leaves it to the box (bitmap={b} text={t} canvasClip={c})",
          Accel(true, false, new(b, t, c)) == PasteAction.LeaveToBox);
Check("A8 Quill's own Paste(0) re-entering the box's event is let through",
      BoxEvent(new(false, true, false), true) == PasteAction.BoxDefault);
Check("A9 canvas menu with a box focused and text: into the box",
      PasteRoute.ForContextMenu(true, new(false, true, true)) == PasteAction.TextIntoBox);
Check("A10 canvas menu with no box: image, then canvas clipboard, then nothing",
      PasteRoute.ForContextMenu(false, new(true, true, true)) == PasteAction.CanvasImage &&
      PasteRoute.ForContextMenu(false, new(false, true, true)) == PasteAction.CanvasClipboard &&
      PasteRoute.ForContextMenu(false, new(false, true, false)) == PasteAction.NotMine);

// The markdown heuristic is the old one, kept exactly.
static bool OldLooksMarkdown(string text) =>
    text.Contains("**") || text.Contains("~~") || text.Contains("`") ||
    text.Split('\n').Any(l => l.StartsWith("#") || l.StartsWith("- ") || l.StartsWith("* "));
foreach (var s in new[] { "#", "!", "# h", "a\n- b", "x ** y", "~~s~~", "`c`", "* i", "*i*", "-no", "plain\r\n#tag", "" })
    Check($"A11 markdown heuristic unchanged for \"{Show(s)}\"", PasteRoute.LooksLikeMarkdown(s) == OldLooksMarkdown(s));
Check("A12 no clipboard text reads as a plain paste", PasteRoute.ForText(null) == TextInsert.ClipboardPaste);

// ---------------------------------------------------------------------
// Part B - the markdown conversion
// ---------------------------------------------------------------------
Console.WriteLine("Part B: markdown as rich text, no paragraph mark added (TODO 8.20)");
#if NEGATIVE_MARKDOWN
// The pre-fix MarkdownToRtf, restated from MainWindow at 3aaa9dc.
static string Md(string md)
{
    var sb = new System.Text.StringBuilder();
    sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033{\fonttbl{\f0\fnil\fcharset0 Lora;}{\f1\fnil\fcharset0 Courier New;}}");
    sb.Append(@"{\colortbl ;\red26\green26\blue26;}");
    sb.Append(@"\viewkind4\uc1\pars ");
    foreach (var rawLine in md.Split('\n'))
    {
        var line = rawLine.TrimEnd('\r');
        if (string.IsNullOrWhiteSpace(line)) { sb.Append(@"\par "); continue; }
        if (line.StartsWith("# ")) { sb.Append(@"\fs40\b ").Append(OldEscape(line[2..])).Append(@"\b0\fs32\par "); continue; }
        if (line.StartsWith("## ")) { sb.Append(@"\fs32\b ").Append(OldEscape(line[3..])).Append(@"\b0\fs32\par "); continue; }
        if (line.StartsWith("### ")) { sb.Append(@"\fs28\b ").Append(OldEscape(line[4..])).Append(@"\b0\fs32\par "); continue; }
        bool isList = line.StartsWith("- ") || line.StartsWith("* ");
        string content = isList ? line[2..] : line;
        if (isList) sb.Append(@"{\pntext\f0\'B7\tab}{\*\pn\pnlvlblt\pnf0\pnindent0{\pntxtb\'B7}}\fi-360\li360 ");
        string r = OldEscape(content);
        r = OldReplace(r, "**", @"\b ", @"\b0 ");
        r = OldReplace(r, "__", @"\b ", @"\b0 ");
        r = OldReplace(r, "*", @"\i ", @"\i0 ");
        r = OldReplace(r, "_", @"\i ", @"\i0 ");
        r = OldReplace(r, "~~", @"\strike ", @"\strike0 ");
        r = OldReplace(r, "`", @"{\f1 ", @" }");
        sb.Append(r).Append(@"\par ");
    }
    return sb.Append('}').ToString();
}
static string OldEscape(string s)
{
    var sb = new System.Text.StringBuilder();
    foreach (var c in s)
    {
        if (c == '\\' || c == '{' || c == '}') sb.Append('\\').Append(c);
        else if (c > 127) sb.Append(@"\u" + (int)c + "?");
        else sb.Append(c);
    }
    return sb.ToString();
}
static string OldReplace(string text, string pattern, string startRtf, string endRtf)
{
    var sb = new System.Text.StringBuilder();
    int pos = 0;
    bool state = false;
    while (pos < text.Length)
    {
        int idx = text.IndexOf(pattern, pos);
        if (idx < 0) { sb.Append(text[pos..]); break; }
        sb.Append(text[pos..idx]);
        sb.Append(state ? endRtf : startRtf);
        state = !state;
        pos = idx + pattern.Length;
    }
    return sb.ToString();
}
Console.WriteLine("  NEGATIVE CONTROL: the pre-fix MarkdownToRtf");
#else
static string Md(string md) => MarkdownRtf.Convert(md, "Lora", 16);
#endif
static int Count(string s, string what) { int n = 0; for (int i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++; return n; }
static bool Balanced(string rtf)
{
    int depth = 0;
    for (int i = 0; i < rtf.Length; i++)
    {
        if (rtf[i] == '\\') { i++; continue; }
        if (rtf[i] == '{') depth++;
        else if (rtf[i] == '}' && --depth < 0) return false;
    }
    return depth == 0;
}
static int Pars(string rtf) => Regex.Matches(rtf, @"\\par(?![a-z])").Count;

var r1 = Md("#");
Check("B1 '#' converts with NO paragraph mark (run 26 got '#' plus a new paragraph)", Pars(r1) == 0, Show(r1));
Check("B1b '#' reads back as '#'", RtfPlainText.Extract(r1) == "#", Show(RtfPlainText.Extract(r1)));
var r2 = Md("# Title\nbody");
Check("B2 heading + body: exactly one paragraph mark", Pars(r2) == 1, Show(r2));
Check("B2b heading is 20pt bold and the body returns to the default size", r2.Contains(@"\fs40\b Title\b0\fs32"), Show(r2));
Check("B2c reads back 'Title\\nbody'", RtfPlainText.Extract(r2) == "Title\nbody", Show(RtfPlainText.Extract(r2)));
var r3 = Md("a\n");
Check("B3 a trailing newline in the clipboard still gives one paragraph mark", Pars(r3) == 1, Show(r3));
var r4 = Md("- one\n- two\nplain");
Check("B4 a plain line after bullets starts a fresh paragraph", Count(r4, @"\pard\sl300\slmult1 plain") == 1, Show(r4));
Check("B4b bullets and the plain line read back", RtfPlainText.Extract(r4) == "\u00B7 one\n\u00B7 two\nplain", Show(RtfPlainText.Extract(r4)));
var r5 = Md("**b** and `c`");
Check("B5 bold and code marks", r5.Contains(@"\b b\b0 ") && r5.Contains(@"{\f1 c }"), Show(r5));
Check("B5b reads back without the marks", RtfPlainText.Extract(r5) == "b and c", Show(RtfPlainText.Extract(r5)));
var r6 = Md("don`t");
Check("B6 an unpaired mark stays literal and the braces balance", Balanced(r6) && RtfPlainText.Extract(r6) == "don`t", Show(r6));
var tricky = "\u00E9 \uD83D\uDE00 {x}\\y \u4E2D";
var r7 = Md("# " + tricky);
Check("B7 non-ASCII, astral, braces and backslash read back exactly", RtfPlainText.Extract(r7) == tricky, Show(RtfPlainText.Extract(r7)));
Check("B7b characters above U+7FFF are written signed", r7.Contains(@"\u-10179?") && r7.Contains(@"\u-8704?"), Show(r7));
foreach (var s in new[] { "#", "# a\n## b\n### c", "- a\n* b\n\nc", "`x", "a ~~b~~ c", "x\r\ny\r\n" })
    Check($"B8 braces balance for \"{Show(s)}\"", Balanced(Md(s)));

// ---------------------------------------------------------------------
// Part C - a box's words, never its RTF
// ---------------------------------------------------------------------
Console.WriteLine("Part C: a box's words from the RTF shapes written in practice (TODO 8.22)");
#if NEGATIVE_CARD
// The pre-fix InkSurface.StripRtf (the card's walker), restated from 3aaa9dc.
static string Card(string rtf)
{
    var sb = new System.Text.StringBuilder();
    for (int i = 0; i < rtf.Length; i++)
    {
        char c = rtf[i];
        if (c == '{' || c == '}') continue;
        if (c == '\\')
        {
            i++;
            while (i < rtf.Length && char.IsLetter(rtf[i])) i++;
            if (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i])))
                while (i < rtf.Length && (rtf[i] == '-' || char.IsDigit(rtf[i]))) i++;
            if (i < rtf.Length && rtf[i] != ' ') i--;
            continue;
        }
        if (c is '\r' or '\n') { sb.Append(' '); continue; }
        sb.Append(c);
    }
    return sb.ToString().Trim();
}
static string CardOneLine(string rtf) => Card(rtf);
Console.WriteLine("  NEGATIVE CONTROL: the pre-fix StripRtf");
#else
static string Card(string rtf) => RtfPlainText.Extract(rtf);
static string CardOneLine(string rtf) => RtfPlainText.OneLine(rtf);
#endif

const string NL = "\r\n";
string Head(string fonts) =>
    @"{\rtf1\fbidis\ansi\ansicpg1252\deff0\nouicompat\deflang2057{\fonttbl" + fonts + "}" + NL +
    @"{\colortbl ;\red40\green40\blue40;}" + NL +
    @"{\*\generator Riched20 3.1.0008}\viewkind4\uc1 " + NL;
string Pars47(int n) => string.Concat(Enumerable.Repeat(@"\par" + NL, n));
const string Tail = @"\pard\sl300\slmult1\par" + NL + "}" + NL + "\0";

// run 26's seed box A, as seeded: no \fcharset, 47 trailing paragraphs, a trailing NUL
string seedA = Head(@"{\f0\fnil Segoe UI;}") + @"\pard\sl300\slmult1\cf1\f0\fs24 alpha notes\par" + NL + Pars47(46) + NL + Tail;
// run 26's box A after launch C: RichEdit's paste added \f1 with \fcharset0 and \lang1040
string afterA = Head(@"{\f0\fnil Segoe UI;}{\f1\fnil\fcharset0 Segoe UI;}") +
    @"\pard\sl300\slmult1\cf1\f0\fs24 alpha notes\f1\lang1040 !!\f0\lang2057\par" + NL + NL + Tail;
// run 26's LIST box C after launch D (the double '#'), bullets in the Symbol font
string afterC = Head(@"{\f0\fnil Segoe UI;}{\f1\fnil\fcharset0 Segoe UI;}{\f2\fnil\fcharset2 Symbol;}") +
    @"\pard\sl300\slmult1\cf1\f0\fs24 intro\f1\lang1040 #\cf0\lang1033 #\par" + NL + @"\cf1\f0\lang2057\par" + NL + NL +
    @"\pard{\pntext\f2\'B7\tab}{\*\pn\pnlvlblt\pnf2\pnindent0{\pntxtb\'B7}}\fi-360\li720\sl300\slmult1\par" + NL +
    @"{\pntext\f2\'B7\tab}\par" + NL + @"{\pntext\f2\'B7\tab}\par" + NL + NL + Tail;
// run 26's box D: a numbered list
string seedD = Head(@"{\f0\fnil Segoe UI;}{\f1\fnil\fcharset2 Symbol;}") +
    @"\pard\sl300\slmult1\cf1\f0\fs24 first\par" + NL +
    @"\pard{\pntext\f0 1.\tab}{\*\pn\pnlvlbody\pnf0\pnindent0\pnstart1\pndec{\pntxta.}}\fi-360\li720\sl300\slmult1\par" + NL +
    @"{\pntext\f0 2.\tab}\par" + NL + @"{\pntext\f0 3.\tab}\par" + NL + Pars47(8) + NL + Tail;

Check("C1 run 26 seed A (no \\fcharset) reads 'alpha notes'", Card(seedA) == "alpha notes", Show(Card(seedA)));
Check("C2 run 26 box A after the paste reads 'alpha notes!!' (p2t-thumb-crop.png showed 'Segoe UI;Segoe UI; ;; *Riched20 3.1.0008 alpha notes!!')",
      Card(afterA) == "alpha notes!!", Show(Card(afterA)));
Check("C3 run 26 LIST box C reads its words and bullets", Card(afterC) == "intro##\n\n\u00B7\n\u00B7\n\u00B7", Show(Card(afterC)));
Check("C4 run 26 numbered box D", Card(seedD) == "first\n1.\n2.\n3.", Show(Card(seedD)));
Check("C5 one-line form of seed A (the table fit, the merge, the bounds test)", CardOneLine(seedA) == "alpha notes", Show(CardOneLine(seedA)));
Check("C5b one-line form of box C", CardOneLine(afterC) == "intro## \u00B7 \u00B7 \u00B7", Show(CardOneLine(afterC)));

// the shapes QUILL writes
string plainToRtf = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Lora;}}{\colortbl ;\red20\green20\blue19;}\f0\cf1\fs32 hello\par world \u233?t\u233?}";
Check("C6 MainWindow.PlainToRtf's shape", Card(plainToRtf) == "hello\nworld \u00E9t\u00E9", Show(Card(plainToRtf)));
string merge = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Lora;}}\viewkind4\uc1\pars a b \{c\}}";
Check("C7 InkSurface's merged-cell shape (\\pars and escaped braces)", Card(merge) == "a b {c}", Show(Card(merge)));
string emptyCell = @"{\rtf1\ansi\deff0{\fonttbl{\f0\fnil Lora;}}\viewkind4\uc1\pars }";
Check("C8 an empty cell reads empty", Card(emptyCell) == "", Show(Card(emptyCell)));
string md = MarkdownRtf.Convert("# Head\n- item", "Segoe UI", 16);
Check("C9 MarkdownRtf's own output", Card(md) == "Head\n\u00B7 item", Show(Card(md)));

// every other destination RTF can carry
string dest = @"{\rtf1\ansi{\fonttbl{\f0\froman\fcharset0 Times New Roman{\*\panose 02020603050405020304};}}" +
              @"{\stylesheet{\s0 Normal;}{\*\cs10 Default Paragraph Font;}}{\info{\title T}{\author A}{\creatim\yr2026}}" +
              @"{\*\generator G 1.0;}{\*\shppict{\pict\pngblip\picw10 89504e47}}{\nonshppict{\pict\wmetafile8 0100}}" +
              @"{\header head}{\footer foot}{\*\bkmkstart b}{\field{\*\fldinst HYPERLINK ""x""}{\fldrslt link}} text}";
Check("C10 font table, panose, stylesheet, info, generator, pictures, header/footer, field instructions skipped",
      Card(dest) == "link text", Show(Card(dest)));
string enc = @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0\fnil\fcharset0 Arial;}{\f1\fnil\fcharset204 Arial;}}\f0 caf\'e9 \'80 \f1\'cf\'f0\f0  \uc2\u8364\'80\'80! \uc0\u8226 x\~y\-z\_w \\ \{\}}";
Check("C11 \\'hh in the font's code page (1252, 1251), \\ucN skipping, control symbols",
      Card(enc) == "caf\u00E9 \u20AC \u041F\u0440 \u20AC! \u2022x yz-w \\ {}",
      Show(Card(enc)));
string bin = @"{\rtf1\ansi{\fonttbl{\f0 A;}}x\bin4 {}\\ y}";
Check("C12 \\binN skips its bytes", Card(bin) == "x y", Show(Card(bin)));
foreach (var (nm, s) in new[] { ("seedA", seedA), ("afterA", afterA), ("afterC", afterC), ("seedD", seedD), ("dest", dest) })
    Check($"C13 no RTF residue in {nm}",
          !Regex.IsMatch(Card(s), @"Segoe|Riched|Symbol|Times|;|\\|\*|\{|\}|\0"), Show(Card(s)));
Check("C14 null and empty", RtfPlainText.Extract(null) == "" && RtfPlainText.OneLine("") == "");

// ---------------------------------------------------------------------
// Part D - source pins: the app still calls all three
// ---------------------------------------------------------------------
Console.WriteLine("Part D: source pins");
string StripComments(string s) => Regex.Replace(s, @"(?m)^\s*//.*$|(?<![:""])//(?![^\r\n]*"").*$", "");
string Member(string src, string signature)
{
    int at = src.IndexOf(signature, StringComparison.Ordinal);
    if (at < 0 || src.IndexOf(signature, at + 1, StringComparison.Ordinal) >= 0) return "";
    int open = src.IndexOf('{', at);
    int arrow = src.IndexOf("=>", at, StringComparison.Ordinal);
    if (arrow >= 0 && (open < 0 || arrow < open)) return src[at..(src.IndexOf(';', arrow) + 1)];
    int depth = 0;
    for (int i = open; i < src.Length; i++)
    {
        if (src[i] == '{') depth++;
        else if (src[i] == '}' && --depth == 0) return src[at..(i + 1)];
    }
    return "";
}
var mw = StripComments(Src("src", "Quill", "MainWindow.xaml.cs"));
var ink = StripComments(Src("src", "Quill", "Controls", "InkSurface.cs"));
var accel = Member(mw, "private void PasteAccel_Invoked(");
Check("D1 PasteAccel_Invoked decides with PasteRoute.ForAccelerator", accel.Contains("PasteRoute.ForAccelerator(TextBoxFocused, Surface.HasPendingText, ReadClipboardShape())"));
Check("D2 PasteAccel_Invoked inserts no text itself", !accel.Contains("Selection.") && !accel.Contains("SetText("));
Check("D3 PasteAccel_Invoked leaves LeaveToBox unhandled", Regex.IsMatch(accel, @"default:\s*args\.Handled\s*=\s*false;\s*return;"));
var boxEv = Member(mw, "private void OnTextBoxPaste(");
Check("D4 the box's Paste event decides with PasteRoute.ForBoxPasteEvent", boxEv.Contains("PasteRoute.ForBoxPasteEvent(ReadClipboardShape(), _selfPaste)"));
Check("D5 the box's Paste event marks handled BEFORE starting its own paste",
      Regex.IsMatch(boxEv, @"case PasteAction\.CanvasImage:\s*e\.Handled = true;\s*_ = PasteImageAsync\(\);") &&
      Regex.IsMatch(boxEv, @"case PasteAction\.TextIntoBox:\s*e\.Handled = true;\s*_ = PasteTextIntoBoxAsync\(box\);"));
Check("D6 MainWindow subscribes to the box's Paste event", mw.Contains("Surface.TextBoxPasting += OnTextBoxPaste;"));
Check("D7 InkSurface forwards every box's Paste event", ink.Contains("box.Paste += (_, e) => TextBoxPasting?.Invoke(box, e);"));
var into = Member(mw, "private async Task PasteTextIntoBoxAsync(");
Check("D8 exactly one Selection.Paste(0) in MainWindow, inside PasteTextIntoBoxAsync, under _selfPaste",
      Count(mw, "Selection.Paste(") == 1 && Regex.IsMatch(into, @"_selfPaste = true;\s*try \{ target\.Document\.Selection\.Paste\(0\); \}"));
Check("D9 markdown goes in through MarkdownRtf and the caret is put after it",
      Regex.IsMatch(into, @"MarkdownRtf\.Convert\([^;]*\);\s*sel\.Collapse\(false\);"));
Check("D10 no Selection.Paste in InkSurface", Count(ink, "Selection.Paste(") == 0);
Check("D11 the old second-paste path is gone", !mw.Contains("HandleTextPasteAsync") && !mw.Contains("MarkdownToRtf("));
Check("D12 the canvas menu uses the same decision", Member(mw, "private async void ContextPaste(").Contains("PasteRoute.ForContextMenu(boxFocused, ReadClipboardShape())"));
Check("D13 StripRtf reads through RtfPlainText.OneLine", ink.Contains("private static string StripRtf(string rtf) => RtfPlainText.OneLine(rtf);"));
Check("D14 the gallery card reads through RtfPlainText.Extract",
      Regex.IsMatch(Member(ink, "public static byte[]? RenderPageThumbnail("), @"case TextElement t:\s*\{\s*string txt = RtfPlainText\.Extract\(t\.Rtf\);"));
Check("D15 search, Markdown export and AI context read through RtfPlainText.Extract",
      mw.Contains("private static string RtfToText(string rtf) => RtfPlainText.Extract(rtf);"));
var thumbs = StripComments(Src("src", "Quill", "Services", "ThumbnailCache.cs"));
Check("D16 a card that draws text moves off its pre-fix cache key (else the leaked PNG is served for ever)",
      Regex.IsMatch(thumbs, @"if \(page\.Texts\.Count > 0\) ov \+= TextWalker;\s*string key = \$""\{shape\}-\{Stamp\(page\)\}\{ov\}"";") &&
      thumbs.Contains("public const string TextWalker = \"-t59\";"));

Console.WriteLine();
Console.WriteLine($"{checks} checks, {fails} failed");
return fails == 0 ? 0 : 1;
