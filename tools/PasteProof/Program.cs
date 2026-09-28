using System.Text.RegularExpressions;
using Quill.Services;
using static QuillProof.SourcePins;

// =====================================================================
// §59.4, §59.5 and §59.10, measured against the SHIPPED functions.
//
//   Part A  (TODO 8.20) one key press, one paste: every paste key (Ctrl+V,
//           Shift+Insert, Ctrl+Shift+V, the box's own context-menu Paste,
//           the canvas menu's Paste and Paste as plain text) x every
//           clipboard shape (plain, RTF, HTML, markdown-looking plain,
//           text + bitmap, bitmap only, canvas clipboard, empty) x focus
//           (a box, the canvas, a pending Text caret), through a model of
//           every handler that gets the key, in every order, with the box's
//           Paste event firing or not, the plain accelerator running once or
//           twice, and Quill's own Selection.Paste(0) re-raising the event
//           or not. Each scenario is checked for the NUMBER of inserts, WHERE
//           they land and HOW the text goes in, against an oracle written
//           here, not by calling the route.
//   Part B  (TODO 8.20) the markdown test and the conversion.
//   Part C  (TODO 8.22) a box's words from the RTF shapes RichEdit and Quill
//           write, including screen run 26's own boxes, byte for byte.
//   Part D  source pins (tools/Shared/SourcePins.cs): they catch the deletion
//           of a wired call and gross edits to it, nothing more. The wiring
//           gate is the screen run.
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

// ---------------------------------------------------------------------
// The decisions under test. Each negative control restates ONE pre-fix
// decision in place of the shipped one; everything else stays shipped.
// ---------------------------------------------------------------------
#if NEGATIVE_PASTE
// Round 0 (3aaa9dc): the accelerator pastes into a focused box as well, and
// the box had no Paste handler.
Console.WriteLine("  NEGATIVE CONTROL PASTE: the round-0 Ctrl+V routing");
static PasteAction Accel(bool box, bool caret, ClipboardShape c) =>
    c.HasBitmap ? PasteAction.CanvasImage
    : (box || (caret && c.HasText)) ? PasteAction.TextIntoBox
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard
    : PasteAction.NotMine;
static PasteAction BoxEvent(ClipboardShape c, bool self, bool fresh, bool plain) => PasteAction.BoxDefault;
#else
static PasteAction Accel(bool box, bool caret, ClipboardShape c) => PasteRoute.ForAccelerator(box, caret, c);
#if NEGATIVE_PLAINDOUBLE
// Round 1 (ff5563d): the box's event knew nothing of the plain chord or of a
// claim, and its bitmap came first.
static PasteAction BoxEvent(ClipboardShape c, bool self, bool fresh, bool plain) =>
    self ? PasteAction.BoxDefault : c.HasBitmap ? PasteAction.CanvasImage
    : c.HasText ? PasteAction.TextIntoBox : PasteAction.BoxDefault;
#elif NEGATIVE_BITMAPWINS
// Round 1's box event: the bitmap first, so an Excel range lost its text.
Console.WriteLine("  NEGATIVE CONTROL BITMAPWINS: the box's Paste event puts the bitmap first");
static PasteAction BoxEvent(ClipboardShape c, bool self, bool fresh, bool plain) =>
    self ? PasteAction.BoxDefault : !fresh ? PasteAction.Swallow
    : c.HasBitmap ? PasteAction.CanvasImage
    : c.HasText ? PasteAction.TextIntoBox : PasteAction.BoxDefault;
#else
static PasteAction BoxEvent(ClipboardShape c, bool self, bool fresh, bool plain) => PasteRoute.ForBoxPasteEvent(c, self, fresh, plain);
#endif
#endif

#if NEGATIVE_PLAINDOUBLE
// Round 1's PastePlainTextAccel_Invoked: Handled = true and TypeText itself,
// whenever a box was focused - no claim.
Console.WriteLine("  NEGATIVE CONTROL PLAINDOUBLE: the round-1 Ctrl+Shift+V (screen run 27's 'yy')");
static PasteAction PlainAccel(bool box, ClipboardShape c, bool fresh) =>
    box ? (c.HasText ? PasteAction.TextIntoBox : PasteAction.Swallow) : PasteAction.NotMine;
static bool Claims() => false;
#else
static PasteAction PlainAccel(bool box, ClipboardShape c, bool fresh) => PasteRoute.ForPlainAccelerator(box, c, fresh);
static bool Claims() => true;
#endif

#if NEGATIVE_RICHLOST
// Round 1's text decision: markdown from the plain form, whatever else the
// clipboard carried.
Console.WriteLine("  NEGATIVE CONTROL RICHLOST: markdown converted even with RTF/HTML on the clipboard");
static TextInsert ForText(string? t, ClipboardShape c, bool plain) =>
    plain ? TextInsert.PlainText : t != null && PasteRoute.LooksLikeMarkdown(t) ? TextInsert.Markdown : TextInsert.ClipboardPaste;
static bool LooksMd(string t) => PasteRoute.LooksLikeMarkdown(t);
#elif NEGATIVE_LOOSEMD
// Round 1's markdown test, restated from ff5563d: any backtick, **, ~~, or a
// line starting with #, "- " or "* ".
Console.WriteLine("  NEGATIVE CONTROL LOOSEMD: the round-1 markdown test");
static bool LooksMd(string t) =>
    t.Contains("**") || t.Contains("~~") || t.Contains('`') ||
    t.Split('\n').Any(l => l.StartsWith('#') || l.StartsWith("- ") || l.StartsWith("* "));
static TextInsert ForText(string? t, ClipboardShape c, bool plain) =>
    plain ? TextInsert.PlainText : c.HasRich ? TextInsert.ClipboardPaste
    : t != null && LooksMd(t) ? TextInsert.Markdown : TextInsert.ClipboardPaste;
#else
static TextInsert ForText(string? t, ClipboardShape c, bool plain) => PasteRoute.ForText(t, c, plain);
static bool LooksMd(string t) => PasteRoute.LooksLikeMarkdown(t);
#endif

// ---------------------------------------------------------------------
// Part A - the dispatch model
// ---------------------------------------------------------------------
Console.WriteLine("Part A: one key press, one paste (TODO 8.20)");

var shapes = new (string Name, ClipboardShape Clip, string? Text, TextInsert RichKind)[]
{
    // RichKind: how the text must go in when it is not a plain paste - the
    // ORACLE, written by hand from the rules in §59.10, not computed.
    ("plain 'plain words'",           new(false, true,  false),             "plain words",       TextInsert.ClipboardPaste),
    ("plain '!'",                     new(false, true,  false),             "!",                 TextInsert.ClipboardPaste),
    ("plain '#'",                     new(false, true,  false),             "#",                 TextInsert.ClipboardPaste),
    ("markdown-looking plain",        new(false, true,  false),             "# Title\n- item\n**b**", TextInsert.Markdown),
    ("RTF, markdown-looking plain",   new(false, true,  false, true, false), "# Title\n- item",  TextInsert.ClipboardPaste),
    ("HTML, markdown-looking plain",  new(false, true,  false, false, true), "**bold** `x`",     TextInsert.ClipboardPaste),
    ("text + bitmap (Excel range)",   new(true,  true,  false, true, true),  "A1\tB1\r\nA2\tB2", TextInsert.ClipboardPaste),
    ("text + bitmap, no rich",        new(true,  true,  false),             "- a\n- b",          TextInsert.Markdown),
    ("bitmap only",                   new(true,  false, false),             null,                TextInsert.ClipboardPaste),
    ("canvas clipboard only",         new(false, false, true),              null,                TextInsert.ClipboardPaste),
    ("text + canvas clipboard",       new(false, true,  true),              "plain words",       TextInsert.ClipboardPaste),
    ("empty",                         new(false, false, false),             null,                TextInsert.ClipboardPaste),
};

// Where an insert lands, and how the text went in (null: not text).
// BoxNative is the box's own default paste, formatting and all.
var keys = new[] { "Ctrl+V", "Shift+Insert", "Ctrl+Shift+V", "box menu Paste", "canvas menu Paste", "canvas menu Paste as plain text" };
var focuses = new[] { "box", "canvas", "caret" };

List<(string Dest, TextInsert? Kind)> Run(string key, string focus, ClipboardShape clip, string? text,
                                          bool eventFires, bool reraises, int plainReps, bool boxFirst)
{
    var got = new List<(string, TextInsert?)>();
    var once = new PasteOnce();
    long now = 10_000;
    bool box = focus == "box", caret = focus == "caret";

    void Text(bool plain)
    {
        if (!clip.HasText || text == null) return;                 // nothing to insert
        var kind = ForText(text, clip, plain);
        if (kind == TextInsert.ClipboardPaste && box && reraises && eventFires)
        {
            // Selection.Paste(0) raises the box's event again, under _selfPaste.
            var again = BoxEvent(clip, true, false, false);
            if (again == PasteAction.BoxDefault) got.Add(("BoxText", kind));
            else Act(again, plain);
            return;
        }
        got.Add(("BoxText", kind));
    }
    void Act(PasteAction a, bool plain)
    {
        switch (a)
        {
            case PasteAction.CanvasImage: got.Add(("CanvasImage", null)); break;
            case PasteAction.CanvasClipboard: got.Add(("CanvasClip", null)); break;
            case PasteAction.TextIntoBox: Text(plain); break;
        }
    }
    void Native()
    {
        if (clip.HasText) got.Add(("BoxNative", TextInsert.ClipboardPaste));
        else if (clip.HasBitmap) got.Add(("BoxInlineImage", null));
    }
    void BoxKey(bool chord)
    {
        now += 1;
        if (!eventFires) { Native(); return; }
        bool fresh = !Claims() || once.TryClaim(now);
        var a = BoxEvent(clip, false, fresh, chord);
        if (a == PasteAction.BoxDefault) Native();
        else Act(a, chord);
    }
    void PlainKey()
    {
        now += 1;
        bool fresh = box && (!Claims() || once.TryClaim(now));
        Act(PlainAccel(box, clip, fresh), true);
    }

    var handlers = new List<Action>();
    switch (key)
    {
        case "Ctrl+V":
            handlers.Add(() => Act(Accel(box, caret, clip), false));
            if (box) handlers.Add(() => BoxKey(false));
            break;
        case "Shift+Insert":
            if (box) handlers.Add(() => BoxKey(false));
            break;
        case "Ctrl+Shift+V":
            for (int r = 0; r < plainReps; r++) handlers.Add(PlainKey);
            // eventFires false here: the box ignores the key. NOT modelled: a box
            // that pastes on Ctrl+Shift+V WITHOUT raising its Paste event - it
            // does raise it for Ctrl+V (screen run 27), and §59.10 records this
            // as the one hypothesis the fix does not cover.
            if (box && eventFires) handlers.Add(() => BoxKey(true));
            break;
        case "box menu Paste":
            if (box) handlers.Add(() => BoxKey(false));
            break;
        case "canvas menu Paste":
            handlers.Add(() => Act(PasteRoute.ForContextMenu(box, clip), false));
            break;
        case "canvas menu Paste as plain text":
            handlers.Add(() => Act(PasteRoute.ForContextMenuPlain(box, clip), true));
            break;
    }
    if (boxFirst) handlers.Reverse();
    foreach (var h in handlers) h();
    return got;
}

// For Ctrl+Shift+V the box's "event fires = false" case means the box does
// not treat the key as a paste at all; for the others it means the event is
// not raised and the box's own paste runs unannounced.
List<(string Dest, TextInsert? Kind)> Expected(string key, string focus, (string Name, ClipboardShape Clip, string? Text, TextInsert RichKind) s, bool eventFires)
{
    var c = s.Clip;
    bool text = c.HasText;
    var e = new List<(string, TextInsert?)>();
    if (focus == "box")
    {
        bool plainKey = key is "Ctrl+Shift+V" or "canvas menu Paste as plain text";
        if (plainKey) { if (text) e.Add(("BoxText", TextInsert.PlainText)); return e; }
        bool viaEvent = key is "Ctrl+V" or "Shift+Insert" or "box menu Paste";
        if (viaEvent && !eventFires)
        {   // not the documented path: the box pastes by itself, once
            if (text) e.Add(("BoxNative", TextInsert.ClipboardPaste));
            else if (c.HasBitmap) e.Add(("BoxInlineImage", null));
            return e;
        }
        if (text) e.Add(("BoxText", s.RichKind));                 // TEXT WINS in a focused box
        else if (c.HasBitmap) e.Add(("CanvasImage", null));
        return e;
    }
    if (key == "Ctrl+V")
    {
        if (c.HasBitmap) e.Add(("CanvasImage", null));             // no box: the canvas behaviour
        else if (focus == "caret" && text) e.Add(("BoxText", s.RichKind));
        else if (c.HasCanvasClipboard) e.Add(("CanvasClip", null));
        return e;
    }
    if (key == "canvas menu Paste")
    {
        if (c.HasBitmap) e.Add(("CanvasImage", null));
        else if (c.HasCanvasClipboard) e.Add(("CanvasClip", null));
    }
    return e;
}

static string Fmt(List<(string Dest, TextInsert? Kind)> l) =>
    l.Count == 0 ? "nothing" : string.Join(", ", l.Select(x => x.Dest + (x.Kind is { } k ? "/" + k : "")));

int scen = 0, scenFail = 0, doubles = 0;
foreach (var key in keys)
foreach (var focus in focuses)
foreach (var s in shapes)
foreach (bool fires in new[] { true, false })
foreach (bool reraises in new[] { false, true })
foreach (int reps in new[] { 1, 2 })
foreach (bool boxFirst in new[] { false, true })
{
    if (key == "box menu Paste" && focus != "box") continue;       // no box, no box menu
    if (reps == 2 && key != "Ctrl+Shift+V") continue;
    var got = Run(key, focus, s.Clip, s.Text, fires, reraises, reps, boxFirst);
    var want = Expected(key, focus, s, fires);
    scen++;
    if (got.Count > 1) doubles++;
    if (!got.SequenceEqual(want))
    {
        scenFail++;
        if (scenFail <= 12)
            Check($"A1 {key}, focus {focus}, {s.Name}, eventFires={fires}, reraise={reraises}, plainAccelRuns={reps}, boxFirst={boxFirst}",
                  false, $"got {Fmt(got)}; want {Fmt(want)}");
    }
}
Check($"A1 every key x shape x focus x order inserts once, in the right place, the right way ({scen} scenarios)",
      scenFail == 0, $"{scenFail} wrong, {doubles} with more than one insert");
Console.WriteLine($"  {scen} scenarios, {scenFail} wrong, {doubles} with more than one insert");

// Named cases.
var sPlain = new ClipboardShape(false, true, false);
Check("A2 screen run 27: Ctrl+Shift+V 'y' into a focused box, box raises its event, either order: one plain insert (was 'yy')",
      Run("Ctrl+Shift+V", "box", sPlain, "y", true, false, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.PlainText) }) &&
      Run("Ctrl+Shift+V", "box", sPlain, "y", true, false, 1, true).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.PlainText) }));
Check("A3 Ctrl+Shift+V if the accelerator runs twice and the box ignores the key: one insert",
      Run("Ctrl+Shift+V", "box", sPlain, "y", false, false, 2, false).Count == 1);
Check("A4 '!' Ctrl+V into a focused box: once (run 26's '!!')",
      Run("Ctrl+V", "box", sPlain, "!", true, false, 1, false).Count == 1);
Check("A5 '#' Ctrl+V into a focused box: once, and NOT as markdown (run 27: 'Markdown pasted as rich text.')",
      Run("Ctrl+V", "box", sPlain, "#", true, false, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.ClipboardPaste) }));
var excel = new ClipboardShape(true, true, false, true, true);
Check("A6 an Excel range (text + bitmap) into a focused box: the text, no image",
      Run("Ctrl+V", "box", excel, "A1\tB1", true, false, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.ClipboardPaste) }));
Check("A7 an Excel range with NO box focused: a canvas image (unchanged)",
      Run("Ctrl+V", "canvas", excel, "A1\tB1", true, false, 1, false).SequenceEqual(new[] { ("CanvasImage", (TextInsert?)null) }));
Check("A8 Word RTF whose plain form is '# Heading': the box's paste, formatting and all, not markdown",
      ForText("# Heading", new(false, true, false, true, false), false) == TextInsert.ClipboardPaste);
Check("A9 a browser's HTML whose plain form is '**b**': not markdown",
      ForText("**b**", new(false, true, false, false, true), false) == TextInsert.ClipboardPaste);
Check("A10 genuine markdown with no rich format is still converted",
      ForText("# Heading\n- one\n- two", sPlain, false) == TextInsert.Markdown);
Check("A11 Quill's own Paste(0) re-entering the box's event is let through",
      BoxEvent(sPlain, true, false, false) == PasteAction.BoxDefault);
foreach (bool b in new[] { false, true })
foreach (bool t in new[] { false, true })
    Check($"A12 Ctrl+V's accelerator with a box focused leaves it to the box (bitmap={b} text={t})",
          Accel(true, false, new(b, t, true)) == PasteAction.LeaveToBox);

// PasteOnce, on its own.
{
    var o = new PasteOnce();
    bool a = o.TryClaim(1000), b2 = o.TryClaim(1000), c2 = o.TryClaim(1000 + PasteOnce.WindowMs - 1),
         d = o.TryClaim(1000 + PasteOnce.WindowMs), e2 = o.TryClaim(5000);
    Check("A13 PasteOnce: first ask wins, asks inside the window lose, a later press wins", a && !b2 && !c2 && d && e2,
          $"{a} {b2} {c2} {d} {e2}");
    Check("A14 PasteOnce: two presses by a person (200 ms apart) both paste",
          new PasteOnce() is var p && p.TryClaim(0) && p.TryClaim(200));
}
Check("A15 ChordHeld: the key down and exactly the binding's modifiers",
      PasteRoute.ChordHeld(true, 1 | 4, 1 | 4) && !PasteRoute.ChordHeld(true, 1 | 4, 1) &&
      !PasteRoute.ChordHeld(false, 1 | 4, 1 | 4) && !PasteRoute.ChordHeld(true, 1 | 4, 1 | 4 | 2));
Check("A16 ForTyping: every line break becomes one CR, nothing dropped",
      PasteRoute.ForTyping("a\r\nb\nc\rd") == "a\rb\rc\rd" && PasteRoute.ForTyping("") == "");
Check("A17 no clipboard text reads as a clipboard paste", ForText(null, default, false) == TextInsert.ClipboardPaste);

// ---------------------------------------------------------------------
// Part B - the markdown test and the conversion
// ---------------------------------------------------------------------
Console.WriteLine("Part B: the markdown test, and markdown as rich text (TODO 8.20)");

// B1: the test, by hand. true = a real markdown shape.
foreach (var (s, want) in new (string, bool)[]
{
    ("#", false), ("##", false), ("# ", false), ("#tag", false), ("#1 priority", false), ("#### four", false),
    ("# Title", true), ("## Sub", true), ("### Small", true), ("text\r\n# Title", true),
    ("-", false), ("- ", false), ("-no", false), ("- item", true), ("* item", true), ("*  ", false),
    ("x ** y", false), ("**", false), ("****", false), ("** b**", false), ("**b **", false), ("**b**", true),
    ("~~", false), ("~~s~~", true), ("~ ~s", false),
    ("`", false), ("don`t", false), ("``", false), ("`c`", true), ("a ` b ` c", true),
    ("!", false), ("plain words", false), ("2 * 3 * 4", false), ("*i*", false), ("snake_case", false), ("", false),
    ("I\u0307stanbul **\u0130**", true),
})
    Check($"B1 LooksLikeMarkdown(\"{Show(s)}\") == {want}", LooksMd(s) == want);

#if NEGATIVE_MARKDOWN
// The pre-fix MarkdownToRtf, restated from MainWindow at 3aaa9dc.
Console.WriteLine("  NEGATIVE CONTROL MARKDOWN: the pre-fix MarkdownToRtf");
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
#else
static string Md(string md) => MarkdownRtf.Convert(md, "Lora", 16);
#endif
static int CountOf(string s, string what) { int n = 0; for (int i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++; return n; }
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
Check("B2 '#' converts with NO paragraph mark (run 26 got '#' plus a new paragraph)", Pars(r1) == 0, Show(r1));
Check("B2b '#' reads back as '#'", RtfPlainText.Extract(r1) == "#", Show(RtfPlainText.Extract(r1)));
var r2 = Md("# Title\nbody");
Check("B3 heading + body: exactly one paragraph mark", Pars(r2) == 1, Show(r2));
Check("B3b heading is 20pt bold and the body returns to the default size", r2.Contains(@"\fs40\b Title\b0\fs32"), Show(r2));
Check("B3c reads back 'Title\\nbody'", RtfPlainText.Extract(r2) == "Title\nbody", Show(RtfPlainText.Extract(r2)));
var r3 = Md("a\n");
Check("B4 a trailing newline in the clipboard still gives one paragraph mark", Pars(r3) == 1, Show(r3));
var r4 = Md("- one\n- two\nplain");
Check("B5 a plain line after bullets starts a fresh paragraph", CountOf(r4, @"\pard\sl300\slmult1 plain") == 1, Show(r4));
Check("B5b bullets and the plain line read back", RtfPlainText.Extract(r4) == "\u00B7 one\n\u00B7 two\nplain", Show(RtfPlainText.Extract(r4)));
var r5 = Md("**b** and `c`");
Check("B6 bold and code marks, and no space added after the code span", r5.Contains(@"\b b\b0 ") && r5.Contains(@"{\f1 c}"), Show(r5));
Check("B6b reads back without the marks", RtfPlainText.Extract(r5) == "b and c", Show(RtfPlainText.Extract(r5)));
var r6 = Md("don`t");
Check("B7 an unpaired mark stays literal and the braces balance", Balanced(r6) && RtfPlainText.Extract(r6) == "don`t", Show(r6));
var tricky = "\u00E9 \uD83D\uDE00 {x}\\y \u4E2D";
var r7 = Md("# " + tricky);
Check("B8 non-ASCII, astral, braces and backslash read back exactly", RtfPlainText.Extract(r7) == tricky, Show(RtfPlainText.Extract(r7)));
Check("B8b characters above U+7FFF are written signed", r7.Contains(@"\u-10179?") && r7.Contains(@"\u-8704?"), Show(r7));
foreach (var s in new[] { "#", "# a\n## b\n### c", "- a\n* b\n\nc", "`x", "a ~~b~~ c", "x\r\ny\r\n", "- `a*b*c` and **x**" })
    Check($"B9 braces balance for \"{Show(s)}\"", Balanced(Md(s)));

// B10: NO TEXT IS DROPPED. For every line, the read-back with the list
// bullet taken off equals the input with exactly the PAIRED marks removed -
// the oracle's pairs are written by hand here, as the expected read-back.
foreach (var (input, back) in new (string, string)[]
{
    ("- 2 * 3 * 4", "\u00B7 2 * 3 * 4"),                  // spaced stars are not emphasis
    ("- snake_case_name here", "\u00B7 snake_case_name here"),   // intraword underscores are not
    ("- `a*b*c` done", "\u00B7 a*b*c done"),               // code content is literal
    ("- `snake_case`", "\u00B7 snake_case"),
    ("- **bold** and *it* and _em_", "\u00B7 bold and it and em"),
    ("- a ** b ** c", "\u00B7 a ** b ** c"),
    ("- 5 * x and **y**", "\u00B7 5 * x and y"),
    ("- ~~gone~~ kept", "\u00B7 gone kept"),
    ("- price_list_2026.csv", "\u00B7 price_list_2026.csv"),
    ("- *", "\u00B7 *"),
})
    Check($"B10 nothing dropped: \"{input}\"", RtfPlainText.Extract(Md(input)) == back, Show(RtfPlainText.Extract(Md(input))));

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
Console.WriteLine("  NEGATIVE CONTROL CARD: the pre-fix StripRtf");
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
// Part D - source pins. They catch the DELETION of a wired call and GROSS
// edits to it (removed, commented out, under #if false, moved to another
// member, reordered, reworded). They do not catch an edit that leaves the
// pinned text standing, and they run nothing. The wiring gate is the
// screen run: screen run 27 failed two fixes that passed every pin.
// ---------------------------------------------------------------------
Console.WriteLine("Part D: source pins (deletion and gross edits only)");
var mw = CodeOf("src", "Quill", "MainWindow.xaml.cs");
var ink = CodeOf("src", "Quill", "Controls", "InkSurface.cs");
var thumbs = CodeOf("src", "Quill", "Services", "ThumbnailCache.cs");
void Pin(string label, string code, string member, params string[] inOrder)
{
    var (ok, why) = PinIn(code, member, inOrder);
    Check("D " + label, ok, why);
}
void Absent(string label, string code, string member, params string[] needles)
{
    var (ok, why) = AbsentIn(code, member, needles);
    Check("D " + label, ok, why);
}

Pin("Ctrl+V's accelerator decides with ForAccelerator and leaves LeaveToBox unhandled",
    mw, "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "var clip = ReadClipboardShape();",
    "switch (PasteRoute.ForAccelerator(TextBoxFocused, Surface.HasPendingText, clip))",
    "case PasteAction.TextIntoBox: args.Handled = true; _ = PasteTextIntoBoxAsync(null, clip, plain: false); return;",
    "default: args.Handled = false; return;");
Absent("Ctrl+V's accelerator inserts no text itself",
    mw, "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "Selection.", "SetText(", "TypeText(");
Pin("Ctrl+Shift+V's accelerator claims the key press, decides with ForPlainAccelerator, and swallows a repeat",
    mw, "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "bool fresh = TextBoxFocused && _pasteOnce.TryClaim(Environment.TickCount64);",
    "switch (PasteRoute.ForPlainAccelerator(TextBoxFocused, clip, fresh))",
    "case PasteAction.TextIntoBox: args.Handled = true; _ = PasteTextIntoBoxAsync(box, clip, plain: true); return;",
    "case PasteAction.Swallow: args.Handled = true; return;");
Absent("Ctrl+Shift+V's accelerator types nothing itself (round 1 did: 'yy')",
    mw, "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "TypeText(", "Selection.", "PastePlainText()");
Pin("the canvas menu's Paste as plain text goes through the one inserter",
    mw, "private void PastePlainText()",
    "PasteRoute.ForContextMenuPlain(boxFocused, clip) == PasteAction.TextIntoBox",
    "_ = PasteTextIntoBoxAsync(box, clip, plain: true);");
Absent("the canvas menu's Paste as plain text types nothing itself", mw, "private void PastePlainText()", "TypeText(", "Selection.");
Pin("the box's Paste event reads the plain chord, claims the key press, and decides with ForBoxPasteEvent",
    mw, "private void OnTextBoxPaste(RichEditBox box, TextControlPasteEventArgs e)",
    "var clip = ReadClipboardShape();",
    "bool plain = !_selfPaste && PlainPasteChordHeld();",
    "bool fresh = !_selfPaste && _pasteOnce.TryClaim(Environment.TickCount64);",
    "switch (PasteRoute.ForBoxPasteEvent(clip, _selfPaste, fresh, plain))",
    "case PasteAction.CanvasImage: e.Handled = true; _ = PasteImageAsync(); return;",
    "case PasteAction.TextIntoBox: e.Handled = true; _ = PasteTextIntoBoxAsync(box, clip, plain); return;",
    "case PasteAction.Swallow: e.Handled = true; return;");
Pin("the plain chord is read from the PastePlain binding",
    mw, "private bool PlainPasteChordHeld()",
    "foreach (var b in EffectiveBinds(KeyPresetId(_library.KeyPreset)))",
    "if (b.Id == \"PastePlain\" && PasteRoute.ChordHeld(Down(b.Key), (int)b.Mods, (int)mods)) return true;");
Pin("the clipboard shape carries RTF and HTML",
    mw, "private static ClipboardShape ReadClipboardShape()",
    "hasRtf = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Rtf);",
    "hasHtml = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html);",
    "return new ClipboardShape(hasBitmap, hasText, InkSurface.HasCanvasClipboard, hasRtf, hasHtml);");
Pin("the one inserter: ForText decides; plain is typed; markdown keeps the caret's formatting; else one Paste(0) under _selfPaste",
    mw, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain)",
    "switch (PasteRoute.ForText(text, clip, plain))",
    "case TextInsert.PlainText:",
    "target.Document.Selection.TypeText(PasteRoute.ForTyping(text));",
    "case TextInsert.Markdown:",
    "caretFormat = sel.CharacterFormat.GetClone();",
    "sel.SetText(Microsoft.UI.Text.TextSetOptions.FormatRtf, MarkdownRtf.Convert(text!, _library.DefaultFont, _library.DefaultFontSize));",
    "inserted = true; } catch { }",
    "if (!inserted) break;",
    "try { sel!.Collapse(false); } catch { }",
    "try { if (caretFormat != null) sel!.CharacterFormat.SetClone(caretFormat); } catch { }",
    "return; }",
    "_selfPaste = true; try { target.Document.Selection.Paste(0); }",
    "finally { _selfPaste = false; }");
Check("D exactly one Selection.Paste( in MainWindow's code", Count(mw, "Selection.Paste(") == 1, Count(mw, "Selection.Paste(").ToString());
Check("D no Selection.Paste( in InkSurface's code", Count(ink, "Selection.Paste(") == 0);
Check("D the old second-paste path is gone", Count(mw, "HandleTextPasteAsync") == 0 && Count(mw, "MarkdownToRtf(") == 0);
Pin("the canvas menu's Paste uses ForContextMenu",
    mw, "private async void ContextPaste(System.Numerics.Vector2 world)",
    "switch (PasteRoute.ForContextMenu(boxFocused, clip))",
    "case PasteAction.TextIntoBox: await PasteTextIntoBoxAsync(box, clip, plain: false); return;");
Pin("the constructor subscribes the box's Paste event", mw, "public MainWindow()", "Surface.TextBoxPasting += OnTextBoxPaste;");
Pin("the Ctrl+Shift+V command runs PastePlainTextAccel_Invoked", mw,
    "private (string Id, string Label, TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> Run)[] KeyCommands",
    "(\"PastePlain\", \"Paste as plain text\", PastePlainTextAccel_Invoked)");
Pin("every text box forwards its Paste event", ink, "private void BuildTextUi(TextElement t)",
    "box.Paste += (_, e) => TextBoxPasting?.Invoke(box, e);");
Pin("StripRtf reads through RtfPlainText.OneLine", ink, "private static string StripRtf(string rtf)", "=> RtfPlainText.OneLine(rtf);");
Pin("the gallery card reads through RtfPlainText.Extract", ink,
    "public static byte[]? RenderPageThumbnail(NotePage page, int targetWidth, int targetHeight, bool cropToContent = false, Color? backgroundOverride = null)",
    "case TextElement t: { string txt = RtfPlainText.Extract(t.Rtf);");
Pin("search, Markdown export and AI context read through RtfPlainText.Extract", mw,
    "private static string RtfToText(string rtf)", "=> RtfPlainText.Extract(rtf);");
Pin("a card that draws text moves off its pre-fix cache key", thumbs,
    "public static Task<byte[]?> GetAsync(NotePage page, int w, int h, bool cropToContent, Color? bgOverride = null)",
    "if (page.Texts.Count > 0) ov += TextWalker;",
    "string key = $\"{shape}-{Stamp(page)}{ov}\";");
Check("D TextWalker is '-t59'", thumbs.Contains(Squash("public const string TextWalker = \"-t59\";"), StringComparison.Ordinal));

// The pin helper itself: it must not be fooled by a comment or #if false.
{
    string probe = "class K { void M() {\n// Keep(1);\n/* Keep(2); */\n#if false\nKeep(3);\n#endif\nOther(); } }";
    Check("D the pin helper ignores a // comment, a /* */ comment and an #if false block",
          !PinIn(Code(probe), "void M()", "Keep(").Ok && PinIn(Code(probe), "void M()", "Other();").Ok);
    string doc = "class K { /// <see cref=\"PageTheme.StatusPlate\"/>\nvoid M() { X(); } }";
    Check("D the pin helper ignores a doc comment's cref", Count(Code(doc), "PageTheme.StatusPlate") == 0);
}

Console.WriteLine();
Console.WriteLine($"{checks} checks, {fails} failed");
return fails == 0 ? 0 : 1;
