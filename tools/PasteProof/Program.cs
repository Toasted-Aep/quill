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
//           Paste event firing or not and the plain accelerator running once
//           or twice. Round 5 (59.37) adds the focus "another text control
//           has the keyboard" (with and without a stale pending caret) and the
//           status "Nothing to paste." to every scenario. Each scenario is
//           checked for the NUMBER of inserts,
//           WHERE they land and HOW the text goes in, against an oracle
//           written here, not by calling the route. §59.19: HOW is only the
//           KIND chosen (TextInsert); what the engine then does with it is
//           tools/PasteEngineProof's - this model assumes "the text went in",
//           which is exactly how round 2 missed the picture.
//   Part B  (TODO 8.20) the markdown test and the conversion.
//   Part C  (TODO 8.22) a box's words from the RTF shapes RichEdit and Quill
//           write, including screen run 26's own boxes, byte for byte.
//   Part E  (round 8, 59.58 to 59.60) the clipboard's ORDERING RULES, run on the
//           shipped ClipboardFlow against a scripted clipboard with a virtual
//           clock: a cut deletes only after its copy landed, a busy clipboard
//           is read again whole and never says "Nothing to paste.".
//   Part E  (round 10, 59.68) adds E1e (every pattern of holds over the read's three
//           calls), E8 (the open probe uses Quill's own window and closes only what it
//           opened, against BOTH holder kinds of the round 9 recheck) and E9 (a paste
//           pressed while a copy is still being written waits for it, bounded).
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
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other) =>
    c.HasBitmap ? PasteAction.CanvasImage
    : (box || (caret && c.HasText)) ? PasteAction.TextIntoBox
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard
    : PasteAction.NotMine;
static PasteAction BoxEvent(ClipboardShape c, bool fresh, bool plain) => PasteAction.BoxDefault;
#else
#if NEGATIVE_CARETBITMAP
// Round 2 (3829eaf): the accelerator asked for the bitmap before the pending
// Text caret, so an Excel range at a caret became a picture.
Console.WriteLine("  NEGATIVE CONTROL CARETBITMAP: round 2's ForAccelerator order (bitmap before the caret)");
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other) =>
    box ? PasteAction.LeaveToBox : c.HasBitmap ? PasteAction.CanvasImage
    : (caret && c.HasText) ? PasteAction.TextIntoBox
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard : PasteAction.NotMine;
#elif NEGATIVE_STALECANVAS
// Rounds 3 and 4 before the owner's "Stale canvas copy" ruling (2026-09-29):
// with no box, no caret and no bitmap, the canvas clipboard in memory is
// pasted whatever else the clipboard holds - TEXT copied after a Quill copy
// pasted Quill's OLD ink.
Console.WriteLine("  NEGATIVE CONTROL STALECANVAS: the old canvas clipboard is pasted over text copied after it");
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other) =>
    box ? PasteAction.LeaveToBox
    : (caret && c.HasText) ? PasteAction.TextIntoBox
    : c.HasBitmap ? PasteAction.CanvasImage
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard
    : PasteAction.NotMine;
#elif NEGATIVE_OTHERIMAGE || NEGATIVE_OTHERINK || NEGATIVE_OTHERCARET || NEGATIVE_OTHERNEWBOX
// Round 5 (59.37): another text control has the keyboard and every canvas
// route is guarded EXCEPT one - the guard dropped on that route alone. The
// route the canvas would take is the shipped one (other = false); the
// guard is restated here, per route.
#if NEGATIVE_OTHERIMAGE
Console.WriteLine("  NEGATIVE CONTROL OTHERIMAGE: the other-control guard dropped on the picture route");
static bool Unguarded(PasteAction a, ClipboardShape c) => a == PasteAction.CanvasImage && c.HasBitmap;
#elif NEGATIVE_OTHERINK
Console.WriteLine("  NEGATIVE CONTROL OTHERINK: the other-control guard dropped on Quill's own ink route");
static bool Unguarded(PasteAction a, ClipboardShape c) => a == PasteAction.CanvasImage && !c.HasBitmap;
#elif NEGATIVE_OTHERCARET
Console.WriteLine("  NEGATIVE CONTROL OTHERCARET: the other-control guard dropped on the pending caret route");
static bool Unguarded(PasteAction a, ClipboardShape c) => a == PasteAction.TextIntoBox;
#else
Console.WriteLine("  NEGATIVE CONTROL OTHERNEWBOX: the other-control guard dropped on the new-box route");
static bool Unguarded(PasteAction a, ClipboardShape c) => a == PasteAction.TextIntoNewBox;
#endif
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other)
{
    var a = PasteRoute.ForAccelerator(box, caret, c, false);
    if (!other || box) return a;
    return Unguarded(a, c) ? a : PasteAction.NotMine;
}
#elif NEGATIVE_NOTHINGSTATUS
// Round 4: Ctrl+V with nothing pasteable answers NotMine - no status.
Console.WriteLine("  NEGATIVE CONTROL NOTHINGSTATUS: Ctrl+V with nothing pasteable shows no status");
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other)
{
    var a = PasteRoute.ForAccelerator(box, caret, c, other);
    return a == PasteAction.NothingToPaste ? PasteAction.NotMine : a;
}
#else
static PasteAction Accel(bool box, bool caret, ClipboardShape c, bool other) => PasteRoute.ForAccelerator(box, caret, c, other);
#endif
#if NEGATIVE_PLAINDOUBLE
// Round 1 (ff5563d): the box's event knew nothing of the plain chord or of a
// claim, and its bitmap came first.
static PasteAction BoxEvent(ClipboardShape c, bool fresh, bool plain) =>
    c.HasBitmap ? PasteAction.CanvasImage
    : c.HasText ? PasteAction.TextIntoBox : PasteAction.BoxDefault;
#elif NEGATIVE_BITMAPWINS
// Round 1's box event: the bitmap first, so an Excel range lost its text.
Console.WriteLine("  NEGATIVE CONTROL BITMAPWINS: the box's Paste event puts the bitmap first");
static PasteAction BoxEvent(ClipboardShape c, bool fresh, bool plain) =>
    !fresh ? PasteAction.Swallow
    : c.HasBitmap ? PasteAction.CanvasImage
    : c.HasText ? PasteAction.TextIntoBox : PasteAction.BoxDefault;
#else
static PasteAction BoxEvent(ClipboardShape c, bool fresh, bool plain) => PasteRoute.ForBoxPasteEvent(c, fresh, plain);
#endif
#endif

#if NEGATIVE_STALECANVAS
static PasteAction Menu(bool box, ClipboardShape c) =>
    box ? PasteRoute.ForContextMenu(true, c)
    : c.HasBitmap ? PasteAction.CanvasImage
    : c.HasCanvasClipboard ? PasteAction.CanvasClipboard
    : PasteAction.NotMine;
#else
static PasteAction Menu(bool box, ClipboardShape c) => PasteRoute.ForContextMenu(box, c);
#endif

#if NEGATIVE_OWNCOPY
// Before round 3: every image answer pasted the clipboard's picture, Quill's
// own canvas copy included (the copied ink came back as a PNG).
Console.WriteLine("  NEGATIVE CONTROL OWNCOPY: Quill's own canvas copy pastes as a picture");
static PasteAction Image(bool own, bool canvasClip) => PasteAction.CanvasImage;
static bool Ours(string? mark, string? token) => false;
#else
static PasteAction Image(bool own, bool canvasClip) => PasteRoute.ForImage(own, canvasClip);
static bool Ours(string? mark, string? token) => CanvasCopyMark.IsOurs(mark, token);
#endif

#if NEGATIVE_MENUFOCUS
// Before round 3: the canvas menu asked at CLICK time whether the box was
// focused - and the menu had taken the focus when it opened.
Console.WriteLine("  NEGATIVE CONTROL MENUFOCUS: the canvas menu re-checks the box's focus at click time");
static bool MenuBox(bool focusedAtOpen, bool stillOnPage) => false;
#else
static bool MenuBox(bool focusedAtOpen, bool stillOnPage) => PasteRoute.MenuBoxFocused(focusedAtOpen, stillOnPage);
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
// clipboard carried - RTF included.
Console.WriteLine("  NEGATIVE CONTROL RICHLOST: markdown converted even with RTF on the clipboard");
static TextInsert ForText(string? t, ClipboardShape c, bool plain) =>
    plain ? TextInsert.PlainText : t != null && PasteRoute.LooksLikeMarkdown(t) ? TextInsert.Markdown
    : c.HasRtf ? TextInsert.Rtf : TextInsert.Text;
static bool LooksMd(string t) => PasteRoute.LooksLikeMarkdown(t);
#elif NEGATIVE_LOOSEMD
// Round 1's markdown test, restated from ff5563d: any backtick, **, ~~, or a
// line starting with #, "- " or "* ".
Console.WriteLine("  NEGATIVE CONTROL LOOSEMD: the round-1 markdown test");
static bool LooksMd(string t) =>
    t.Contains("**") || t.Contains("~~") || t.Contains('`') ||
    t.Split('\n').Any(l => l.StartsWith('#') || l.StartsWith("- ") || l.StartsWith("* "));
static TextInsert ForText(string? t, ClipboardShape c, bool plain) =>
    plain ? TextInsert.PlainText : c.HasRtf ? TextInsert.Rtf
    : t != null && LooksMd(t) ? TextInsert.Markdown : TextInsert.Text;
#elif NEGATIVE_HTMLMD
// Round 2's text decision: HTML beside the text stopped markdown (the owner
// ruled VS Code's HTML + markdown converts).
Console.WriteLine("  NEGATIVE CONTROL HTMLMD: HTML beside the text stops markdown");
static TextInsert ForText(string? t, ClipboardShape c, bool plain) =>
    plain ? TextInsert.PlainText : c.HasRtf ? TextInsert.Rtf : c.HasHtml ? TextInsert.Text
    : t != null && PasteRoute.LooksLikeMarkdown(t) ? TextInsert.Markdown : TextInsert.Text;
static bool LooksMd(string t) => PasteRoute.LooksLikeMarkdown(t);
#else
static TextInsert ForText(string? t, ClipboardShape c, bool plain) => PasteRoute.ForText(t, c, plain);
static bool LooksMd(string t) => PasteRoute.LooksLikeMarkdown(t);
#endif

// ---------------------------------------------------------------------
// Part A - the dispatch model
// ---------------------------------------------------------------------
Console.WriteLine("Part A: one key press, one paste (TODO 8.20)");

// Own: the clipboard holds Quill's OWN current canvas copy (§59.19, A4) -
// what the async mark read in MainWindow.PasteImageAsync reports.
var shapes = new (string Name, ClipboardShape Clip, string? Text, TextInsert RichKind, bool Own)[]
{
    // RichKind: how the text must go in when it is not a plain paste - the
    // ORACLE, written by hand from the rules in §59.10 and §59.19, not computed.
    ("plain 'plain words'",           new(false, true,  false),             "plain words",       TextInsert.Text, false),
    ("plain '!'",                     new(false, true,  false),             "!",                 TextInsert.Text, false),
    ("plain '#'",                     new(false, true,  false),             "#",                 TextInsert.Text, false),
    ("markdown-looking plain",        new(false, true,  false),             "# Title\n- item\n**b**", TextInsert.Markdown, false),
    ("RTF, markdown-looking plain",   new(false, true,  false, true, false), "# Title\n- item",  TextInsert.Rtf, false),
    ("HTML, real markdown (VS Code)", new(false, true,  false, false, true), "**bold** `x`",     TextInsert.Markdown, false),
    ("HTML, ordinary words",          new(false, true,  false, false, true), "plain words",      TextInsert.Text, false),
    ("text + bitmap (Excel range)",   new(true,  true,  false, true, true),  "A1\tB1\r\nA2\tB2", TextInsert.Rtf, false),
    ("text + bitmap, no rich",        new(true,  true,  false),             "A1\tB1",            TextInsert.Text, false),
    ("markdown + bitmap, no rich",    new(true,  true,  false),             "- a\n- b",          TextInsert.Markdown, false),
    ("HTML + text + bitmap",          new(true,  true,  false, false, true), "A1 B1",            TextInsert.Text, false),
    ("bitmap only (another app)",     new(true,  false, false),             null,                TextInsert.Text, false),
    ("bitmap + canvas clipboard, another app's picture", new(true, false, true), null,           TextInsert.Text, false),
    ("Quill's own canvas copy",       new(true,  false, true,  false, false, true), null,    TextInsert.Text, true),
    ("a picture + a stale Quill mark", new(true, false, true,  false, false, true), null,        TextInsert.Text, false),
    // Round 4 (owner's ruling 2026-09-29): what Quill's old canvas copy does
    // once the clipboard holds anything else.
    ("Quill's own copy, nothing rendered (the mark alone)", new(false, false, true, false, false, true), null, TextInsert.Text, true),
    ("a stale or foreign Quill mark alone", new(false, false, true, false, false, true), null,   TextInsert.Text, false),
    ("files or emptied after a Quill copy (old ink in memory)", new(false, false, true), null,   TextInsert.Text, false),
    ("text after a Quill copy (old ink in memory)", new(false, true, true),  "plain words",      TextInsert.Text, false),
    ("markdown after a Quill copy",   new(false, true,  true),              "# Title\n- item",   TextInsert.Markdown, false),
    ("RTF text after a Quill copy",   new(false, true,  true,  true, false), "# Title",          TextInsert.Rtf, false),
    ("text + a stale Quill mark",     new(false, true,  true,  false, false, true), "plain words", TextInsert.Text, false),
    ("empty",                         new(false, false, false),             null,                TextInsert.Text, false),
};

// Where an insert lands, and how the text went in (null: not text).
// BoxNative is the box's own default paste; BoxInlineImage a picture in it.
var keys = new[] { "Ctrl+V", "Shift+Insert", "Ctrl+Shift+V", "box menu Paste", "canvas menu Paste", "canvas menu Paste as plain text" };
// Round 5: "other" = another text control (a Settings field, the calculator,
// the chat) has the keyboard; "caret+other" = a Text caret was left pending
// and then another control took the keyboard. Only the keyboard keys run
// there; the canvas menu is a click on the canvas.
var focuses = new[] { "box", "canvas", "caret", "other", "caret+other" };

List<(string Dest, TextInsert? Kind)> Run(string key, string focus, ClipboardShape clip, string? text, bool own,
                                          bool eventFires, int plainReps, bool boxFirst)
{
    var got = new List<(string, TextInsert?)>();
    var once = new PasteOnce();
    long now = 10_000;
    bool box = focus == "box", caret = focus is "caret" or "caret+other", other = focus is "other" or "caret+other";

    void Text(bool plain)
    {
        if (!clip.HasText || text == null) return;                 // nothing to insert
        got.Add(("BoxText", ForText(text, clip, plain)));
    }
    void Act(PasteAction a, bool plain)
    {
        switch (a)
        {
            // §59.19: an image answer reads the clipboard's mark first
            case PasteAction.CanvasImage:
                if (Image(own, clip.HasCanvasClipboard) == PasteAction.CanvasClipboard) got.Add(("CanvasClip", null));
                else if (clip.HasBitmap) got.Add(("CanvasImage", null));
                // else PasteImageAsync finds no bitmap, says so, and inserts nothing
                break;
            case PasteAction.CanvasClipboard: got.Add(("CanvasClip", null)); break;
            case PasteAction.TextIntoBox: Text(plain); break;
            // §59.35: text from elsewhere, no box: a NEW box. Round 6 (59.46): the
            // owner's ruling "the menu's Paste goes into a pending caret" is
            // RETIRED - a right-click removes the caret before the menu opens
            // (run 29 steps 18 and E4), so the menu's Paste with a caret
            // "pending" in this model is a new box at the click like any other.
            case PasteAction.TextIntoNewBox:
                if (clip.HasText && text != null) got.Add(("NewBoxText", ForText(text, clip, plain)));
                break;
            // §59.37: Ctrl+V with nothing pasteable says so, as the menu does
            case PasteAction.NothingToPaste: got.Add(("StatusNothing", null)); break;
        }
    }
    void Native()
    {
        // The box's own paste, as the engine does it (tools/PasteEngineProof
        // A2): RTF first, then a bitmap over the text.
        if (clip.HasRtf) got.Add(("BoxNative", TextInsert.Rtf));
        else if (clip.HasBitmap) got.Add(("BoxInlineImage", null));
        else if (clip.HasText) got.Add(("BoxNative", TextInsert.Text));
    }
    void BoxKey(bool chord)
    {
        now += 1;
        if (!eventFires) { Native(); return; }
        bool fresh = !Claims() || once.TryClaim(now);
        var a = BoxEvent(clip, fresh, chord);
        if (a == PasteAction.BoxDefault) Native();
        else Act(a, chord);
    }
    void PlainKey()
    {
        now += 1;
        bool fresh = box && (!Claims() || once.TryClaim(now));
        Act(PlainAccel(box, clip, fresh), true);
    }
    // §59.19 (A5): the canvas menu took the focus when it opened; it acts on
    // the box that was focused THEN (still on the page).
    bool menuBox = MenuBox(box, true);

    var handlers = new List<Action>();
    switch (key)
    {
        case "Ctrl+V":
            handlers.Add(() => Act(Accel(box, caret, clip, other), false));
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
            // ContextPaste's default case: NotMine says "Nothing to paste."
            handlers.Add(() => { var m = Menu(menuBox, clip); if (m == PasteAction.NotMine) got.Add(("StatusNothing", null)); else Act(m, false); });
            break;
        case "canvas menu Paste as plain text":
            if (menuBox) handlers.Add(() => Act(PasteRoute.ForContextMenuPlain(menuBox, clip), true));   // offered only then
            break;
    }
    if (boxFirst) handlers.Reverse();
    foreach (var h in handlers) h();
    return got;
}

// For Ctrl+Shift+V the box's "event fires = false" case means the box does
// not treat the key as a paste at all; for the others it means the event is
// not raised and the box's own paste runs unannounced.
List<(string Dest, TextInsert? Kind)> Expected(string key, string focus, (string Name, ClipboardShape Clip, string? Text, TextInsert RichKind, bool Own) s, bool eventFires)
{
    var c = s.Clip;
    bool text = c.HasText;
    var e = new List<(string, TextInsert?)>();
    (string, TextInsert?) image = s.Own ? ("CanvasClip", null) : ("CanvasImage", null);   // A4
    if (focus == "box")
    {
        bool plainKey = key is "Ctrl+Shift+V" or "canvas menu Paste as plain text";
        if (plainKey) { if (text) e.Add(("BoxText", TextInsert.PlainText)); return e; }
        bool viaEvent = key is "Ctrl+V" or "Shift+Insert" or "box menu Paste";
        if (viaEvent && !eventFires)
        {   // not the documented path: the box pastes by itself, once
            if (c.HasRtf) e.Add(("BoxNative", TextInsert.Rtf));
            else if (c.HasBitmap) e.Add(("BoxInlineImage", null));
            else if (text) e.Add(("BoxNative", TextInsert.Text));
            return e;
        }
        if (text) e.Add(("BoxText", s.RichKind));                 // TEXT WINS in a focused box
        else if (c.HasBitmap) e.Add(image);
        else if (key == "canvas menu Paste") e.Add(("StatusNothing", null));   // the menu says so; the box's own paste says nothing
        return e;
    }
    // Round 4, the owner's ruling "Stale canvas copy" (2026-09-29), written
    // by hand: with no box and no caret, a picture is a picture (or Quill's
    // own copy, by its CURRENT mark); TEXT is a new box, whatever old ink
    // Quill still holds; Quill's old ink is pasted only for its own current
    // mark; files or an emptied clipboard paste nothing. (Round 3's oracle
    // wrote the old ink in as correct for 'text + canvas clipboard' and for
    // 'canvas clipboard only' - that was the stale paste.)
    bool ownMarkOnly = !c.HasBitmap && !text && c.HasCanvasMark && c.HasCanvasClipboard && s.Own;
    // Nothing the clipboard holds can be pasted: no picture, no text, no Quill mark.
    bool nothing = !c.HasBitmap && !text && !(c.HasCanvasMark && c.HasCanvasClipboard);
    // Round 5 (59.37), written by hand: ANOTHER text control has the keyboard
    // (with or without a stale pending caret): that control pastes into itself
    // and NOTHING lands on the page, whatever the clipboard holds - no picture,
    // no Quill ink, no new box, no caret box, and no status either.
    if (focus is "other" or "caret+other") return e;
    if (key == "Ctrl+V")
    {
        if (focus == "caret" && text) e.Add(("BoxText", s.RichKind));   // A6: a pending caret takes TEXT first
        else if (c.HasBitmap) e.Add(image);                       // no box: the canvas behaviour
        else if (text) e.Add(("NewBoxText", s.RichKind));         // 59.35: a new box
        else if (ownMarkOnly) e.Add(("CanvasClip", null));
        else if (nothing) e.Add(("StatusNothing", null));         // 59.37: said, as the menu says it
        return e;
    }
    if (key == "canvas menu Paste")
    {
        if (c.HasBitmap) e.Add(image);
        else if (text) e.Add(("NewBoxText", s.RichKind));        // 59.46: never a pending caret's box - the right-click removed it
        else if (ownMarkOnly) e.Add(("CanvasClip", null));
        else if (nothing) e.Add(("StatusNothing", null));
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
foreach (int reps in new[] { 1, 2 })
foreach (bool boxFirst in new[] { false, true })
{
    if (key == "box menu Paste" && focus != "box") continue;       // no box, no box menu
    if (focus is "other" or "caret+other" && key is "canvas menu Paste" or "canvas menu Paste as plain text") continue;   // the menu is a click on the canvas
    if (reps == 2 && key != "Ctrl+Shift+V") continue;
    var got = Run(key, focus, s.Clip, s.Text, s.Own, fires, reps, boxFirst);
    var want = Expected(key, focus, s, fires);
    scen++;
    if (got.Count > 1) doubles++;
    if (!got.SequenceEqual(want))
    {
        scenFail++;
        if (scenFail <= 12)
            Check($"A1 {key}, focus {focus}, {s.Name}, eventFires={fires}, plainAccelRuns={reps}, boxFirst={boxFirst}",
                  false, $"got {Fmt(got)}; want {Fmt(want)}");
    }
}
Check($"A1 every key x shape x focus x order inserts once, in the right place, the right way ({scen} scenarios)",
      scenFail == 0, $"{scenFail} wrong, {doubles} with more than one insert");
Console.WriteLine($"  {scen} scenarios, {scenFail} wrong, {doubles} with more than one insert");

// Named cases.
var sPlain = new ClipboardShape(false, true, false);
Check("A2 screen run 27: Ctrl+Shift+V 'y' into a focused box, box raises its event, either order: one plain insert (was 'yy')",
      Run("Ctrl+Shift+V", "box", sPlain, "y", false, true, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.PlainText) }) &&
      Run("Ctrl+Shift+V", "box", sPlain, "y", false, true, 1, true).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.PlainText) }));
Check("A3 Ctrl+Shift+V if the accelerator runs twice and the box ignores the key: one insert",
      Run("Ctrl+Shift+V", "box", sPlain, "y", false, false, 2, false).Count == 1);
Check("A4 '!' Ctrl+V into a focused box: once (run 26's '!!')",
      Run("Ctrl+V", "box", sPlain, "!", false, true, 1, false).Count == 1);
Check("A5 '#' Ctrl+V into a focused box: once, words in the box's format, NOT markdown (run 27: 'Markdown pasted as rich text.')",
      Run("Ctrl+V", "box", sPlain, "#", false, true, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.Text) }));
var excel = new ClipboardShape(true, true, false, true, true);
Check("A6 an Excel range (RTF + text + bitmap) into a focused box: the RTF, no image",
      Run("Ctrl+V", "box", excel, "A1\tB1", false, true, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.Rtf) }));
Check("A7 an Excel range with NO box focused: a canvas image (unchanged)",
      Run("Ctrl+V", "canvas", excel, "A1\tB1", false, true, 1, false).SequenceEqual(new[] { ("CanvasImage", (TextInsert?)null) }));
Check("A8 Word RTF whose plain form is '# Heading': the RTF, formatting and all, not markdown",
      ForText("# Heading", new(false, true, false, true, false), false) == TextInsert.Rtf);
Check("A9 (59.19, ruling) HTML beside real markdown '**b**' (VS Code): converted",
      ForText("**b**", new(false, true, false, false, true), false) == TextInsert.Markdown);
Check("A9b HTML beside ordinary words: words in the box's format",
      ForText("plain words", new(false, true, false, false, true), false) == TextInsert.Text);
Check("A10 genuine markdown with no rich format is still converted",
      ForText("# Heading\n- one\n- two", sPlain, false) == TextInsert.Markdown);
Check("A11 (59.19) text + bitmap with NO RTF: words, never RichEdit's own paste (which takes the bitmap)",
      ForText("A1\tB1", new(true, true, false), false) == TextInsert.Text);
foreach (bool b in new[] { false, true })
foreach (bool t in new[] { false, true })
    Check($"A12 Ctrl+V's accelerator with a box focused leaves it to the box (bitmap={b} text={t})",
          Accel(true, false, new(b, t, true), false) == PasteAction.LeaveToBox);
var textBitmap = new ClipboardShape(true, true, false);
Check("A12b (59.19, A6) a pending Text caret takes the TEXT of text + bitmap, as a focused box does",
      Accel(false, true, textBitmap, false) == PasteAction.TextIntoBox && Accel(false, false, textBitmap, false) == PasteAction.CanvasImage);

// Round 4, the owner's ruling "Stale canvas copy" (2026-09-29).
var afterQuillCopy = new ClipboardShape(false, true, true);                       // text copied after a Quill copy
var staleMarkText = new ClipboardShape(false, true, true, false, false, true);
var filesAfterCopy = new ClipboardShape(false, false, true);
var ownMarkAlone = new ClipboardShape(false, false, true, false, false, true);
Check("A12c text copied after a Quill canvas copy, no box and no caret: a NEW box, never the old ink (Ctrl+V and the canvas menu's Paste)",
      Accel(false, false, afterQuillCopy, false) == PasteAction.TextIntoNewBox && Menu(false, afterQuillCopy) == PasteAction.TextIntoNewBox
      && Accel(false, false, staleMarkText, false) == PasteAction.TextIntoNewBox && Menu(false, staleMarkText) == PasteAction.TextIntoNewBox);
Check("A12d files, or an emptied clipboard, after a Quill copy: nothing is pasted, and BOTH say 'Nothing to paste.' (Ctrl+V since round 5; the menu always)",
      Accel(false, false, filesAfterCopy, false) == PasteAction.NothingToPaste && Menu(false, filesAfterCopy) == PasteAction.NotMine
      && Accel(false, false, default, false) == PasteAction.NothingToPaste && Menu(false, default) == PasteAction.NotMine);
Check("A12e Quill's own mark with no picture is routed to the async mark check (CanvasImage), never straight to the ink",
      Accel(false, false, ownMarkAlone, false) == PasteAction.CanvasImage && Menu(false, ownMarkAlone) == PasteAction.CanvasImage);
{
    // No route answers CanvasClipboard before the token has been read: that
    // answer is ForImage's alone. Every shape x focus x caret.
    int n = 0, bad = 0;
    for (int bits = 0; bits < 64; bits++)
    foreach (bool bf in new[] { false, true })
    foreach (bool pc in new[] { false, true })
    foreach (bool other in new[] { false, true })
    {
        var c = new ClipboardShape((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0);
        n++;
        if (PasteRoute.ForAccelerator(bf, pc, c, other) == PasteAction.CanvasClipboard || PasteRoute.ForContextMenu(bf, c) == PasteAction.CanvasClipboard
            || Accel(bf, pc, c, other) == PasteAction.CanvasClipboard || Menu(bf, c) == PasteAction.CanvasClipboard) bad++;
    }
    Check($"A12f no paste route answers CanvasClipboard itself ({n} shape x focus combinations): the canvas clipboard is pasted only through ForImage, after the mark's token is read",
          bad == 0, $"{bad} combinations");
}
{
    // Round 5 (59.37): another text control (a Settings field, the calculator,
    // the chat) has the keyboard. Ctrl+V's accelerator pastes NOTHING onto the
    // canvas by ANY route - not a picture, not Quill's ink, not a new box, not
    // a pending caret - and shows no status: the focused control pastes.
    // Every clipboard shape (64) x a pending caret or not, through the
    // harness's Accel (which a control replaces) and the shipped function.
    int n = 0, wrong = 0, routed = 0;
    string first = "";
    for (int bits = 0; bits < 64; bits++)
    foreach (bool pc in new[] { false, true })
    {
        var c = new ClipboardShape((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0);
        n++;
        foreach (var got in new[] { Accel(false, pc, c, true), PasteRoute.ForAccelerator(false, pc, c, true) })
            if (got != PasteAction.NotMine && wrong++ == 0) first = $"bitmap={c.HasBitmap} text={c.HasText} canvasClip={c.HasCanvasClipboard} mark={c.HasCanvasMark} caret={pc}: {got}";
        // the same clipboard with NO other control does paste or say something (the guard is not a blanket NotMine)
        if (PasteRoute.ForAccelerator(false, pc, c, false) != PasteAction.NotMine) routed++;
    }
    Check($"A12g with another text control focused, Ctrl+V's accelerator answers NotMine for every clipboard shape, with and without a pending caret ({n} combinations): no picture, no Quill ink, no new box, no caret box, no status",
          wrong == 0, $"{wrong} wrong; first {first}");
    Check("A12g2 the guard is not a blanket: the same shapes with no other control do paste or say 'Nothing to paste.' (every combination answers something)",
          routed == n, $"{routed} of {n}");
    var text = new ClipboardShape(false, true, false);
    var bitmap = new ClipboardShape(true, false, false);
    Check("A12g3 one route at a time, by hand, with another control focused: a picture, Quill's own ink, text after a Quill copy, text at a pending caret, text + picture",
          PasteRoute.ForAccelerator(false, false, bitmap, true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, false, ownMarkAlone, true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, false, new ClipboardShape(true, false, true, false, false, true), true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, false, afterQuillCopy, true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, true, text, true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, false, new ClipboardShape(true, true, false), true) == PasteAction.NotMine
          && PasteRoute.ForAccelerator(false, false, default, true) == PasteAction.NotMine);
    Check("A12h the other-control guard changes nothing else: a focused canvas box still owns the key (LeaveToBox, other or not), and with no other control every route is as before",
          PasteRoute.ForAccelerator(true, false, text, true) == PasteAction.LeaveToBox && PasteRoute.ForAccelerator(true, false, text, false) == PasteAction.LeaveToBox
          && PasteRoute.ForAccelerator(false, true, text, false) == PasteAction.TextIntoBox
          && PasteRoute.ForAccelerator(false, false, text, false) == PasteAction.TextIntoNewBox
          && PasteRoute.ForAccelerator(false, false, bitmap, false) == PasteAction.CanvasImage
          && PasteRoute.ForAccelerator(false, false, ownMarkAlone, false) == PasteAction.CanvasImage);
    // Round 5 (59.37): Ctrl+V with nothing pasteable says "Nothing to paste." exactly when
    // the canvas menu's Paste does - the oracle is the shape's own three fields, by hand.
    int say = 0, sayWrong = 0;
    for (int bits = 0; bits < 64; bits++)
    foreach (bool pc in new[] { false, true })
    foreach (bool other in new[] { false, true })
    foreach (bool bx in new[] { false, true })
    {
        var c = new ClipboardShape((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0);
        bool nothing = !c.HasBitmap && !c.HasText && !(c.HasCanvasMark && c.HasCanvasClipboard);
        bool says = Accel(bx, pc, c, other) == PasteAction.NothingToPaste;
        bool should = nothing && !bx && !other;                         // never with a box, never over another control
        if (says) say++;
        if (says != should) sayWrong++;
        if (!bx && !other && says != (Menu(false, c) == PasteAction.NotMine)) sayWrong++;   // the menu says it for exactly these
    }
    Check($"A12j Ctrl+V says 'Nothing to paste.' for exactly the clipboards the canvas menu says it for (no picture, no text, no current-looking Quill mark), never with a box focused and never over another text control ({say} of 512 combinations)",
          sayWrong == 0 && say > 0, $"{sayWrong} wrong");
}
{
    var click = new System.Numerics.Vector2(40, 50);
    var pointer = new System.Numerics.Vector2(7, 8);
    var centre = new System.Numerics.Vector2(300, 200);
    Check("A12i where the new box goes: the canvas menu's click point; Ctrl+V's pointer; the view centre when the pointer is off the page",
          PasteRoute.NewBoxAt(click, null, centre) == click && PasteRoute.NewBoxAt(click, pointer, centre) == click
          && PasteRoute.NewBoxAt(null, pointer, centre) == pointer && PasteRoute.NewBoxAt(null, null, centre) == centre);
}

// Round 6 (59.42): the box a paste made is taken off whole by the one Ctrl+Z.
{
    bool all = true;
    foreach (bool e in new[] { false, true })
    foreach (bool r in new[] { false, true })
    foreach (bool top in new[] { false, true })
        all &= PasteRoute.PastedBoxUndone(e, r, top) == (e && r && top);
    Check("A12k a pasted box is taken off exactly when it is empty AND the control has an undone paste to redo AND the box's creation is the last page action (a box emptied by hand has nothing to redo; one with later history is left to the history)",
          all && !PasteRoute.PastedBoxUndone(true, false, true) && PasteRoute.PastedBoxUndone(true, true, true));
}

// Item 1 (paste-undo): after a failed guarded flush leaves a paste-born box empty
// and focused with CanUndo() == false, a second Ctrl+Z and a second Dial Undo must
// reach the same state without losing PastedRtf.
{
    bool routeOk = true, undoOk = true;
    foreach (bool e in new[] { false, true })
    foreach (bool u in new[] { false, true })
    foreach (bool r in new[] { false, true })
    foreach (bool top in new[] { false, true })
        routeOk &= PasteRoute.RouteFocusedPastedBoxUndo(e, u, r, top) == (!u && e && r && top);
    foreach (bool top in new[] { false, true })
    foreach (bool live in new[] { false, true })
    foreach (bool e in new[] { false, true })
    foreach (bool r in new[] { false, true })
    {
        var expect = !top ? PasteRoute.PastedBoxUndoEffect.Keep
            : (live && e && r) ? PasteRoute.PastedBoxUndoEffect.RestorePastedAndClear
            : PasteRoute.PastedBoxUndoEffect.ClearOnly;
        undoOk &= PasteRoute.OnUndoAfterFlush(top, live, e, r) == expect;
    }

    // Simulate paste -> Ctrl+Z (flush fails) -> optional second fail -> Ctrl+Z vs Dial Undo -> Redo.
    static (bool boxOnPage, bool pasteBornActive, string modelRtf, bool focusedSurface, bool topIsCreation)
        RunSecondUndo(bool viaCtrlZ, bool secondFlushSucceeds)
    {
        const string pastedRtf = "{\\rtf1 pasted}";
        bool boxOnPage = true, pasteBornActive = true, focusedSurface = false, topIsCreation = true;
        string modelRtf = pastedRtf;
        // 1st Ctrl+Z empties box; flush fails so nothing is popped and _pasteBorn stays active.
        bool empty = true, canUndo = false, canRedo = true;
        // 2nd Undo attempt
        if (viaCtrlZ)
        {
            if (PasteRoute.RouteFocusedPastedBoxUndo(empty, canUndo, canRedo, topIsCreation) && secondFlushSucceeds)
            {
                pasteBornActive = false;
                modelRtf = pastedRtf;
                boxOnPage = false;
                topIsCreation = false;
                focusedSurface = true;
            }
        }
        else if (secondFlushSucceeds)
        {
            modelRtf = "{\\rtf1 }"; // flush wrote empty live box before Undo ran
            var eff = PasteRoute.OnUndoAfterFlush(topIsCreation, isLiveBox: true, empty, canRedo);
            if (eff == PasteRoute.PastedBoxUndoEffect.RestorePastedAndClear)
            {
                pasteBornActive = false;
                modelRtf = pastedRtf;
                focusedSurface = true;
            }
            else if (eff == PasteRoute.PastedBoxUndoEffect.ClearOnly)
            {
                pasteBornActive = false;
            }
            boxOnPage = false;
            topIsCreation = false;
        }
        return (boxOnPage, pasteBornActive, modelRtf, focusedSurface, topIsCreation);
    }

    var ctrlZ = RunSecondUndo(viaCtrlZ: true, secondFlushSucceeds: true);
    var dial = RunSecondUndo(viaCtrlZ: false, secondFlushSucceeds: true);
    var ctrlZFail = RunSecondUndo(viaCtrlZ: true, secondFlushSucceeds: false);
    var dialFail = RunSecondUndo(viaCtrlZ: false, secondFlushSucceeds: false);
    bool sameSuccess = ctrlZ == dial && !ctrlZ.boxOnPage && !ctrlZ.pasteBornActive
        && ctrlZ.modelRtf == "{\\rtf1 pasted}" && ctrlZ.focusedSurface && !ctrlZ.topIsCreation;
    bool sameFail = ctrlZFail == dialFail && ctrlZFail.boxOnPage && ctrlZFail.pasteBornActive
        && ctrlZFail.modelRtf == "{\\rtf1 pasted}" && !ctrlZFail.focusedSurface && ctrlZFail.topIsCreation;
    Check("A12l after a failed guarded flush on a pasted box, a second Ctrl+Z and a Dial Undo agree: both keep _pasteBorn and PastedRtf if flush fails again, and both restore PastedRtf, remove the box, clear _pasteBorn and take focus when it succeeds",
          routeOk && undoOk && sameSuccess && sameFail,
          $"route={routeOk} undo={undoOk} success={sameSuccess} ({ctrlZ} vs {dial}) fail={sameFail} ({ctrlZFail} vs {dialFail})");
}

// Item 2 (paste-undo): _pasteBorn is cleared once an emptied paste-born box holds
// newly typed text (not a redo), never on initial paste, typing over without emptying,
// or Redo back to the pasted content.
{
    bool clearOk = true;
    foreach (bool sawEmpty in new[] { false, true })
    foreach (bool empty in new[] { false, true })
    foreach (bool canRedo in new[] { false, true })
    foreach (bool matches in new[] { false, true })
        clearOk &= PasteRoute.ClearPasteBorn(sawEmpty, empty, canRedo, matches)
                   == (sawEmpty && !empty && !canRedo && !matches);
    Check("A12m ClearPasteBorn clears _pasteBorn only after the box was emptied and now holds non-empty non-pasted text with nothing to redo (never on fresh paste, typing without emptying, while empty, or on Redo)",
          clearOk
          && !PasteRoute.ClearPasteBorn(false, false, false, true)
          && !PasteRoute.ClearPasteBorn(false, false, false, false)
          && !PasteRoute.ClearPasteBorn(true, true, true, false)
          && !PasteRoute.ClearPasteBorn(true, false, false, true)
          && !PasteRoute.ClearPasteBorn(true, false, true, true)
          && PasteRoute.ClearPasteBorn(true, false, false, false));
}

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
Check("A17 no clipboard text reads as words (nothing to insert)", ForText(null, default, false) == TextInsert.Text);
// Round 5 (59.38): what counts as RTF is what the engine parses (measured in
// tools/PasteEngineProof H4 against WinUIEdit.dll, which agrees on every
// payload there); the table here is written by hand from that measurement.
foreach (var (p, want) in new (string?, bool)[]
{
    (null, false), ("", false), ("not rtf at all", false), (@"{\rtf", false), (@"{\rtfx some words", false), (@"{\rtf2 words}", false), (@"{\rtf0 hello}", false),
    (@"{\rtf some code in text}", false), (@"{\RTF1 hello}", false), (@" {\rtf1 hello}", false), (@"{ \rtf1 hello}", false), (@"{\urtf1 hello}", false), (@"\rtf1 hello", false),
    (@"{\rtf1", true), (@"{\rtf1}", true), (@"{\rtf1\ansi hello}", true), (@"{\rtf12 hello}", true), (@"{\rtf1 unterminated", true),
})
    Check($"A20 IsRtf({(p == null ? "null" : "\"" + Show(p) + "\"")}) == {want}", PasteRoute.IsRtf(p) == want);
Check("A21 InsertedAsLiteral: the box holding the raw payload is literal, a parsed payload or nothing is not",
      PasteRoute.InsertedAsLiteral(@"{\rtf some code in text}", @"{\rtf some code in text}")
      && PasteRoute.InsertedAsLiteral("{\\rtf a\rb}", "{\\rtf a\r\nb}") && PasteRoute.InsertedAsLiteral("{\\rtf a\rb}", "{\\rtf a\nb}")
      && !PasteRoute.InsertedAsLiteral("hello", @"{\rtf1 hello}") && !PasteRoute.InsertedAsLiteral("", @"{\rtf1}") && !PasteRoute.InsertedAsLiteral("", "")
      && !PasteRoute.InsertedAsLiteral(@"{\rtf1 x}", @"{\rtf1 y}"));

// §59.19 (A4): Quill's own canvas copy, by its mark.
{
    string t1 = CanvasCopyMark.NewToken(), t2 = CanvasCopyMark.NewToken();
    string mark = CanvasCopyMark.Payload(t1);
    Check("A18 the mark of the CURRENT copy is ours", Ours(mark, t1));
    Check("A18b an OLDER copy's mark (another token) is not ours", !Ours(mark, t2) && t1 != t2);
    Check("A18c no mark, an empty mark, or no canvas copy in memory: not ours",
          !Ours(null, t1) && !Ours("", t1) && !Ours(mark, null) && !Ours(mark, ""));
    Check("A18d another process's mark (another Quill, another token) is not ours", !Ours(CanvasCopyMark.Payload(CanvasCopyMark.NewToken()), t1));
    Check("A18e the mark reads back whether the clipboard stored the string as UTF-16 or UTF-8, NUL-terminated or not",
          Ours(CanvasCopyMark.FromBytes(System.Text.Encoding.Unicode.GetBytes(mark + "\0")), t1)
          && Ours(CanvasCopyMark.FromBytes(System.Text.Encoding.UTF8.GetBytes(mark)), t1)
          && !Ours(CanvasCopyMark.FromBytes(System.Text.Encoding.UTF8.GetBytes(CanvasCopyMark.Payload(t2))), t1));
    Check("A18f ours pastes the canvas clipboard; ours with no canvas clipboard in memory, or anyone else's, is a picture",
          Image(true, true) == PasteAction.CanvasClipboard && Image(true, false) == PasteAction.CanvasImage
          && Image(false, true) == PasteAction.CanvasImage);
    Check("A18g (round 4) a canvas copy replaces the clipboard with a picture always, with NO picture only when the mark went in (the mark alone), and otherwise leaves it",
          CanvasCopyMark.ShouldPush(true, true) && CanvasCopyMark.ShouldPush(false, true)
          && CanvasCopyMark.ShouldPush(true, false) && !CanvasCopyMark.ShouldPush(false, false));
}
// Round 6 (59.45, screen run 29 step 16): Quill's own FRESH copy pasted as a
// picture - a read of the mark that FAILED was taken for "not ours". The loop was
// MainWindow.ClipboardIsOwnCanvasCopyAsync, DELETED in round 8; the shipped loop is
// ClipboardFlow.ReadOwnAsync (part E, E7), run there on the shipped code. ReadModel
// below is the round 6 model of it, kept for the checks of the SHIPPED decisions
// (CanvasCopyMark.ShouldRetry and RetryDelayMs): its "Ours false" after the last try
// is "no ink", which is what the shipped Busy answer also pastes - the difference
// (Busy is not a picture) is E7's. A script is what each successive read of the
// clipboard returns.
#if NEGATIVE_MARKBUSY
Console.WriteLine("  NEGATIVE CONTROL MARKBUSY: one read of the mark; a read that failed is 'not ours'");
#endif
static (bool Ours, int Reads, int WaitedMs) ReadModel(CanvasCopyMark.MarkRead[] script, bool shapeSawMark)
{
    int waited = 0;
    for (int attempt = 0; ; attempt++)
    {
        var read = script[Math.Min(attempt, script.Length - 1)];
#if NEGATIVE_MARKBUSY
        return (read == CanvasCopyMark.MarkRead.Ours, attempt + 1, waited);
#else
        if (!CanvasCopyMark.ShouldRetry(read, shapeSawMark)) return (read == CanvasCopyMark.MarkRead.Ours, attempt + 1, waited);
        int w = CanvasCopyMark.RetryDelayMs(attempt);
        if (w < 0) return (false, attempt + 1, waited);
        waited += w;
#endif
    }
}
{
    var O = CanvasCopyMark.MarkRead.Ours; var S = CanvasCopyMark.MarkRead.Stale; var N = CanvasCopyMark.MarkRead.NoMark; var B = CanvasCopyMark.MarkRead.Busy;
    string t1 = CanvasCopyMark.NewToken(), t2 = CanvasCopyMark.NewToken();
    Check("A18h Judge: no mark is NoMark; the current token is Ours; another token is Stale (an older copy, another Quill); an empty mark is Stale",
          CanvasCopyMark.Judge(false, null, t1) == N && CanvasCopyMark.Judge(false, CanvasCopyMark.Payload(t1), t1) == N
          && CanvasCopyMark.Judge(true, CanvasCopyMark.Payload(t1), t1) == O
          && CanvasCopyMark.Judge(true, CanvasCopyMark.Payload(t2), t1) == S && CanvasCopyMark.Judge(true, "", t1) == S && CanvasCopyMark.Judge(true, null, t1) == S);
    var a = ReadModel(new[] { B, O }, true);
    var b = ReadModel(new[] { B, B, N, O }, true);
    var c = ReadModel(new[] { B }, true);
    Check("A18i a read that FAILED is tried again, and Quill's own copy then pastes as ink (the run 29 failure: it pasted a picture): busy then ours; busy, busy, no-mark, ours; and a clipboard busy for every try gives up after 4 waits",
          a.Ours && a.Reads == 2 && a.WaitedMs == 40 && b.Ours && b.Reads == 4 && b.WaitedMs == 40 + 80 + 160 && !c.Ours && c.Reads == 5 && c.WaitedMs == 600,
          $"{a} {b} {c}");
    var d = ReadModel(new[] { S, O }, true);
    var e = ReadModel(new[] { S }, false);
    Check("A18j a mark that was READ and carries another token is final: a stale mark is not retried, never becomes ink even if the next read would say ours, and waits for nothing",
          !d.Ours && d.Reads == 1 && d.WaitedMs == 0 && !e.Ours && e.Reads == 1 && e.WaitedMs == 0);
    var f = ReadModel(new[] { N }, false);
    var g = ReadModel(new[] { N, O }, true);
    var h = ReadModel(new[] { N }, true);
    Check("A18k 'no mark' is final when the shape read at the same key press saw none (another app's picture waits for nothing), is read again when the shape DID see the mark (the two disagree: one was a failure), and gives up after 600 ms if it stays absent",
          !f.Ours && f.Reads == 1 && f.WaitedMs == 0 && g.Ours && g.Reads == 2 && !h.Ours && h.Reads == 5 && h.WaitedMs == 600, $"{f} {g} {h}");
    {
        // Every script of up to 5 reads over the four outcomes x the shape's answer, against an
        // oracle written here from the rule alone: the first read that is Ours wins, the first
        // that is Stale loses, a Busy (or a NoMark the shape contradicts) goes on to the next, and
        // after the fifth read nothing is ours.
        int n = 0, bad = 0, maxWait = 0, staleInk = 0;
        string first = "";
        var all = new[] { O, S, N, B };
        foreach (bool saw in new[] { false, true })
        for (int code = 0; code < 1024; code++)
        {
            var script = Enumerable.Range(0, 5).Select(i => all[(code >> (2 * i)) & 3]).ToArray();
            var got = ReadModel(script, saw);
            bool want = false;
            for (int i = 0; i < 5; i++)
            {
                var r = script[i];
                if (r == O) { want = true; break; }
                if (r == S) break;
                if (r == N && !saw) break;
            }
            n++;
            if (got.WaitedMs > maxWait) maxWait = got.WaitedMs;
            if (got.Ours && script.TakeWhile(x => x != O).Contains(S)) staleInk++;
            if (got.Ours != want && bad++ == 0) first = $"{string.Join(",", script)} saw={saw}: got {got.Ours}, want {want}";
        }
        Check($"A18l every script of five reads x the shape's answer ({n} runs): ink exactly when the oracle says so, NEVER after a stale read, and never more than 600 ms of waiting (worst {maxWait} ms)",
              bad == 0 && staleInk == 0 && maxWait <= 600, bad == 0 ? $"{staleInk} stale-then-ink" : $"{bad} wrong; first {first}");
    }
    Check("A18m the retry schedule is 40, 80, 160, 320 ms and then gives up",
          CanvasCopyMark.RetryDelayMs(0) == 40 && CanvasCopyMark.RetryDelayMs(1) == 80 && CanvasCopyMark.RetryDelayMs(2) == 160
          && CanvasCopyMark.RetryDelayMs(3) == 320 && CanvasCopyMark.RetryDelayMs(4) == -1 && CanvasCopyMark.RetryDelayMs(100) == -1);
}
// §59.19 (A5): the canvas menu's box.
Check("A19 the canvas menu acts on the box focused when it OPENED, if it is still on the page",
      MenuBox(true, true) && !MenuBox(true, false) && !MenuBox(false, true));
Check("A19b with a box focused at open time, the menu's Paste as plain text puts the words in it; Paste puts the text in it",
      Run("canvas menu Paste as plain text", "box", sPlain, "y", false, true, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.PlainText) })
      && Run("canvas menu Paste", "box", sPlain, "y", false, true, 1, false).SequenceEqual(new[] { ("BoxText", (TextInsert?)TextInsert.Text) }));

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
Check("B3 (59.19) heading + body is a BLOCK: each of its two lines ends with its own paragraph mark", Pars(r2) == 2, Show(r2));
Check("B3d (59.19) a one-line block '- only' ends with its mark (round 2 gave none, so no bullet)", Pars(Md("- only")) == 1, Show(Md("- only")));
Check("B3e (59.19) a block's trailing newline is its last line's own mark, not an extra paragraph", Pars(Md("- a\n- b\n")) == 2 && Pars(Md("- a\n- b")) == 2);
Check("B3f (59.19) inline-only text is not a block: one line has no mark, two lines one", Pars(Md("**b**")) == 0 && Pars(Md("**a**\nb")) == 1);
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
// Part E - ROUND 8 (CONCEPTS-REF 59.58 to 59.60), screen run 30 step 6: THE
// CLIPBOARD'S ORDERING RULES, run against a SCRIPTED clipboard.
//
//   1. A cut deletes ONLY after its copy has landed on the clipboard. Run 30 e:
//      Ctrl+X while another program held the clipboard showed "Cut." at +142 ms,
//      removed the stroke, and said "Not cut" at +699 ms. A cut whose copy does
//      not land changes nothing on the page and adds no history entry.
//   2. A clipboard another program holds is READ AGAIN - the whole read, shape
//      and mark - on the bounded backoff (40, 80, 160, 320 ms), and only a
//      clipboard still unreadable after the last try says "Another program is
//      holding the clipboard - try again.". Never "Nothing to paste." for a busy
//      clipboard, never a picture of Quill's own copy (run 30 b and c).
//
// What runs here is the SHIPPED code (PasteRoute.cs: ClipboardFlow.PushAsync,
// CutAsync, ReadWithRetryAsync, ReadOwnAsync, ImageAnswerAsync, ReadChecked and
// PasteRoute.ForAccelerator) with the clipboard, the clock and the page passed
// in. The clipboard script is virtual time: a read or write FAILS while the
// clock is before the hold's end. What is NOT here: that WinUI's
// Clipboard.GetContent / Contains throw or read empty while another program
// holds the clipboard, and what a real emptied-by-Clear() clipboard shows the
// view - that MainWindow.LookAtClipboard throws or reads nothing while the
// clipboard is held, that ClipboardOpens fails while it is held and succeeds on
// the Clear() leftovers, are the screen's - cliphold.ps1, clipempty.ps1), and the
// glue in MainWindow (pinned in part D).
// ---------------------------------------------------------------------
Console.WriteLine("Part E: a cut deletes only after its copy landed; a busy clipboard is read again (round 8, 59.58 to 59.60)");

// ---- the virtual clock -----------------------------------------------
long vnow = 0;
int vseq = 0;
var vtimers = new SortedDictionary<(long At, int Seq), TaskCompletionSource>();
Task VDelay(int ms)
{
    var tcs = new TaskCompletionSource();
    vtimers[(vnow + ms, vseq++)] = tcs;
    return tcs.Task;
}
void VRun()
{
    while (vtimers.Count > 0)
    {
        var k = vtimers.Keys.First();
        var t = vtimers[k];
        vtimers.Remove(k);
        vnow = k.At;
        t.SetResult();
    }
}
void VReset() { vnow = 0; vseq = 0; vtimers.Clear(); }

// ---- the decisions under test, and the pre-fix ones as negative controls ----
#if NEGATIVE_CUTFIRST
Console.WriteLine("  NEGATIVE CONTROL CUTFIRST: the selection is deleted before the copy is pushed");
static async Task<CutResult> CutX(Func<Task<PushOutcome>> push, Func<bool> tokenStillCurrent, Action delete)
{
    delete();
    var o = await push();
    return o == PushOutcome.Landed ? CutResult.Cut : CutResult.NotCut;
}
#elif NEGATIVE_CUTSUPERSEDED
Console.WriteLine("  NEGATIVE CONTROL CUTSUPERSEDED: rounds 6 and 7 - a copy a newer copy superseded counts as landed (it returned true)");
static async Task<CutResult> CutX(Func<Task<PushOutcome>> push, Func<bool> tokenStillCurrent, Action delete)
{
    var o = await push();
    if (o == PushOutcome.Failed) return CutResult.NotCut;
    delete();
    return CutResult.Cut;
}
#else
static Task<CutResult> CutX(Func<Task<PushOutcome>> push, Func<bool> tokenStillCurrent, Action delete)
    => ClipboardFlow.CutAsync(push, tokenStillCurrent, () => { delete(); return true; });   // (round 11: what a deletion that removes nothing says is tools/Round10Proof A4/A5)
#endif

// ---- E1: the checked read tells a held clipboard from an empty one by what FAILED (round 9, 59.64) ----
// Screen run 31 step 2 (e): a .NET app's Clipboard.Clear() leaves only "DataObject" and "Ole Private Data"
// (CountClipboardFormats 2, the WinRT view lists nothing). Round 8 read that as HELD from the counts and
// Ctrl+V waited ~770 ms to say "Another program is holding the clipboard". The shipped rule
// (ClipboardFlow.ReadChecked) asks what actually failed: a look that THREW, or a clipboard with nothing
// usable that will NOT OPEN, is held; one that opened and holds nothing usable is empty.
//
// The clipboard here is SCRIPTED. A "call" is a look through the view or an attempt to open, numbered in
// the order they are made (look 1, open, look 2); Held(call) says whether another program holds the
// clipboard at that call. A held look throws (ThrowWhenHeld) or shows nothing; a held open fails.
// SystemFormats / ViewFormats are what round 8 counted; the shipped rule does not look at them.
#if NEGATIVE_CLEARHELD
Console.WriteLine("  NEGATIVE CONTROL CLEARHELD: round 8 - the COUNTS decide: nothing usable while the system lists formats the view does not is HELD");
(ClipboardShape Shape, bool Failed) CheckedRead(Func<ClipboardLook> look, Func<bool> opens, int sys, int view)
{
    var l = look();
    return (l.Shape, l.Threw || (!l.Recognised && sys > 0 && view == 0));
}
#elif NEGATIVE_NOOPENPROBE
Console.WriteLine("  NEGATIVE CONTROL NOOPENPROBE: round 7 - a look that found nothing and did not throw is an EMPTY clipboard (the clipboard is never asked to open)");
(ClipboardShape Shape, bool Failed) CheckedRead(Func<ClipboardLook> look, Func<bool> opens, int sys, int view)
{
    var l = look();
    return (l.Shape, l.Threw);
}
#elif NEGATIVE_NORELOOK
Console.WriteLine("  NEGATIVE CONTROL NORELOOK: the open is asked, but when it succeeds the FIRST look's nothing is the answer (no second look)");
(ClipboardShape Shape, bool Failed) CheckedRead(Func<ClipboardLook> look, Func<bool> opens, int sys, int view)
{
    var l = look();
    if (l.Threw) return (l.Shape, true);
    if (l.Recognised) return (l.Shape, false);
    return (l.Shape, !opens());
}
#else
(ClipboardShape Shape, bool Failed) CheckedRead(Func<ClipboardLook> look, Func<bool> opens, int sys, int view)
    => ClipboardFlow.ReadChecked(look, opens);
#endif
(Func<ClipboardLook> Look, Func<bool> Opens, Func<int> Calls) ScriptClip(ClipboardShape content, bool throwWhenHeld, Func<int, bool> held)
{
    int calls = 0;
    // round 10: a held look carries InkSurface.HasCanvasClipboard exactly as the shipped LookAtClipboard does (the in-memory
    // canvas clipboard is true when Quill's own fresh copy is what is being pasted) - it was default(ClipboardShape), which hid
    // the round 9 review's mutant S2 (Recognised counting that flag)
    return (() => { calls++; return held(calls) ? new ClipboardLook(new ClipboardShape(false, false, true), throwWhenHeld) : new ClipboardLook(content, false); },
            () => { calls++; return !held(calls); },
            () => calls);
}
{
    var cText = new ClipboardShape(false, true, false);
    var cOwn = new ClipboardShape(true, false, true, false, false, true);
    var cPic = new ClipboardShape(true, false, true);
    var cNone = new ClipboardShape(false, false, false);
    var e1contents = new (string Name, ClipboardShape Shape, int Sys, int View)[]
    {
        ("text", cText, 3, 3),
        ("Quill's own copy (picture + mark)", cOwn, 4, 4),
        ("another program's picture", cPic, 2, 2),
        ("nothing at all (EmptyClipboard)", cNone, 0, 0),
        ("only DataObject and Ole Private Data, as after .NET's Clipboard.Clear() (run 31 step 2 e)", cNone, 2, 0),
        ("only files", cNone, 2, 2),
    };
    bool Usable(ClipboardShape s) => s.HasBitmap || s.HasText || s.HasRtf || s.HasHtml || s.HasCanvasMark;

    // E1: a clipboard nobody holds, every content: read whole, never failed, and a usable one costs one look and no open
    {
        int bad = 0; string first = "";
        foreach (var (name, shape, sys, view) in e1contents)
        {
            var c = ScriptClip(shape, true, _ => false);
            var r = CheckedRead(c.Look, c.Opens, sys, view);
            int wantCalls = Usable(shape) ? 1 : 3;
            if ((r.Failed || !r.Shape.Equals(shape) || c.Calls() != wantCalls) && bad++ == 0)
                first = $"{name}: failed {r.Failed}, {c.Calls()} calls (want {wantCalls})";
        }
        Check("E1 a clipboard nobody holds is never FAILED, whatever it holds or however its formats are counted: a usable one is read by one look and no open; one with nothing usable (nothing at all, only the leftovers of .NET's Clipboard.Clear(), only files) is opened, looked at again and is EMPTY",
              bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
    // E1b: every contiguous hold over the three calls (and no hold), a held look throwing or showing nothing
    {
        int n = 0, bad = 0; string first = "";
        var windows = new List<(int A, int B)> { (0, 0) };
        for (int a = 1; a <= 3; a++) for (int b = a; b <= 3; b++) windows.Add((a, b));
        foreach (var (name, shape, sys, view) in e1contents)
        foreach (bool throws in new[] { false, true })
        foreach (var (wa, wb) in windows)
        {
            var c = ScriptClip(shape, throws, call => wa > 0 && call >= wa && call <= wb);
            var r = CheckedRead(c.Look, c.Opens, sys, view);
            n++;
            bool usable = Usable(shape), none = wa == 0;
            bool covers(int k) => wa > 0 && k >= wa && k <= wb;
            string why = "";
            if (none && r.Failed) why = "failed with nobody holding the clipboard";
            else if (!r.Failed && usable && !Usable(r.Shape)) why = "a held clipboard with something on it was taken for an EMPTY one";
            else if (!r.Failed && Usable(r.Shape) && !r.Shape.Equals(shape)) why = "read something the clipboard does not hold";
            else if (wa == 1 && wb == 3 && !r.Failed) why = "held for the whole read and not failed";
            else if (covers(2) && (!usable || covers(1)) && !(throws && covers(1)) && !r.Failed) why = "an open that was refused did not make the read failed";
            if (why.Length > 0 && bad++ == 0)
                first = $"{name}, {(none ? "no hold" : $"held over calls {wa}-{wb}, a held look {(throws ? "throws" : "shows nothing")}")}: {why} (failed {r.Failed}, usable {Usable(r.Shape)})";
        }
        Check($"E1b every content x a hold over any run of the read's three calls ({n} runs): a clipboard something is on is never taken for an empty one while it is held, a refused open is a held clipboard, a hold over the whole read is failed, nobody holding is never failed",
              bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
    // E1c / E1d: Ctrl+V end to end in virtual time - the shipped read, the shipped retry, the shipped router
    async Task<(string Answer, int Reads)> CtrlVChecked(ClipboardShape content, int sys, int view, bool throws, long hold)
    {
        int reads = 0;
        (ClipboardShape Shape, bool Failed) Read()
        {
            reads++;
            var c = ScriptClip(content, throws, _ => vnow < hold);
            return CheckedRead(c.Look, c.Opens, sys, view);
        }
        var r0 = Read();
        var route = PasteRoute.ForAccelerator(false, false, r0.Shape, false, r0.Failed);
        var shape = r0.Shape;
        if (route == PasteAction.RetryRead)
        {
            var r = await ClipboardFlow.ReadWithRetryAsync(Read, VDelay);
            if (r.Failed) return ("busy", reads);
            shape = r.Value;
            route = PasteRoute.ForAccelerator(false, false, shape, false, false);
        }
        return (route.ToString(), reads);
    }
    {
        // the step 2 (e) control, as the run measured it: the Clear() leftovers, nobody holding
        VReset();
        var t = CtrlVChecked(cNone, 2, 0, true, 0);
        VRun();
        var (ans, reads) = t.GetAwaiter().GetResult();
        Check("E1c Ctrl+V on a clipboard a .NET app emptied with Clipboard.Clear() (only DataObject and Ole Private Data: the system lists 2 formats, the view none), nobody holding it, answers 'Nothing to paste.' AT ONCE: no retry, no wait, never the busy words (run 31 waited ~770 ms)",
              ans == PasteAction.NothingToPaste.ToString() && vnow == 0 && reads == 1, $"answer {ans}, {vnow} ms, {reads} reads");
    }
    {
        int n = 0, bad = 0, nothingWhileHeld = 0; string first = "";
        foreach (var (name, shape, sys, view) in e1contents)
        foreach (bool throws in new[] { false, true })
        for (long hold = 0; hold <= 2500; hold += 10)
        {
            VReset();
            var t = CtrlVChecked(shape, sys, view, throws, hold);
            VRun();
            var (ans, reads) = t.GetAwaiter().GetResult();
            long at = -1;
            foreach (long a in new long[] { 0, 40, 120, 280, 600 }) if (a >= hold) { at = a; break; }
            string want = at < 0 ? "busy"
                        : (Usable(shape) ? PasteRoute.ForAccelerator(false, false, shape, false, false) : PasteAction.NothingToPaste).ToString();
            long wantEnd = at < 0 ? 600 : at;
            n++;
            string why = ans != want ? $"said {ans}, want {want}"
                       : vnow != wantEnd ? $"ended at {vnow} ms, want {wantEnd}" : "";
            if (ans == PasteAction.NothingToPaste.ToString() && vnow < hold) { nothingWhileHeld++; why = why.Length > 0 ? why : "said Nothing to paste. while the clipboard was still held"; }
            if (why.Length > 0 && bad++ == 0) first = $"{name}, held {hold} ms, a held look {(throws ? "throws" : "shows nothing")}: {why}";
        }
        Check($"E1d Ctrl+V on every content, held for 0 to 2500 ms with a look that throws or shows nothing ({n} runs): a clipboard that is held is read again on 40, 80, 160, 320 ms and answers at the first try at or after the hold's end ('Nothing to paste.' only for a clipboard that opened and holds nothing usable), else the busy words at 600 ms - never 'Nothing to paste.' while it is held, never the busy words for one that is free",
              bad == 0 && nothingWhileHeld == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
    // ---- E1e: EVERY pattern of holds over the read's three calls (round 10, 59.68) -------------------
    // The round 9 review's mutant S1 (`return (second.Shape, false)`) compiled and passed because E1b's holds are
    // CONTIGUOUS runs of the calls, so the second look could only be held after a held open. Here every subset of
    // {look 1, open, look 2} is held, against an oracle written from the rule alone: a first look that threw is
    // held; a first look that found something usable is the read; otherwise a refused open is held, and a second
    // look that threw is held. NOT covered, and stated in ReadChecked's own doc: the clipboard is held at the first
    // look WITHOUT throwing (the view shows nothing), free at the open, and held again at the second look without
    // throwing - the answer is then an empty clipboard although the clipboard is busy (the runs counted below).
    {
        int n = 0, bad = 0, gap = 0; string first = "";
        foreach (var (name, shape, sys, view) in e1contents)
        foreach (bool throws in new[] { false, true })
        for (int mask = 0; mask < 8; mask++)
        {
            bool H(int k) => ((mask >> (k - 1)) & 1) != 0;
            var c = ScriptClip(shape, throws, call => H(call));
            var r = CheckedRead(c.Look, c.Opens, sys, view);
            bool wantFailed =
                H(1) && throws ? true
                : !H(1) && Usable(shape) ? false
                : H(2) ? true
                : H(3) && throws;
            bool isGap = H(1) && !throws && !H(2) && H(3) && Usable(shape);
            if (isGap) gap++;
            n++;
            if (r.Failed != wantFailed && bad++ == 0)
                first = $"{name}, holds {Convert.ToString(mask, 2).PadLeft(3, '0')} (look 1, open, look 2 = low bit first), a held look {(throws ? "throws" : "shows nothing")}: failed {r.Failed}, want {wantFailed}";
        }
        Check($"E1e every content x every subset of the three calls held, a held look throwing or showing nothing ({n} runs; {gap} are the stated gap): Failed exactly as the rule says - a first look that threw, a refused open, or a second look that threw is held; nothing else is",
              bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
}

// ---- E2: a failed shape read is never "empty" to Ctrl+V -------------------
{
    int n = 0, bad = 0, nothing = 0; string first = "";
    for (int bits = 0; bits < 64; bits++)
    foreach (bool box in new[] { false, true })
    foreach (bool caret in new[] { false, true })
    foreach (bool other in new[] { false, true })
    {
        var c = new ClipboardShape((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0);
        var got = PasteRoute.ForAccelerator(box, caret, c, other, readFailed: true);
        // a box and another text control own the paste before the clipboard is asked; otherwise: read it again
        var want = box ? PasteAction.LeaveToBox : other ? PasteAction.NotMine : PasteAction.RetryRead;
        n++;
        if (got == PasteAction.NothingToPaste) nothing++;
        if (got != want && bad++ == 0) first = $"box {box} caret {caret} other {other} clip {bits}: got {got}, want {want}";
    }
    Check($"E2 Ctrl+V with a clipboard that could not be read: a focused box keeps its own paste, another text control keeps its own, everything else is RetryRead - never NothingToPaste, never a paste route ({n} combinations)",
          bad == 0 && nothing == 0, bad == 0 ? $"{nothing} said Nothing to paste" : $"{bad} wrong; first {first}");
    bool same = true;
    for (int bits = 0; bits < 64; bits++)
    foreach (bool box in new[] { false, true })
    foreach (bool caret in new[] { false, true })
    foreach (bool other in new[] { false, true })
    {
        var c = new ClipboardShape((bits & 1) != 0, (bits & 2) != 0, (bits & 4) != 0, (bits & 8) != 0, (bits & 16) != 0, (bits & 32) != 0);
        same &= PasteRoute.ForAccelerator(box, caret, c, other, readFailed: false) == Accel(box, caret, c, other);
    }
    Check("E2b a clipboard that WAS read routes exactly as before round 8 (the whole of part A)", same);
}

// ---- E3: the write loop (PushAsync) ------------------------------------
{
    int n = 0, bad = 0; string first = "";
    for (int pat = 0; pat < 32; pat++)              // bit a set: the clipboard accepts the write at attempt a
    for (int change = -1; change < 5; change++)     // a newer copy takes the token at the START of attempt `change`
    {
        int asked = 0, tries = 0, waited = 0;
        Func<string?> current = () => (change >= 0 && asked++ >= change) ? "B" : "A";
        var got = ClipboardFlow.PushAsync("A", current, a => { tries++; return ((pat >> a) & 1) != 0; },
                                          ms => { waited += ms; return Task.CompletedTask; }).GetAwaiter().GetResult();
        // the oracle, from the rule alone
        PushOutcome want = PushOutcome.Failed; int wantTries = 0, wantWaited = 0;
        for (int a = 0; a < 5; a++)
        {
            if (change >= 0 && change <= a) { want = PushOutcome.Superseded; break; }
            wantTries++;
            if (((pat >> a) & 1) != 0) { want = PushOutcome.Landed; break; }
            if (a < 4) wantWaited += new[] { 40, 80, 160, 320 }[a];
        }
        n++;
        if ((got != want || tries != wantTries || waited != wantWaited) && bad++ == 0)
            first = $"pattern {Convert.ToString(pat, 2).PadLeft(5, '0')}, newer copy at {change}: {got} after {tries} tries and {waited} ms; want {want}, {wantTries}, {wantWaited}";
    }
    Check($"E3 a copy's write loop: Landed only when its own write succeeded with its token still current; Superseded the moment a newer copy owns the token (and nothing more is written); Failed after the last try - exactly 600 ms of waiting at most ({n} scripts)",
          bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    var held = ClipboardFlow.PushAsync("A", () => "A", _ => false, ms => Task.CompletedTask).GetAwaiter().GetResult();
    Check("E3b a clipboard that stays held for every try is Failed, not Landed and not Superseded", held == PushOutcome.Failed);
}

// ---- E4: a cut deletes only after its copy landed ----------------------------
{
    int bad = 0; string first = "";
    foreach (var outcome in new[] { PushOutcome.Landed, PushOutcome.Failed, PushOutcome.Superseded })
    foreach (bool stillCurrent in new[] { true, false })
    {
        var log = new List<string>();
        int strokes = 2, history = 0;
        var got = CutX(() => { log.Add("push"); return Task.FromResult(outcome); }, () => stillCurrent,
                       () => { log.Add("delete"); strokes--; history++; }).GetAwaiter().GetResult();
        bool deletes = outcome == PushOutcome.Landed && stillCurrent;
        var wantResult = deletes ? CutResult.Cut : outcome == PushOutcome.Failed ? CutResult.NotCut : CutResult.Superseded;
        bool ok = got == wantResult
               && strokes == (deletes ? 1 : 2) && history == (deletes ? 1 : 0)
               && log.SequenceEqual(deletes ? new[] { "push", "delete" } : new[] { "push" });
        if (!ok && bad++ == 0) first = $"push {outcome}, token current {stillCurrent}: result {got}, strokes {strokes}, history {history}, order {string.Join(",", log)}";
    }
    Check("E4 a cut: the copy is pushed FIRST and the selection is deleted only for a push that Landed with its token still current - not for a Failed push, not for a Superseded one, not for a landed copy a newer copy has since replaced; a deleted selection is exactly one history entry and a refused cut adds none",
          bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    int strokes2 = 2, history2 = 0; bool threw = false;
    try { CutX(() => throw new InvalidOperationException("the clipboard failed"), () => true, () => { strokes2--; history2++; }).GetAwaiter().GetResult(); }
    catch (InvalidOperationException) { threw = true; }
    Check("E4b a push that throws deletes nothing", threw && strokes2 == 2 && history2 == 0);
}

// ---- E5: run 30 step 6 e - the cut with another program holding the clipboard ---
{
    // CutAccel_Invoked, as MainWindow runs it: the copy takes a new token, then
    // CutAsync(push, token still current, delete). `again` is a second processing of the SAME key
    // press (run 30 saw "Cut." and "Not cut" for one Ctrl+X: two pushes were in flight).
    (int Strokes, int History, List<string> Status, string? OnClipboard, string? Token) RunCut(long holdUntil, long? again)
    {
        VReset();
        int strokes = 2, history = 0, seqTok = 0;
        bool selected = true;
        string? token = null, onClipboard = null;
        var status = new List<string>();
        async Task Invocation()
        {
            if (!selected) return;                                   // HasCanvasSelection
            token = "t" + (++seqTok);                                // Surface.CopySelection()
            string cutToken = token;
            var cut = await CutX(() => ClipboardFlow.PushAsync(cutToken, () => token,
                                     a => { if (vnow < holdUntil) return false; onClipboard = cutToken; return true; }, VDelay),
                                 () => cutToken == token,
                                 () => { strokes--; history++; selected = false; });
            if (cut == CutResult.Cut) status.Add("Cut.");
            else if (cut == CutResult.NotCut) status.Add("Not cut");
        }
        async Task Later() { await VDelay((int)again!.Value); await Invocation(); }
        var t1 = Invocation();
        var t2 = again != null ? Later() : Task.CompletedTask;
        VRun();
        Task.WaitAll(t1, t2);
        return (strokes, history, status, onClipboard, token);
    }
    var run30 = RunCut(2000, 10);
    Check("E5a run 30 step 6 e, replayed: the clipboard held for 2000 ms, one Ctrl+X processed twice 10 ms apart - the stroke STAYS (2 strokes, no history entry), the older push stands down silently and the newer one says 'Not cut' once; the old code said 'Cut.' and removed the stroke",
          run30.Strokes == 2 && run30.History == 0 && run30.Status.SequenceEqual(new[] { "Not cut" }), $"strokes {run30.Strokes}, history {run30.History}, status {string.Join(" / ", run30.Status)}");
    var single = RunCut(2000, null);
    Check("E5b one Ctrl+X, the clipboard held for 2000 ms: nothing deleted, 'Not cut' once", single.Strokes == 2 && single.History == 0 && single.Status.SequenceEqual(new[] { "Not cut" }));
    var brief = RunCut(300, null);
    Check("E5c one Ctrl+X, the clipboard held for 300 ms: the copy lands on the retry that follows the hold (the write is tried at 0, 40, 120, 280 and 600 ms), THEN the stroke goes - once, with the copy on the clipboard",
          brief.Strokes == 1 && brief.History == 1 && brief.Status.SequenceEqual(new[] { "Cut." }) && brief.OnClipboard == brief.Token, $"strokes {brief.Strokes}, history {brief.History}, status {string.Join(" / ", brief.Status)}");
    var free = RunCut(0, 10);
    Check("E5d a free clipboard and the key press processed twice: one cut, one history entry, 'Cut.' once (the second finds no selection)",
          free.Strokes == 1 && free.History == 1 && free.Status.SequenceEqual(new[] { "Cut." }) && free.OnClipboard == free.Token);
    int n = 0, bad = 0; string first = "";
    foreach (long hold in new long[] { 0, 30, 60, 100, 250, 300, 599, 600, 601, 700, 1200, 2000 })
    foreach (long? again in new long?[] { null, 1, 10, 45, 50, 200, 590 })
    {
        var r = RunCut(hold, again);
        n++;
        string why = "";
        int removed = 2 - r.Strokes;
        if (removed > 1) why = "more than one stroke removed";
        else if (r.History != removed) why = "history does not match the deletion";
        else if (removed == 1 && !(r.Status.SequenceEqual(new[] { "Cut." }) && r.OnClipboard != null && r.OnClipboard == r.Token)) why = "a stroke was removed but the clipboard does not hold the current copy, or the status is not a single 'Cut.'";
        else if (removed == 0 && r.Status.Contains("Cut.")) why = "'Cut.' said and nothing removed";
        else if (r.Status.Count > 1) why = "more than one status";
        else if (removed == 0 && !r.Status.SequenceEqual(new[] { "Not cut" }) && hold <= 600) why = "a clipboard that frees within the retry window did not cut";
        if (why.Length > 0 && bad++ == 0) first = $"hold {hold} ms, second processing {(again is { } a ? a + " ms" : "none")}: {why} (strokes {r.Strokes}, history {r.History}, status {string.Join(" / ", r.Status)})";
    }
    Check($"E5e every hold x every second processing ({n} runs): at most one stroke leaves the page, and only with its copy on the clipboard and a single 'Cut.'; a refused cut leaves the page and the history untouched and says 'Not cut' once; a clipboard that frees inside the retry window cuts",
          bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
}

// ---- E6: a busy clipboard retries the WHOLE read (shape and mark) -------------
// The paste flows below compose the shipped pieces the way MainWindow does:
//   Ctrl+V : one shape read before anything is awaited (PasteAccel_Invoked) -> ForAccelerator ->
//            RetryRead: ReadWithRetryAsync -> the same routes -> an image answer reads the mark
//            with ReadOwnAsync (ImageAnswerAsync).
//   menu   : ReadWithRetryAsync(shape) -> ForContextMenu -> the same image answer.
// The clipboard: reads of the shape and of the mark FAIL while the virtual clock is before
// their hold's end (held by another program: GetContent throws or the view lists nothing).
#if NEGATIVE_SHAPEEMPTY
Console.WriteLine("  NEGATIVE CONTROL SHAPEEMPTY: round 7 - a shape read that failed is swallowed as an EMPTY clipboard (no Failed flag)");
const bool shapeFlagsFailure = false;
#else
const bool shapeFlagsFailure = true;
#endif
#if NEGATIVE_NORETRYSHAPE
Console.WriteLine("  NEGATIVE CONTROL NORETRYSHAPE: a shape read that failed answers 'busy' at once, with no second try");
#endif
#if NEGATIVE_BUSYPICTURE
Console.WriteLine("  NEGATIVE CONTROL BUSYPICTURE: round 7 - a mark that stays unreadable is 'not ours', so Quill's own copy pastes as a picture");
#endif
{
    var own = new ClipboardShape(HasBitmap: true, HasText: false, HasCanvasClipboard: true, HasRtf: false, HasHtml: false, HasCanvasMark: true);
    var pic = new ClipboardShape(HasBitmap: true, HasText: false, HasCanvasClipboard: true);
    var text = new ClipboardShape(HasBitmap: false, HasText: true, HasCanvasClipboard: true);
    var none = new ClipboardShape(false, false, false);
    var e6shapes = new (string Name, ClipboardShape Shape, bool MarkOurs, string Free)[]
    {
        ("Quill's own fresh copy (picture + mark)", own, true, "ink"),
        ("another program's picture", pic, false, "picture"),
        ("text from another program", text, false, "newbox"),
        ("an empty clipboard", none, false, "nothing"),
    };
    // The reads, with the hold's end passed in (the shape's and the mark's).
    (ClipboardShape Shape, bool Failed) ShapeRead(ClipboardShape real, long shapeHold)
        => vnow < shapeHold ? (default(ClipboardShape), shapeFlagsFailure) : (real, false);
    CanvasCopyMark.MarkRead MarkRead(bool ours, long markHold)
        => vnow < markHold ? CanvasCopyMark.MarkRead.Busy : ours ? CanvasCopyMark.MarkRead.Ours : CanvasCopyMark.MarkRead.NoMark;

    async Task<string> ImageStep(bool sawMark, bool ours, long markHold)
    {
#if NEGATIVE_BUSYPICTURE
        var o = await ClipboardFlow.ReadOwnAsync(sawMark, () => Task.FromResult(MarkRead(ours, markHold)), VDelay);
        if (o == OwnCopy.Busy) o = OwnCopy.NotOurs;
        return PasteRoute.ForImage(o == OwnCopy.Ours, true) == PasteAction.CanvasClipboard ? "ink" : "picture";
#else
        var a = await ClipboardFlow.ImageAnswerAsync(sawMark, true, () => Task.FromResult(MarkRead(ours, markHold)), VDelay);
        return a switch { ClipboardFlow.ImageAnswer.CanvasInk => "ink", ClipboardFlow.ImageAnswer.Picture => "picture", _ => "busy" };
#endif
    }
    async Task<string> Dispatch(PasteAction route, ClipboardShape s, bool ours, long markHold) => route switch
    {
        PasteAction.CanvasImage => await ImageStep(s.HasCanvasMark, ours, markHold),
        PasteAction.NothingToPaste => "nothing",
        PasteAction.TextIntoNewBox => "newbox",
        PasteAction.NotMine => "nothing",         // the canvas menu says "Nothing to paste." for it
        var other => other.ToString(),
    };
    // Ctrl+V
    async Task<string> CtrlV(ClipboardShape real, bool ours, long shapeHold, long markHold)
    {
        var r0 = ShapeRead(real, shapeHold);                                   // PasteAccel_Invoked: before anything is awaited
        var route = PasteRoute.ForAccelerator(false, false, r0.Shape, false, r0.Failed);
        var shape = r0.Shape;
        if (route == PasteAction.RetryRead)
        {
#if NEGATIVE_NORETRYSHAPE
            return "busy";
#else
            var r = await ClipboardFlow.ReadWithRetryAsync(() => ShapeRead(real, shapeHold), VDelay);   // PasteAfterBusyClipboardAsync
            if (r.Failed) return "busy";
            shape = r.Value;
            route = PasteRoute.ForAccelerator(false, false, shape, false, false);
#endif
        }
        return await Dispatch(route, shape, ours, markHold);
    }
    // the canvas menu's Paste
    async Task<string> MenuPaste(ClipboardShape real, bool ours, long shapeHold, long markHold)
    {
        var r = await ClipboardFlow.ReadWithRetryAsync(() => ShapeRead(real, shapeHold), VDelay);
        if (r.Failed) return "busy";
        return await Dispatch(PasteRoute.ForContextMenu(false, r.Value), r.Value, ours, markHold);
    }
    (string Result, long Elapsed) Go(Func<Task<string>> flow)
    {
        VReset();
        var t = flow();
        VRun();
        return (t.GetAwaiter().GetResult(), vnow);
    }
    // the first of the retry schedule's reads (at 0, 40, 120, 280 and 600 ms) that is at or after the hold's end
    long FirstReadAtOrAfter(long hold)
    {
        foreach (long at in new long[] { 0, 40, 120, 280, 600 }) if (at >= hold) return at;
        return -1;
    }

    // E6a: the shape read fails while the clipboard is held, Ctrl+V and the menu, every hold from 0 to 2500 ms
    foreach (var (name, shape, ours, free) in e6shapes)
    {
        int n = 0, bad = 0; string first = "";
        foreach (bool menu in new[] { false, true })
        for (long hold = 0; hold <= 2500; hold += 10)
        {
            var (result, elapsed) = Go(() => menu ? MenuPaste(shape, ours, hold, 0) : CtrlV(shape, ours, hold, 0));
            long at = FirstReadAtOrAfter(hold);
            string want = at < 0 ? "busy" : free;
            long wantElapsed = at < 0 ? 600 : at;
            n++;
            // never "Nothing to paste." for a clipboard that is held, and never a picture of Quill's own copy
            string why = "";
            if (result != want) why = $"said {result}, want {want}";
            else if (elapsed != wantElapsed) why = $"took {elapsed} ms, want {wantElapsed}";
            else if (hold > 0 && result == "nothing" && name != "an empty clipboard") why = "Nothing to paste. for a held clipboard";
            else if (ours && result == "picture") why = "a picture of Quill's own copy";
            if (why.Length > 0 && bad++ == 0) first = $"{(menu ? "the menu's Paste" : "Ctrl+V")}, held {hold} ms: {why}";
        }
        Check($"E6a {name}: the clipboard held for 0 to 2500 ms, Ctrl+V and the canvas menu ({n} runs): the shape read is tried again on 40, 80, 160, 320 ms and the paste is {free} as soon as the clipboard is readable (at the first try at or after the hold's end, at most 600 ms), else 'busy' at 600 ms - never 'Nothing to paste.' for a held clipboard, never a picture of Quill's own copy",
              bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
    // E6b: the shape read is fine and the MARK read is the one that is held
    foreach (var (name, shape, ours, free) in e6shapes.Where(s => s.Shape.HasBitmap))
    {
        int n = 0, bad = 0; string first = "";
        foreach (bool menu in new[] { false, true })
        for (long hold = 0; hold <= 2500; hold += 10)
        {
            var (result, elapsed) = Go(() => menu ? MenuPaste(shape, ours, 0, hold) : CtrlV(shape, ours, 0, hold));
            long at = FirstReadAtOrAfter(hold);
            string want = at < 0 ? "busy" : free;
            n++;
            string why = result != want ? $"said {result}, want {want}"
                       : (ours && result == "picture") ? "a picture of Quill's own copy"
                       : elapsed > 600 ? $"took {elapsed} ms" : "";
            if (why.Length > 0 && bad++ == 0) first = $"{(menu ? "the menu's Paste" : "Ctrl+V")}, mark held {hold} ms: {why}";
        }
        Check($"E6b {name}, the mark held for 0 to 2500 ms ({n} runs): the mark read is tried again for up to 600 ms, then the answer is 'busy' - NEVER a picture of Quill's own copy (round 7 pasted one), and another program's picture is still a picture once the mark is readable",
              bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
    }
    // E6c: a clipboard that is not held costs no wait and routes as part A says
    {
        int bad = 0;
        foreach (var (name, shape, ours, free) in e6shapes)
        {
            var (a, ea) = Go(() => CtrlV(shape, ours, 0, 0));
            var (m, em) = Go(() => MenuPaste(shape, ours, 0, 0));
            if (a != free || m != free || ea != 0 || em != 0) bad++;
        }
        Check("E6c a clipboard nobody holds: no waiting at all (0 ms) and the same answers as before round 8", bad == 0, $"{bad} wrong");
    }
}

// ---- E7: the mark read over every script ------------------------------------
{
    var O = CanvasCopyMark.MarkRead.Ours; var S = CanvasCopyMark.MarkRead.Stale; var N = CanvasCopyMark.MarkRead.NoMark; var B = CanvasCopyMark.MarkRead.Busy;
    var all = new[] { O, S, N, B };
    int n = 0, bad = 0, busy = 0, maxWait = 0; string first = "";
    foreach (bool saw in new[] { false, true })
    for (int code = 0; code < 1024; code++)
    {
        var script = Enumerable.Range(0, 5).Select(i => all[(code >> (2 * i)) & 3]).ToArray();
        int reads = 0, waited = 0;
        var got = ClipboardFlow.ReadOwnAsync(saw, () => Task.FromResult(script[Math.Min(reads++, 4)]),
                                              ms => { waited += ms; return Task.CompletedTask; }).GetAwaiter().GetResult();
        // oracle: the first read that is Ours wins, the first Stale (or a NoMark the shape does not contradict) is final-not-ours,
        // everything else goes on; after the fifth read what is left is BUSY - never not-ours
        OwnCopy want = OwnCopy.Busy;
        for (int i = 0; i < 5; i++)
        {
            var r = script[i];
            if (r == O) { want = OwnCopy.Ours; break; }
            if (r == S || (r == N && !saw)) { want = OwnCopy.NotOurs; break; }
        }
        n++;
        if (got == OwnCopy.Busy) busy++;
        if (waited > maxWait) maxWait = waited;
        if (got != want && bad++ == 0) first = $"{string.Join(",", script)} saw={saw}: got {got}, want {want}";
    }
    Check($"E7 ReadOwnAsync over every script of five reads x the shape's answer ({n} runs): ours only for an Ours read, not-ours only for a read that was READ as another token (or a no-mark nothing contradicts), and a mark that stays unreadable is BUSY - never not-ours ({busy} runs ended busy); at most {maxWait} ms of waiting",
          bad == 0 && maxWait <= 600, bad == 0 ? $"waited {maxWait} ms" : $"{bad} wrong; first {first}");
    var one = ClipboardFlow.ImageAnswerAsync(true, true, () => Task.FromResult(O), ms => Task.CompletedTask).GetAwaiter().GetResult();
    var noMem = ClipboardFlow.ImageAnswerAsync(true, false, () => Task.FromResult(O), ms => Task.CompletedTask).GetAwaiter().GetResult();
    var stale = ClipboardFlow.ImageAnswerAsync(true, true, () => Task.FromResult(S), ms => Task.CompletedTask).GetAwaiter().GetResult();
    var held = ClipboardFlow.ImageAnswerAsync(true, true, () => Task.FromResult(B), ms => Task.CompletedTask).GetAwaiter().GetResult();
    var heldNoMem = ClipboardFlow.ImageAnswerAsync(true, false, () => Task.FromResult(B), ms => Task.CompletedTask).GetAwaiter().GetResult();
    Check("E7b the image answer: Quill's own current copy is ink (a picture if there is no canvas clipboard in memory), an older copy's mark is a picture, a mark that stays unreadable is BUSY whatever is in memory",
          one == ClipboardFlow.ImageAnswer.CanvasInk && noMem == ClipboardFlow.ImageAnswer.Picture && stale == ClipboardFlow.ImageAnswer.Picture
          && held == ClipboardFlow.ImageAnswer.Busy && heldNoMem == ClipboardFlow.ImageAnswer.Busy);
    // the first try of ReadWithRetryAsync runs before anything is awaited (no thread hop, no wait)
    int firstWaited = -1, firstTries = 0;
    var rr = ClipboardFlow.ReadWithRetryAsync(() => { firstTries++; return (1, false); }, ms => { firstWaited = ms; return Task.CompletedTask; }).GetAwaiter().GetResult();
    var rf = ClipboardFlow.ReadWithRetryAsync(() => (0, true), ms => Task.CompletedTask).GetAwaiter().GetResult();
    Check("E7c ReadWithRetryAsync: a readable clipboard is read once with no wait; a clipboard that stays unreadable is tried 5 times over 40+80+160+320 = 600 ms and comes back Failed",
          rr.Value == 1 && !rr.Failed && firstTries == 1 && firstWaited == -1 && rr.Tries == 1 && rr.WaitedMs == 0
          && rf.Failed && rf.Tries == 5 && rf.WaitedMs == 600);
}

// ---- E8: the open probe uses QUILL'S OWN WINDOW and closes only a clipboard it opened (round 10, 59.68) ----
// The round 9 recheck (run 32, measured without Quill) found that on Windows 10.0.26300 an OpenClipboard(NULL)
// is GRANTED while another process holds the clipboard with OpenClipboard(NULL), and the first holder loses it;
// every pairing with a window handle is refused (ERROR_ACCESS_DENIED). Round 9's probe was OpenClipboard(NULL) +
// CloseClipboard, so against a NULL holder (cliphold.ps1, and any program that holds it that way) it read FREE
// and its close ended the other program's session. The OS below is that measurement, as a model; the probe is
// the SHIPPED ClipboardFlow.ProbeOpens. The two holder kinds are the recheck's: "null" = cliphold.ps1,
// "window" = cliphwnd.ps1. What this cannot show is the OS itself - that is the screen's, with both holders.
var ownWin = (IntPtr)0x1234;
(Func<IntPtr> OpenWindow, Func<IntPtr, bool> Open, Func<bool> Close, Func<bool> HolderAlive, Func<int> Opens, Func<int> Closes, Func<int> OpensWith, Func<bool> OwnAlive)
    MakeOs(string holder, bool ownOpen)
{
    bool holderAlive = holder != "none", ownAlive = ownOpen, weOpened = false;
    int opens = 0, closes = 0;
    IntPtr openedWith = (IntPtr)(-1);
    IntPtr OpenWin() => ownOpen && ownAlive ? ownWin : IntPtr.Zero;
    bool Open(IntPtr w)
    {
        opens++;
        openedWith = w;
        if (holder == "none") { weOpened = true; return true; }             // nobody else has it (the same window may open again)
        if (holder == "null" && w == IntPtr.Zero) { holderAlive = false; weOpened = true; return true; }   // MEASURED: granted, and the holder loses it
        return false;                                                        // MEASURED: refused when a window handle is involved
    }
    bool Close()
    {
        closes++;
        if (weOpened) { weOpened = false; ownAlive = false; return true; }  // ends the session this caller opened
        holderAlive = false;                                                  // worst case: a close that was not this caller's ends whichever session is open
        ownAlive = false;
        return false;
    }
    return (OpenWin, Open, Close, () => holderAlive, () => opens, () => closes, () => (int)openedWith, () => ownAlive);
}
#if NEGATIVE_PROBENULL
Console.WriteLine("  NEGATIVE CONTROL PROBENULL: round 9 - the probe opens with NULL whoever holds the clipboard");
bool Probe(IntPtr w, Func<IntPtr> openWindow, Func<IntPtr, bool> open, Func<bool> close) { if (!open(IntPtr.Zero)) return false; close(); return true; }
#elif NEGATIVE_PROBECLOSEALL
Console.WriteLine("  NEGATIVE CONTROL PROBECLOSEALL: the probe closes the clipboard even when its open was refused");
bool Probe(IntPtr w, Func<IntPtr> openWindow, Func<IntPtr, bool> open, Func<bool> close) { bool ok = open(w); close(); return ok; }
#elif NEGATIVE_PROBEOWNCLOSE
Console.WriteLine("  NEGATIVE CONTROL PROBEOWNCLOSE: the probe does not ask whether the clipboard is already open by this window, so it opens again and closes a session it did not open");
bool Probe(IntPtr w, Func<IntPtr> openWindow, Func<IntPtr, bool> open, Func<bool> close) { if (!open(w)) return false; close(); return true; }
#else
bool Probe(IntPtr w, Func<IntPtr> openWindow, Func<IntPtr, bool> open, Func<bool> close) => ClipboardFlow.ProbeOpens(w, openWindow, open, close);
#endif
{
    int bad = 0; string first = "";
    foreach (var holder in new[] { "null", "window" })
    {
        var os = MakeOs(holder, false);
        bool opens = Probe(ownWin, os.OpenWindow, os.Open, os.Close);
        string why = opens ? "a held clipboard read as free"
                   : !os.HolderAlive() ? "the holder lost its clipboard"
                   : os.Closes() != 0 ? "closed a clipboard it did not open"
                   : os.OpensWith() == 0 ? "opened with NULL" : "";
        if (why.Length > 0 && bad++ == 0) first = $"a {holder} holder: {why}";
    }
    Check("E8a the probe against BOTH holder kinds (OpenClipboard(NULL) and OpenClipboard(window), the recheck's cliphold.ps1 and cliphwnd.ps1): the clipboard is reported HELD, the holder keeps its clipboard, the probe closes nothing, and it never opens with NULL",
          bad == 0, bad == 0 ? "" : first);
    var free = MakeOs("none", false);
    bool freeOpens = Probe(ownWin, free.OpenWindow, free.Open, free.Close);
    Check("E8b a clipboard nobody holds opens once, with Quill's window, and is closed once - nothing is left open",
          freeOpens && free.Opens() == 1 && free.OpensWith() == (int)ownWin && free.Closes() == 1 && !free.OwnAlive());
    var mine = MakeOs("none", true);
    bool mineOpens = Probe(ownWin, mine.OpenWindow, mine.Open, mine.Close);
    Check("E8c a clipboard already open by Quill's own window is not Quill's probe to close: reported open, not opened again, not closed, the session still alive",
          mineOpens && mine.Opens() == 0 && mine.Closes() == 0 && mine.OwnAlive());
    var nowin = MakeOs("none", false);
    bool nowinOpens = Probe(IntPtr.Zero, nowin.OpenWindow, nowin.Open, nowin.Close);
    Check("E8d a probe with no window to open with says 'opens' (it must not make every empty clipboard busy) and never opens with NULL: nothing opened, nothing closed",
          nowinOpens && nowin.Opens() == 0 && nowin.Closes() == 0);
    // end to end: the checked read over the SHIPPED ReadChecked with this probe, a clipboard that shows nothing
    // (the Clear() leftovers, or a clipboard held with a view that reads empty) - run 32's step 2 (e) and (e5)
    int bad2 = 0; string first2 = "";
    foreach (var holder in new[] { "none", "null", "window" })
    {
        var os = MakeOs(holder, false);
        var look = new Func<ClipboardLook>(() => new ClipboardLook(new ClipboardShape(false, false, true), false));
        var r = ClipboardFlow.ReadChecked(look, () => Probe(ownWin, os.OpenWindow, os.Open, os.Close));
        bool wantHeld = holder != "none";
        string why = r.Failed != wantHeld ? (wantHeld ? "a held and empty clipboard was called EMPTY ('Nothing to paste.' while held)" : "a free, empty clipboard was called held")
                   : wantHeld && !os.HolderAlive() ? "the probe took the holder's clipboard away" : "";
        if (why.Length > 0 && bad2++ == 0) first2 = $"{holder}: {why}";
    }
    Check("E8e Ctrl+V's checked read (ReadChecked with the probe) on a clipboard that shows nothing: with a NULL holder or a window holder it is HELD (the busy words, never 'Nothing to paste.') and the holder keeps its clipboard; with nobody holding it is empty ('Nothing to paste.' at once) - run 32 step 2 (e5)",
          bad2 == 0, bad2 == 0 ? "" : first2);
}

// ---- E9: a paste pressed while a copy is still being written waits for it (round 10, 59.68) ------
// The owner's ruling of 2026-10-19: a Ctrl+V pressed while a copy is still being written waits for that copy
// (bounded, about 500 ms) instead of reading the clipboard the copy is about to replace. The pieces are the
// SHIPPED PasteRoute.WaitsForCopy and ClipboardFlow.WaitForCopyAsync, composed the way MainWindow's
// PasteAccel_Invoked composes them; the copy's push is a task that lands at a virtual time and then makes the
// clipboard "new". What is NOT here: the glue (pinned in part D) and that a real push takes that long (the screen).
#if NEGATIVE_NOWAIT
Console.WriteLine("  NEGATIVE CONTROL NOWAIT: before round 10 - the paste reads the clipboard at once, whatever copy is being written");
#endif
#if NEGATIVE_WAITALWAYS
Console.WriteLine("  NEGATIVE CONTROL WAITALWAYS: the paste waits for a copy in flight even when a focused box or another text control owns it");
static bool Waits(bool inFlight, bool box, bool other) => inFlight;
#else
static bool Waits(bool inFlight, bool box, bool other) => PasteRoute.WaitsForCopy(inFlight, box, other);
#endif
{
    int bad = 0;
    foreach (bool inFlight in new[] { false, true })
    foreach (bool box in new[] { false, true })
    foreach (bool other in new[] { false, true })
        if (Waits(inFlight, box, other) != (inFlight && !box && !other)) bad++;
    Check("E9a a paste waits for a copy in flight ONLY when the window owns the paste: a focused canvas box and another text control (Settings, the calculator, the chat) keep their own paste, which the window must not claim to wait",
          bad == 0 && ClipboardFlow.CopyWaitMs == 500, $"{bad} wrong; bound {ClipboardFlow.CopyWaitMs} ms");

    // the flow: a copy started at 0 lands at `landsAt` (null: never); Ctrl+V is pressed at `pressedAt`
    (string Read, long ReadAt, bool InTime) PasteDuringCopy(long? landsAt, long pressedAt)
    {
        VReset();
        string clipboard = "old";
        async Task Land(long at) { await VDelay((int)at); clipboard = "new"; }
        Task copy = landsAt is { } lx ? Land(lx) : new TaskCompletionSource().Task;
        string read = "";
        long readAt = -1;
        bool inTime = true;
        async Task Press()
        {
            if (pressedAt > 0) await VDelay((int)pressedAt);
#if !NEGATIVE_NOWAIT
            if (PasteRoute.WaitsForCopy(!copy.IsCompleted, false, false))
                inTime = await ClipboardFlow.WaitForCopyAsync(copy, ClipboardFlow.CopyWaitMs, VDelay);
#endif
            read = clipboard; readAt = vnow;
        }
        var t = Press();
        VRun();
        t.GetAwaiter().GetResult();
        return (read, readAt, inTime);
    }
    int n = 0; bad = 0; string first = "";
    foreach (long pressed in new long[] { 0, 100, 300 })
    for (long lands = 0; lands <= 1500; lands += 25)
    {
        var (read, at, ok) = PasteDuringCopy(lands, pressed);
        // the copy has landed by the press: read at once, new. Otherwise it is waited for, at most 500 ms.
        bool landedByPress = lands <= pressed;
        bool inTime = lands <= pressed + 500;
        string wantRead = landedByPress || inTime ? "new" : "old";
        long wantAt = landedByPress ? pressed : inTime ? lands : pressed + 500;
        n++;
        if ((read != wantRead || at != wantAt || ok != (landedByPress || inTime)) && bad++ == 0)
            first = $"copy lands at {lands} ms, Ctrl+V at {pressed} ms: read '{read}' at {at} ms (in time {ok}), want '{wantRead}' at {wantAt} ms (in time {landedByPress || inTime})";
    }
    var (neverRead, neverAt, neverOk) = PasteDuringCopy(null, 50);
    Check($"E9b a copy that lands at 0 to 1500 ms (25 ms steps), Ctrl+V pressed at 0, 100 or 300 ms ({n} runs): the paste reads the NEW clipboard when the copy has landed by the press or lands within 500 ms of it (read the moment the copy lands), and goes ahead at press + 500 ms with whatever the clipboard holds when it does not; a copy that never lands is waited for 500 ms and no longer ('{neverRead}' at {neverAt} ms)",
          bad == 0 && neverRead == "old" && neverAt == 550 && !neverOk, bad == 0 ? $"never-landing copy: read {neverRead} at {neverAt} ms, in time {neverOk}" : $"{bad} wrong; first {first}");

    // nothing in flight: no timer at all (a plain paste costs no wait and no thread hop)
    VReset();
    bool nothing = ClipboardFlow.WaitForCopyAsync(null, 500, VDelay).GetAwaiter().GetResult();
    bool doneAlready = ClipboardFlow.WaitForCopyAsync(Task.CompletedTask, 500, VDelay).GetAwaiter().GetResult();
    bool faulted = ClipboardFlow.WaitForCopyAsync(Task.FromException(new InvalidOperationException("the push died")), 500, VDelay).GetAwaiter().GetResult();
    Check("E9c no copy in flight, a copy that has finished, or one that faulted: the paste does not wait (true at once, no timer started)",
          nothing && doneAlready && faulted && vtimers.Count == 0);
}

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
// Round 9 (59.65): the controls of the new pins edit the shipped CODE, squashed, by ONE anchor that must occur
// exactly once. An anchor that does not is a control that proves nothing: exit 2, never 1.
string Mut(string code, string old, string repl)
{
    string o = Squash(old);
    int at = code.IndexOf(o, StringComparison.Ordinal);
    if (at < 0 || code.IndexOf(o, at + 1, StringComparison.Ordinal) >= 0)
    {
        Console.WriteLine("  CONTROL ANCHOR NOT UNIQUE - this is NOT a check result: " + old);
        Environment.Exit(2);
    }
    return code.Substring(0, at) + Squash(repl) + code.Substring(at + o.Length);
}
#if NEGATIVE_CUTPINADD
Console.WriteLine("  NEGATIVE CONTROL CUTPINADD: Ctrl+X also calls the Delete key's handler when the copy did NOT land (the round 8 review's mutant R6, which passed every check)");
mw = Mut(mw, "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);\n        }\n        else args.Handled = false;",
            "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);\n            if (cut == CutResult.NotCut) DeleteAccel_Invoked(sender, args);\n        }\n        else args.Handled = false;");
#elif NEGATIVE_MENUCUTADD
Console.WriteLine("  NEGATIVE CONTROL MENUCUTADD: the canvas menu's Cut also calls the Delete key's handler when the copy did NOT land");
mw = Mut(mw, "else if (cut == CutResult.NotCut) ShowProblem(ClipboardBusyCut);\n                else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);\n            }\n        }\n    }",
            "else if (cut == CutResult.NotCut) { ShowProblem(ClipboardBusyCut); DeleteAccel_Invoked(null, null); }\n                else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);\n            }\n        }\n    }");
#elif NEGATIVE_PALETTEFAILED
Console.WriteLine("  NEGATIVE CONTROL PALETTEFAILED: the command palette's paste image forgets that the shape read failed (the round 8 review's mutant R5)");
mw = Mut(mw, "await PasteImageAsync(null, read.Failed || read.Shape.HasCanvasMark);", "await PasteImageAsync(null, read.Shape.HasCanvasMark);");
#elif NEGATIVE_PROBEIGNORED
Console.WriteLine("  NEGATIVE CONTROL PROBEIGNORED: ClipboardOpens never fails (the probe's answer is not returned), so a held clipboard is an empty one in the shipped glue");
mw = Mut(mw, "try { return ClipboardFlow.ProbeOpens(_clipboardOwner, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); }", "try { ClipboardFlow.ProbeOpens(_clipboardOwner, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); return true; }");
#elif NEGATIVE_PROBENOCLOSE
Console.WriteLine("  NEGATIVE CONTROL PROBENOCLOSE: ClipboardOpens opens the clipboard and never closes it (Quill would hold the clipboard for every other program)");
mw = Mut(mw, "OpenClipboard, CloseClipboard); }", "OpenClipboard, () => true); }");
#elif NEGATIVE_PROBEOWNERNULL
Console.WriteLine("  NEGATIVE CONTROL PROBEOWNERNULL (round 10): ClipboardOpens opens with NULL again - round 9's probe, which a NULL holder cannot refuse");
mw = Mut(mw, "ClipboardFlow.ProbeOpens(_clipboardOwner, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); }\n        catch { return true; }", "ClipboardFlow.ProbeOpens(IntPtr.Zero, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); }\n        catch { return true; }");
#elif NEGATIVE_OWNERUNSET
Console.WriteLine("  NEGATIVE CONTROL OWNERUNSET (round 10): the constructor never reads the window handle, so the probe has no window and says 'opens' for every clipboard");
mw = Mut(mw, "try { _clipboardOwner = WinRT.Interop.WindowNative.GetWindowHandle(this); } catch { }", "");
#elif NEGATIVE_CUTROUTEKEY
Console.WriteLine("  NEGATIVE CONTROL CUTROUTEKEY (round 10): the Ctrl+X command entry runs the Delete key's handler - the round 9 review's mutant S3, which compiled and passed every check");
mw = Mut(mw, "(\"Cut\", \"Cut\", CutAccel_Invoked),", "(\"Cut\", \"Cut\", DeleteAccel_Invoked),");
#elif NEGATIVE_CUTROUTEMENU
Console.WriteLine("  NEGATIVE CONTROL CUTROUTEMENU (round 10): the canvas menu's Cut item runs the Delete key's handler - the round 9 review's mutant S4");
mw = Mut(mw, "cut.Click += (_, _) => ContextCut();", "cut.Click += (_, _) => DeleteAccel_Invoked(null!, null!);");
#elif NEGATIVE_CUTCURRENT
Console.WriteLine("  NEGATIVE CONTROL CUTCURRENT (round 10): Ctrl+X hands CutAsync the Delete key's method again - it deletes whatever is selected when the copy lands (up to ~600 ms later), not what it copied");
mw = Mut(mw, "() => Surface.DeleteCutTarget(cutTarget));\n            if (cut == CutResult.Cut) ShowStatus(\"Cut.\");", "Surface.DeleteSelection);\n            if (cut == CutResult.Cut) ShowStatus(\"Cut.\");");
#elif NEGATIVE_CUTMENUCURRENT
Console.WriteLine("  NEGATIVE CONTROL CUTMENUCURRENT (round 10): the canvas menu's Cut deletes the CURRENT selection when its copy lands");
mw = Mut(mw, "() => Surface.DeleteCutTarget(cutTarget));\n                if (cut == CutResult.Cut) ShowStatus(\"Cut —", "Surface.DeleteSelection);\n                if (cut == CutResult.Cut) ShowStatus(\"Cut —");
#elif NEGATIVE_PASTENOWAIT
Console.WriteLine("  NEGATIVE CONTROL PASTENOWAIT (round 10): Ctrl+V's accelerator does not wait for a copy still being written");
mw = Mut(mw, "if (PasteRoute.WaitsForCopy(CopyIsLanding, TextBoxFocused, OtherTextInputFocused)) { args.Handled = true; _ = PasteAfterCopyAsync(); return; }", "");
#elif NEGATIVE_MENUNOWAIT
Console.WriteLine("  NEGATIVE CONTROL MENUNOWAIT (round 10): the canvas menu's Paste does not wait for a copy still being written");
mw = Mut(mw, "if (CopyIsLanding) await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);\n        var box = ReclaimMenuBox(opened);", "var box = ReclaimMenuBox(opened);");
#elif NEGATIVE_NOTRACK
Console.WriteLine("  NEGATIVE CONTROL NOTRACK (round 10): a copy's push is not remembered as the copy in flight, so no paste ever has anything to wait for");
mw = Mut(mw, "_copyInFlight = push;", "");
#elif NEGATIVE_SEEDUNWIRED
Console.WriteLine("  NEGATIVE CONTROL SEEDUNWIRED (round 10): SeedPens seeds nothing itself - the pin on the seeding call");
mw = Mut(mw, "PenSeeding.Seed(_library);", "");
#elif NEGATIVE_CUTLANDRECAPTURE
Console.WriteLine("  NEGATIVE CONTROL CUTLANDRECAPTURE (round 11): the review's mutant X1 - one added line in DeleteCutTarget re-captures the live selection at landing");
ink = Mut(ink, "if (plan == null) return false;\n        if (TableOps.ShouldDisarmBeforeUndoRedo(plan.Action) && !FlushAndDisarmTexts()) { LastCutStoppedByFlush = true; return false; }\n        PushAction(plan.Action, _page);", "if (plan == null) return false;\n        plan = CutTarget.Capture(_selected, _selShapes, _selTexts, _activeShape).Plan(_page) ?? plan;\n        if (TableOps.ShouldDisarmBeforeUndoRedo(plan.Action) && !FlushAndDisarmTexts()) { LastCutStoppedByFlush = true; return false; }\n        PushAction(plan.Action, _page);");
#elif NEGATIVE_COPYSKIP
Console.WriteLine("  NEGATIVE CONTROL COPYSKIP (round 11): the review's mutant X9 - CopySelection leaves the first stroke out of the canvas copy");
ink = Mut(ink, "_clipStrokes = held.Strokes;", "_clipStrokes = held.Strokes?.Skip(1).ToList();");
#elif NEGATIVE_CAPTURELIVE
Console.WriteLine("  NEGATIVE CONTROL CAPTURELIVE (round 11): the cut's capture reads the live selection again (round 10's) instead of the subject the copy cloned");
ink = Mut(ink, "public CutTarget CaptureCutTarget() => CutTarget.Capture(_lastCopied);", "public CutTarget CaptureCutTarget() => CutTarget.Capture(_selected, _selShapes, _selTexts, _activeShape);");
#elif NEGATIVE_COPYLIVE
Console.WriteLine("  NEGATIVE CONTROL COPYLIVE (round 11): CopySelection decides by itself, a second time, from the live selection, so the copy and the cut can take different subjects");
ink = Mut(ink, "_lastCopied = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);\n        var held = _lastCopied.Copy(_page?.Texts);", "_lastCopied = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);\n        var held = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape).Copy(_page?.Texts);");
#elif NEGATIVE_PICTUREACTIVE
Console.WriteLine("  NEGATIVE CONTROL PICTUREACTIVE (round 11): the picture of the copy draws the active shape first again (round 10), so a table active with its row selected pastes as the whole table");
ink = Mut(ink, "if (subject.Active != null)\n            {\n                DrawShape(ds, subject.Active);", "if (_activeShape != null)\n            {\n                DrawShape(ds, _activeShape);");
#elif NEGATIVE_LOADSWEEP
Console.WriteLine("  NEGATIVE CONTROL LOADSWEEP (round 11): a page load removes the leftover boxes again (round 10's removal, written as one statement in LoadPage)");
ink = Mut(ink, "UndoManager.Clear();\n        ClearSelection();\n        _activeShape = null;", "UndoManager.Clear();\n        ClearSelection();\n        _activeShape = null;\n        page.Texts.RemoveAll(new HashSet<TextElement>(LeftoverBoxes.Find(page.Texts)).Contains);");
#elif NEGATIVE_SWEEPAFTERINIT
Console.WriteLine("  NEGATIVE CONTROL SWEEPAFTERINIT (round 11): the sweep runs after the op-log shadow is primed, so every removal is announced to the other PCs as a delete");
mw = Mut(mw, "bool swept = RunEmptyBoxSweep();\n        SyncLog.Initialize(_library);", "SyncLog.Initialize(_library);\n        bool swept = RunEmptyBoxSweep();");
#elif NEGATIVE_SWEEPNOSAVE
Console.WriteLine("  NEGATIVE CONTROL SWEEPNOSAVE (round 11): the record is set in memory but the library is not saved at once");
mw = Mut(mw, "if (swept) LibraryStore.Save(_library);", "");
#elif NEGATIVE_SWEEPONMERGE
Console.WriteLine("  NEGATIVE CONTROL SWEEPONMERGE (round 11): the window runs the sweep again whenever a sync merge reloads the current page");
mw = Mut(mw, "flushOk = TryFlushSurfaceTexts(\"foreign merge\", releasing: true, notify: false);\n                Surface.LoadPage(_curPage);", "flushOk = TryFlushSurfaceTexts(\"foreign merge\", releasing: true, notify: false);\n                Surface.LoadPage(_curPage);\n                RunEmptyBoxSweep();");
#elif NEGATIVE_SWEEPCRASHLOG
Console.WriteLine("  NEGATIVE CONTROL SWEEPCRASHLOG (round 11): the sweep's removals are logged into crash.log (they are not a fault)");
mw = Mut(mw, "System.IO.Path.Combine(LibraryStore.Dir, \"removed-empty-boxes.log\")", "System.IO.Path.Combine(LibraryStore.Dir, \"crash.log\")");
#elif NEGATIVE_CUTSAYSCUT
Console.WriteLine("  NEGATIVE CONTROL CUTSAYSCUT (round 11): a cut that removed nothing still says 'Cut.' (round 10's status)");
mw = Mut(mw, "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);\n        }\n        else args.Handled = false;", "else if (cut == CutResult.NothingRemoved) ShowStatus(\"Cut.\");\n        }\n        else args.Handled = false;");
#endif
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

Pin("(round 8) Ctrl+V's accelerator reads the shape ONCE, told apart from an empty clipboard (ReadClipboardShapeChecked), and hands it to RunAcceleratorPaste - Handled is whatever that answers",
    mw, "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "var read = ReadClipboardShapeChecked();",
    "args.Handled = RunAcceleratorPaste(read.Shape, read.Failed);");
Pin("(round 10, 59.68) a Ctrl+V the window owns, pressed while a copy is still being written, claims the key press and waits for the copy (PasteAfterCopyAsync) BEFORE the clipboard is read; a box or another text control keeps its own paste (WaitsForCopy says no)",
    mw, "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "if (PasteRoute.WaitsForCopy(CopyIsLanding, TextBoxFocused, OtherTextInputFocused))",
    "args.Handled = true;", "_ = PasteAfterCopyAsync();", "return;",
    "var read = ReadClipboardShapeChecked();",
    "args.Handled = RunAcceleratorPaste(read.Shape, read.Failed);");
Pin("(round 10, 59.68) the wait for a copy: one waiter at a time (a second Ctrl+V meanwhile is swallowed), the copy awaited for at most CopyWaitMs, the clipboard read AFTER it, the guard released before the routing (which sets its own if it must retry), then the same routes as Ctrl+V",
    mw, "private async Task PasteAfterCopyAsync()",
    "if (_pasteRetrying) return;", "_pasteRetrying = true;",
    "await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);",
    "read = ReadClipboardShapeChecked();",
    "finally { _pasteRetrying = false; }",
    "RunAcceleratorPaste(read.Shape, read.Failed);");
Pin("(round 10, 59.68) every canvas copy and cut writes through ONE wrapper that remembers its push as the copy in flight; the push itself is WriteSelectionToClipboardAsync",
    mw, "private Task<PushOutcome> PushSelectionToClipboardAsync()",
    "var push = WriteSelectionToClipboardAsync();", "_copyInFlight = push;", "return push;");
Check("D (round 10, 59.68) the copy in flight is assigned in one place, read by 'CopyIsLanding' alone, and WriteSelectionToClipboardAsync is called by the wrapper alone; Ctrl+C, Ctrl+X and the menu's Copy and Cut push through the wrapper (4 calls and its signature)",
      Count(mw, "_copyInFlight=") == 1 && Count(mw, "WriteSelectionToClipboardAsync(") == 2 && Count(mw, "PushSelectionToClipboardAsync") == 5
      && Count(mw, "private bool CopyIsLanding=>_copyInFlight is{IsCompleted:false};") == 1,
      $"in-flight assignments {Count(mw, "_copyInFlight=")}, Write calls {Count(mw, "WriteSelectionToClipboardAsync(")}, wrapper mentions {Count(mw, "PushSelectionToClipboardAsync")}");
Pin("(round 8, 59.58) the window's Ctrl+V decides with ForAccelerator (told whether the read FAILED): RetryRead reads again and owns the key press, the routes paste, 'Nothing to paste.' only for a clipboard that was read, LeaveToBox and NotMine are not handled",
    mw, "private bool RunAcceleratorPaste(ClipboardShape clip, bool readFailed)",
    "switch (PasteRoute.ForAccelerator(TextBoxFocused, Surface.HasPendingText, clip, OtherTextInputFocused, readFailed))",
    "case PasteAction.RetryRead: _ = PasteAfterBusyClipboardAsync(); return true;",
    "case PasteAction.CanvasImage: _ = PasteImageAsync(null, clip.HasCanvasMark); return true;",
    "case PasteAction.TextIntoBox: _ = PasteTextIntoBoxAsync(null, clip, plain: false); return true;",
    "case PasteAction.TextIntoNewBox: _ = PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(null, Surface.PointerWorld, Surface.ViewCentreWorld)); return true;",
    "case PasteAction.NothingToPaste: ShowStatus(\"Nothing to paste.\"); return true;",
    "default: return false;");
Pin("(round 8, 59.58) a clipboard that could not be read is read AGAIN whole, on the shipped backoff, and only a clipboard still unreadable says it is held; a second Ctrl+V meanwhile is swallowed",
    mw, "private async Task PasteAfterBusyClipboardAsync()",
    "if (_pasteRetrying) return;", "_pasteRetrying = true;",
    "var read = await ClipboardFlow.ReadWithRetryAsync(ReadClipboardShapeChecked, Task.Delay);",
    "if (read.Failed) { ShowProblem(ClipboardBusyPaste); return; }",
    "RunAcceleratorPaste(read.Value, false);",
    "finally { _pasteRetrying = false; }");
Check("D (round 8, 59.58) the busy words are 'Another program is holding the clipboard - try again.' and Ctrl+V's 'Nothing to paste.' is said in exactly one place",
      Count(mw, "private const string ClipboardBusyPaste = \"Another program is holding the clipboard - try again.\";") == 1
      && Count(mw, "ShowStatus(\"Nothing to paste.\");") == 2 && CountIn(mw, "private bool RunAcceleratorPaste(ClipboardShape clip, bool readFailed)", "ShowStatus(\"Nothing to paste.\");") == 1);
Pin("(round 4, 59.35; round 6 adds the catch, the round 5 review's mutant N2) the other-control guard asks the focused element whether it is a text control, and a focus query that throws answers FALSE - never 'a text control has it', which would drop every canvas Ctrl+V",
    mw, "private bool OtherTextInputFocused",
    "FocusManager.GetFocusedElement(RootGrid.XamlRoot) is TextBox or PasswordBox or RichEditBox or AutoSuggestBox",
    "catch { return false; }");
// Round 6 (59.46): the premise of the RETIRED ruling "the menu's Paste goes into a
// pending caret" is that no right-click reaches the menu with a caret still
// pending: the press that opens the menu dismisses it first (run 29 steps 18
// and E4). Pinned, so that a change to the press handler that kept the caret
// alive across a right-click is noticed - the menu's Paste would then meet a
// caret again, which the router (ForContextMenu has no caret input) ignores.
Pin("(round 6, 59.46) every press, a right-click included, dismisses a pending Text caret before anything else is decided",
    ink, "private void OnPointerPressed(object sender, PointerRoutedEventArgs e)",
    "if (_page == null || _replaying) return;", "CancelPendingText();", "props.IsRightButtonPressed");
// Round 6 (the round 5 review's N12): Ctrl+V at a pending caret is routed BEFORE
// any focus question is asked of a text control, because the caret takes the
// keyboard focus itself - SetPendingText focuses the surface, which takes it off
// any Settings, search or chat field. Without that Focus call the guard would
// read the stale field and Ctrl+V would answer NotMine at the caret.
Pin("(round 6, 59.46) a pending Text caret takes the keyboard focus itself, off any text control - the coupling Ctrl+V at a caret relies on",
    ink, "private void SetPendingText(Vector2 worldPos)",
    "_pendingTextPos = worldPos;", "IsTabStop = true;", "Focus(FocusState.Programmatic);");
Pin("(round 4, 59.35) a new box from pasted text is the Text tool's box: SpawnTextBoxAt drops a caret and calls the same SpawnTextBox",
    ink, "public RichEditBox? SpawnTextBoxAt(Vector2 world)",
    "if (_page == null) return null;", "CancelPendingText();", "return SpawnTextBox(world, null);");
Check("D (round 4, 59.35) the pointer's place is the surface's hover, and the view centre is the middle of the canvas",
      Count(ink, "public Vector2? PointerWorld => _hover;") == 1
      && Count(ink, "public Vector2 ViewCentreWorld => ToWorld(new Vector2((float)ActualWidth / 2, (float)ActualHeight / 2));") == 1);
Absent("Ctrl+V's accelerator inserts no text itself",
    mw, "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "Selection.", "SetText(", "TypeText(");
Absent("(round 8) the window's Ctrl+V decision inserts no text itself",
    mw, "private bool RunAcceleratorPaste(ClipboardShape clip, bool readFailed)",
    "Selection.", "SetText(", "TypeText(");
Pin("Ctrl+Shift+V's accelerator claims the key press, decides with ForPlainAccelerator, and swallows a repeat",
    mw, "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "bool fresh = TextBoxFocused && _pasteOnce.TryClaim(Environment.TickCount64);",
    "switch (PasteRoute.ForPlainAccelerator(TextBoxFocused, clip, fresh))",
    "case PasteAction.TextIntoBox: args.Handled = true; _ = PasteTextIntoBoxAsync(box, clip, plain: true); return;",
    "case PasteAction.Swallow: args.Handled = true; return;");
Absent("Ctrl+Shift+V's accelerator types nothing itself (round 1 did: 'yy')",
    mw, "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "TypeText(", "Selection.", "PastePlainText(");
const string menuPlainSig = "private void PastePlainText(MenuBox? opened)";
Pin("the canvas menu's Paste as plain text goes through the one inserter, into the box focused when the menu OPENED (59.19)",
    mw, menuPlainSig,
    "var box = ReclaimMenuBox(opened);",
    "PasteRoute.ForContextMenuPlain(box != null, clip) == PasteAction.TextIntoBox",
    "_ = PasteTextIntoBoxAsync(box, clip, plain: true);");
Absent("the canvas menu's Paste as plain text types nothing itself and never asks the focus at click time",
    mw, menuPlainSig, "TypeText(", "Selection.", "FocusState", "ActiveTextBox");
Pin("(A5) the menu remembers the focused box and its selection as it OPENS, and hands it to both paste items",
    mw, "private void ShowCanvasContextMenu(Point pos)",
    "MenuBox? opened = null;",
    "if (box != null && box.FocusState != FocusState.Unfocused)",
    "opened = new MenuBox(box, s.StartPosition, s.EndPosition);",
    "paste.Click += (_, _) => ContextPaste(world, opened);",
    "if (opened != null)",
    "pastePlain.Click += (_, _) => PastePlainText(opened);",
    "menu.ShowAt(Surface, new FlyoutShowOptions { Position = pos });");
Pin("(A5) the remembered box is used only while it is on the page, and gets the focus and its selection back",
    mw, "private RichEditBox? ReclaimMenuBox(MenuBox? opened)",
    "if (!PasteRoute.MenuBoxFocused(opened != null, opened != null && Surface.IsLiveTextBox(opened.Box))) return null;",
    "box.Focus(FocusState.Programmatic);",
    "box.Document.Selection.SetRange(opened.Start, opened.End);",
    "return box;");
Pin("the box's Paste event reads the plain chord, claims the key press, and decides with ForBoxPasteEvent",
    mw, "private void OnTextBoxPaste(RichEditBox box, TextControlPasteEventArgs e)",
    "var clip = ReadClipboardShape();",
    "bool plain = PlainPasteChordHeld();",
    "bool fresh = _pasteOnce.TryClaim(Environment.TickCount64);",
    "switch (PasteRoute.ForBoxPasteEvent(clip, fresh, plain))",
    "case PasteAction.CanvasImage: e.Handled = true; _ = PasteImageAsync(null, clip.HasCanvasMark); return;",
    "case PasteAction.TextIntoBox: e.Handled = true; _ = PasteTextIntoBoxAsync(box, clip, plain); return;",
    "case PasteAction.Swallow: e.Handled = true; return;");
Pin("the plain chord is read from the PastePlain binding, with Ctrl, Shift and Alt each read",
    mw, "private bool PlainPasteChordHeld()",
    "if (Down(VKey.Control)) mods |= VMod.Control;",
    "if (Down(VKey.Shift)) mods |= VMod.Shift;",
    "if (Down(VKey.Menu)) mods |= VMod.Menu;",
    "foreach (var b in EffectiveBinds(KeyPresetId(_library.KeyPreset)))",
    "if (b.Id == \"PastePlain\" && PasteRoute.ChordHeld(Down(b.Key), (int)b.Mods, (int)mods)) return true;");
Pin("the clipboard shape reads a bitmap, text, RTF and HTML and Quill's mark, and carries them all; (round 9, 59.64) a look that THREW comes back as such",
    mw, "private static ClipboardLook LookAtClipboard()",
    "hasBitmap = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);",
    "hasText = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text);",
    "hasRtf = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Rtf);",
    "hasHtml = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html);",
    "hasMark = content.Contains(CanvasCopyMark.Format);",
    "catch { threw = true; }",
    "return new ClipboardLook(new ClipboardShape(hasBitmap, hasText, InkSurface.HasCanvasClipboard, hasRtf, hasHtml, hasMark), threw);");
Pin("(round 10, 59.68; round 9, 59.64) whether the clipboard OPENS is asked of the system through ClipboardFlow.ProbeOpens with QUILL'S OWN WINDOW (never NULL: an OpenClipboard(NULL) is granted against a NULL holder and its close ends the holder's session), GetOpenClipboardWindow, OpenClipboard and CloseClipboard; a probe that cannot run says 'opens' (it must not make every empty clipboard busy)",
    mw, "private static bool ClipboardOpens()",
    "try { return ClipboardFlow.ProbeOpens(_clipboardOwner, GetOpenClipboardWindow, OpenClipboard, CloseClipboard); }",
    "catch { return true; }");
Pin("(round 10, 59.68) the constructor reads Quill's window handle for the probe, once, before anything else is built",
    mw, "public MainWindow()",
    "InitializeComponent();", "Title = \"Quill\";",
    "try { _clipboardOwner = WinRT.Interop.WindowNative.GetWindowHandle(this); } catch { }");
Check("D (round 10, 59.68) the window handle is assigned in one place (the constructor), the probe never opens with NULL, OpenClipboard and CloseClipboard are declared once and never called by name in Quill's glue (only handed to ProbeOpens), and ClipboardOpens names no zero handle",
      Count(mw, "_clipboardOwner=") == 1 && Count(mw, "OpenClipboard(IntPtr.Zero)") == 0 && CountIn(mw, "private static bool ClipboardOpens()", "IntPtr.Zero") == 0
      && Count(mw, "ProbeOpens(") == 1 && Count(mw, "OpenClipboard(") == 1 && Count(mw, "CloseClipboard(") == 1 && Count(mw, "GetOpenClipboardWindow") == 2,
      $"owner assigned {Count(mw, "_clipboardOwner=")}, NULL opens {Count(mw, "OpenClipboard(IntPtr.Zero)")}, ProbeOpens calls {Count(mw, "ProbeOpens(")}, OpenClipboard( {Count(mw, "OpenClipboard(")}, CloseClipboard( {Count(mw, "CloseClipboard(")}");
Pin("(round 9, 59.64) the checked read is ClipboardFlow.ReadChecked over the look and the open probe - held is what FAILED (a look that threw, a clipboard with nothing usable that will not open), not a count of formats",
    mw, "private static (ClipboardShape Shape, bool Failed) ReadClipboardShapeChecked()",
    "=> ClipboardFlow.ReadChecked(LookAtClipboard, ClipboardOpens);");
Check("D (round 9, 59.64) no count of the system's formats decides held against empty any more: CountClipboardFormats and AvailableFormats are gone",
      Count(mw, "CountClipboardFormats") == 0 && Count(mw, "AvailableFormats") == 0,
      $"{Count(mw, "CountClipboardFormats")} CountClipboardFormats, {Count(mw, "AvailableFormats")} AvailableFormats");
Pin("(round 8) the box's, the plain accelerator's and the plain menu's reads keep the old single read (ReadClipboardShape is the checked read's shape)",
    mw, "private static ClipboardShape ReadClipboardShape()", "=> ReadClipboardShapeChecked().Shape;");
Pin("the one inserter (59.19): the text and the RTF read, then ForText and ONE BoxPaste.Insert",
    mw, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)",
    "text = await content.GetTextAsync();",
    "rtf = await content.GetRtfAsync();",
    "target = newBoxAt is { } at ? Surface.SpawnTextBoxAt(at) : Surface.HasPendingText ? Surface.MaterializePendingText() : null;",
    "madeHere = true;",
    "await Surface.WhenBoxLoadedAsync(target);",
    "var done = BoxPaste.Insert(target.Document, PasteRoute.ForText(text, clip, plain), text, rtf, _library.DefaultFont, _library.DefaultFontSize);",
    "if (madeHere && done != BoxPasteOutcome.Nothing) Surface.NotePastedNewBox(target);",
    "else if (done == BoxPasteOutcome.Nothing) ShowProblem(\"Could not paste that text.\");");
Pin("paste-text failure lines use ShowProblem, not ShowStatus (both null-text new-box abort and BoxPasteOutcome.Nothing)",
    mw, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)",
    "if (newBoxAt != null) ShowProblem(\"Could not paste that text.\");",
    "else if (done == BoxPasteOutcome.Nothing) ShowProblem(\"Could not paste that text.\");");
Check("paste/copy/cut failure status lines use ShowProblem (2 each = 6) and never ShowStatus",
      Count(mw, "ShowProblem(\"Could not paste that text.\");") == 2
      && Count(mw, "ShowProblem(ClipboardBusyCopy);") == 2
      && Count(mw, "ShowProblem(ClipboardBusyCut);") == 2
      && Count(mw, "ShowStatus(\"Could not paste that text.\");") == 0
      && Count(mw, "ShowStatus(ClipboardBusyCopy);") == 0
      && Count(mw, "ShowStatus(ClipboardBusyCut);") == 0,
      $"CouldNotPaste={Count(mw, "ShowProblem(\"Could not paste that text.\");")}/{Count(mw, "ShowStatus(\"Could not paste that text.\");")}, "
      + $"Copy={Count(mw, "ShowProblem(ClipboardBusyCopy);")}/{Count(mw, "ShowStatus(ClipboardBusyCopy);")}, "
      + $"Cut={Count(mw, "ShowProblem(ClipboardBusyCut);")}/{Count(mw, "ShowStatus(ClipboardBusyCut);")}");
// Round 6 (59.42, run 29 step 16): a box a paste just made has not been through
// its template; the text goes in after its Loaded, as an existing box's does.
// ORDER is the pin: the wait is between making the box and inserting.
#if NEGATIVE_NEWBOXEARLY
// Round 5's member, restated: the box is made and the text inserted at once.
Console.WriteLine("  NEGATIVE CONTROL NEWBOXEARLY: a new box is pasted into before it has loaded (round 5's order)");
var insForOrder = Code("private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null) { "
    + "target = newBoxAt is { } at ? Surface.SpawnTextBoxAt(at) : null; madeHere = true; "
    + "var done = BoxPaste.Insert(target.Document, PasteRoute.ForText(text, clip, plain), text, rtf, _library.DefaultFont, _library.DefaultFontSize); "
    + "if (madeHere && done != BoxPasteOutcome.Nothing) Surface.NotePastedNewBox(target); }");
#else
var insForOrder = mw;
#endif
Pin("(round 6, 59.42) a new box is made, then WAITED FOR until it has loaded, then pasted into, then remembered as the box this paste made",
    insForOrder, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)",
    "SpawnTextBoxAt(at)", "madeHere = true;", "await Surface.WhenBoxLoadedAsync(target);", "BoxPaste.Insert(", "Surface.NotePastedNewBox(target);");
Pin("(round 6, 59.42) WhenBoxLoadedAsync returns for a box that has loaded, waits for Loaded (never longer than BoxLoadWaitMs), then one idle tick",
    ink, "public async Task WhenBoxLoadedAsync(RichEditBox box)",
    "if (box.IsLoaded) return;", "box.Loaded += h;", "await Task.WhenAny(loaded.Task, Task.Delay(BoxLoadWaitMs));",
    "DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () => settled.TrySetResult());");
Pin("(round 6, 59.42) the box's own TextChanged asks, for the box a paste made only, whether its undo emptied it",
    ink, "private void BuildTextUi(TextElement t)",
    "if (_pasteBorn is { } pb && ReferenceEquals(pb.Box, box))",
    "if (NotePastedBoxTextChanged(pb))",
    "DispatcherQueue.TryEnqueue(() => RemovePastedBoxIfUndone(pb));");
#if NEGATIVE_PASTEDUNDORETRY
Console.WriteLine("  NEGATIVE CONTROL PASTEDUNDORETRY: pre-fix UndoAccel_Invoked and InkSurface.Undo (no _pasteBorn handling after a failed flush)");
var undoRetryInk = Code("public void Undo() { if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return; _afterUndoFlush?.Invoke(); UndoManager.Undo(_page); }");
var undoRetryMw = Code("private void UndoAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { if (AnyTextInputFocused) { args.Handled = false; return; } Surface.Undo(); args.Handled = true; }");
#else
var undoRetryInk = ink;
var undoRetryMw = mw;
#endif
#if NEGATIVE_PASTEDTYPED
Console.WriteLine("  NEGATIVE CONTROL PASTEDTYPED: pre-fix RemovePastedBoxIfUndone and NotePastedBoxTextChanged (never clears _pasteBorn on newly typed text)");
var typedClearInk = Code("private bool NotePastedBoxTextChanged(PasteBorn pb) { return true; } private void RemovePastedBoxIfUndone(PasteBorn pb) { if (!PasteRoute.PastedBoxUndone(empty, canRedo, creationOnTop)) return; }");
#else
var typedClearInk = ink;
#endif
Pin("(paste-undo item 1) UndoAccel_Invoked routes focused paste-born Ctrl+Z with CanUndo()==false through Surface.TryUndoFocusedPastedBox()",
    undoRetryMw, "private void UndoAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "if (AnyTextInputFocused)",
    "if (Surface.TryUndoFocusedPastedBox()) { args.Handled = true; return; }",
    "args.Handled = false;");
Pin("(paste-undo item 1) InkSurface.Undo handles _pasteBorn after the guarded flush and before UndoManager.Undo, and takes keyboard if a pasted box was restored",
    undoRetryInk, "public void Undo()",
    "_afterUndoFlush?.Invoke();",
    "bool restoredPastedBox = RestorePastedBoxBeforeUndo(act);",
    "UndoManager.Undo(_page);",
    "if (restoredPastedBox)",
    "if (!TakeKeyboardForSurface())");
Pin("(paste-undo item 1) TryUndoFocusedPastedBox gates on PasteRoute.RouteFocusedPastedBoxUndo and delegates to RemovePastedBoxIfUndone",
    ink, "public bool TryUndoFocusedPastedBox()",
    "canUndo = pb.Box.Document.CanUndo();",
    "canRedo = pb.Box.Document.CanRedo();",
    "if (!PasteRoute.RouteFocusedPastedBoxUndo(empty, canUndo, canRedo, creationOnTop)) return false;",
    "RemovePastedBoxIfUndone(pb);");
Pin("(paste-undo item 1) RestorePastedBoxBeforeUndo gates on PasteRoute.OnUndoAfterFlush and restores PastedRtf before popping AddTextAction",
    ink, "private bool RestorePastedBoxBeforeUndo(IPageAction? act)",
    "PasteRoute.OnUndoAfterFlush(creationOnTop, isLive, empty, canRedo)",
    "case PasteRoute.PastedBoxUndoEffect.RestorePastedAndClear:",
    "_pasteBorn = null;",
    "pb.Text.Rtf = pb.PastedRtf;",
    "case PasteRoute.PastedBoxUndoEffect.ClearOnly:");
Pin("(paste-undo item 1) LoadPage and DiscardEmptyTextBox clear _pasteBorn",
    ink, "public void LoadPage(NotePage page)", "_pasteBorn = null;");
Pin("(paste-undo item 2) NotePastedBoxTextChanged tracks SawEmpty and clears _pasteBorn via PasteRoute.ClearPasteBorn when non-pasted text is typed",
    typedClearInk, "private bool NotePastedBoxTextChanged(PasteBorn pb)",
    "if (empty) { pb.SawEmpty = true; return true; }",
    "if (PasteRoute.ClearPasteBorn(pb.SawEmpty, empty, canRedo, matchesPasted))",
    "_pasteBorn = null;",
    "if (matchesPasted) pb.SawEmpty = false;");
Pin("(paste-undo item 2) RemovePastedBoxIfUndone also checks PasteRoute.ClearPasteBorn before PastedBoxUndone",
    typedClearInk, "private void RemovePastedBoxIfUndone(PasteBorn pb)",
    "if (PasteRoute.ClearPasteBorn(pb.SawEmpty, empty, canRedo, matchesPasted))",
    "_pasteBorn = null;");
Pin("(round 6, 59.42; round 7) the box is taken off through PAGE HISTORY - Undo, with the pasted RTF put back after its flush - only when PasteRoute.PastedBoxUndone says so, 'empty' read by PasteRoute.StoryIsEmpty, and the surface then takes the keyboard (its returned value looked at)",
    ink, "private void RemovePastedBoxIfUndone(PasteBorn pb)",
    "if (!ReferenceEquals(_pasteBorn, pb) || _page == null) return;",
    "empty = PasteRoute.StoryIsEmpty(plain);",
    "canRedo = pb.Box.Document.CanRedo();",
    "UndoManager.PeekUndo is AddTextAction a && ReferenceEquals(a.Text, pb.Text);",
    "if (!PasteRoute.PastedBoxUndone(empty, canRedo, creationOnTop)) return;",
    "_afterUndoFlush = () =>", "undid = true;", "_pasteBorn = null;", "pb.Text.Rtf = pb.PastedRtf;", "Undo();",
    "if (!undid) return;",
    "if (!TakeKeyboardForSurface())");
// Round 7 (the round 6 review's M8): the 'empty' line is pinned, and the two
// readings a mutant would use instead - a zero length, which an emptied
// RichEdit story never has (it holds its final paragraph mark), and the
// framework test spelled out again - are absent from the member.
Absent("(round 7) RemovePastedBoxIfUndone reads 'empty' only through PasteRoute.StoryIsEmpty: no Length == 0 (an emptied story is never zero-length) and no second spelling of the test",
    ink, "private void RemovePastedBoxIfUndone(PasteBorn pb)", "Length==0", "IsNullOrEmpty(", "IsNullOrWhiteSpace(");
// Round 7 (the round 6 review's finding 1): the surface is not a tab stop except
// while a Text caret is pending, and a control that is not a tab stop cannot take
// focus - Focus returns false and does nothing, which is what round 6's bare
// call did. The flip around the call and the returned value are pinned; the
// control restates round 6's member with the bare call and the pin is run
// against it.
#if NEGATIVE_TABSTOP
Console.WriteLine("  NEGATIVE CONTROL TABSTOP: round 6's hand-off - Focus on a surface that is not a tab stop (no IsTabStop flip)");
var takeCode = Code("private bool TakeKeyboardForSurface() { bool took = false; try { took = Focus(FocusState.Programmatic); } catch { } return took; }");
#else
var takeCode = ink;
#endif
Pin("(round 7) the surface can take the keyboard for the call: IsTabStop is remembered, set, Focus called with its answer kept, IsTabStop put back, the answer returned - the flip CancelTextEditing and SetPendingText also make",
    takeCode, "private bool TakeKeyboardForSurface()",
    "bool tab = IsTabStop;", "IsTabStop = true;", "took = Focus(FocusState.Programmatic);", "IsTabStop = tab;", "return took;");
Check("(round 7) the surface's constructor makes it NOT a tab stop (the premise of the flip), and nothing but the flip sets it besides SetPendingText, CancelPendingText and CancelTextEditing",
      Count(ink, "IsTabStop=false;") == 2 && Count(ink, "IsTabStop=true;") == 3 && Count(ink, "IsTabStop=tab;") == 2,
      $"false {Count(ink, "IsTabStop=false;")}, true {Count(ink, "IsTabStop=true;")}, tab {Count(ink, "IsTabStop=tab;")}");
Pin("(round 7) when the surface could not take the keyboard it is tried once more a tick later, and a second failure is written to the probe",
    ink, "private void RemovePastedBoxIfUndone(PasteBorn pb)",
    "if (!TakeKeyboardForSurface())", "DispatcherQueue.TryEnqueue(() =>", "if (!TakeKeyboardForSurface() && GeometryProbe.On)",
    "the surface could not take the keyboard");
Check("D (round 6, 59.42) the wait for a box's Loaded is 750 ms at most (a value, so a zero or a huge one is red)",
      Count(ink, "public const int BoxLoadWaitMs = 750;") == 1);
Pin("(round 6, 59.42) Undo runs the one-shot hook AFTER the flush and BEFORE the history pop, so the model holds the pasted text when the box comes off",
    ink, "public void Undo()",
    "if (!TableOps.FlushBeforeUndoRedo(act, FlushAndDisarmTexts, () => TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true)))) return;", "_afterUndoFlush?.Invoke();", "UndoManager.Undo(_page);");
Check("D (round 6, 59.42) nothing but RemovePastedBoxIfUndone sets the one-shot hook, and it is set once",
      Count(ink, "_afterUndoFlush=") == 2 && CountIn(ink, "private void RemovePastedBoxIfUndone(PasteBorn pb)", "_afterUndoFlush=") == 2,
      $"{Count(ink, "_afterUndoFlush=")} assignments");
Absent("the one inserter inserts nothing itself: no Selection, SetText, TypeText or Paste of its own",
    mw, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)",
    "Selection.", "SetText(", "TypeText(", ".Paste(");

// §59.19 (A8): guards against some ADDED lines, not only deletions. A pin
// finds its needles in order; these count the literal texts named in each
// check. They catch an added second call of a counted name and an added
// 'fresh='/'plain=' - NOT a compound assignment ('fresh |= plain'), an
// added call of any other name, or an assignment to any other variable
// (the round 3 review's W3b, C2g, W12', N11 were green). Round 4's
// fingerprints below count those.
int CountIn(string code, string member, string needle) => Member(code, member) is { } body ? Count(body, needle) : -1;
const string accelSig = "private void PasteAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)";
const string runSig = "private bool RunAcceleratorPaste(ClipboardShape clip, bool readFailed)";
const string plainSig = "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)";
const string boxSig = "private void OnTextBoxPaste(RichEditBox box, TextControlPasteEventArgs e)";
const string insSig = "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)";
Check("D (A8) Ctrl+V's decision (round 8: RunAcceleratorPaste) calls PasteTextIntoBoxAsync exactly twice - once for a pending caret, once for the new box (round 4) - and never names LeaveToBox (round 1's C2 double) or the active box; the key handler itself pastes nothing",
      CountIn(mw, runSig, "PasteTextIntoBoxAsync(") == 2 && CountIn(mw, runSig, "LeaveToBox") == 0 && CountIn(mw, runSig, "ActiveTextBox") == 0
      && CountIn(mw, accelSig, "PasteTextIntoBoxAsync(") == 0 && CountIn(mw, accelSig, "PasteImageAsync(") == 0,
      $"{CountIn(mw, runSig, "PasteTextIntoBoxAsync(")} calls, LeaveToBox named {CountIn(mw, runSig, "LeaveToBox")}, ActiveTextBox {CountIn(mw, runSig, "ActiveTextBox")}");
Check("D (A8) the box's Paste event: 'fresh' and 'plain' are each assigned once, and it inserts through one call",
      CountIn(mw, boxSig, "fresh=") == 1 && CountIn(mw, boxSig, "plain=") == 1 && CountIn(mw, boxSig, "PasteTextIntoBoxAsync(") == 1
      && CountIn(mw, boxSig, "PasteImageAsync(") == 1 && CountIn(mw, boxSig, "TryClaim(") == 1,
      $"fresh= {CountIn(mw, boxSig, "fresh=")}, plain= {CountIn(mw, boxSig, "plain=")}, inserts {CountIn(mw, boxSig, "PasteTextIntoBoxAsync(")}");
Check("D (A8) Ctrl+Shift+V's accelerator: one claim, 'fresh' assigned once, one insert call",
      CountIn(mw, plainSig, "fresh=") == 1 && CountIn(mw, plainSig, "TryClaim(") == 1 && CountIn(mw, plainSig, "PasteTextIntoBoxAsync(") == 1,
      $"fresh= {CountIn(mw, plainSig, "fresh=")}, inserts {CountIn(mw, plainSig, "PasteTextIntoBoxAsync(")}");
Check("D (A8) the one inserter calls BoxPaste.Insert exactly once and reads the clipboard's text once",
      CountIn(mw, insSig, "BoxPaste.Insert(") == 1 && CountIn(mw, insSig, "GetTextAsync(") == 1, $"{CountIn(mw, insSig, "BoxPaste.Insert(")} inserts");
// Round 4 (the round 3 review's W3b, C2g, W12', N11): FINGERPRINTS of the
// paste members. (1) Every call in the member, counted by name: a
// call-shaped token - a name directly before '(' in the squashed code, so a
// keyword run together with it ('await', 'new', 'return') is part of the
// name - and the sorted list must be exactly the one written here. An added
// call of ANY method (a second paste, a helper that pastes, a Focus) is red;
// so is a removed one. (2) Each local that decides a paste is counted by
// every mention (a substring count on the squashed code, so a longer name
// containing it counts too): an added assignment of it, plain or compound
// ('fresh |= plain', 'box = null', 'own &= ...'), or an added read or pass of
// it, is red. NOT caught: an edit that adds no call and no mention of a
// counted local - a changed literal, operator or condition outside the
// pinned text, a property read, a field set elsewhere, a change inside a
// callee - and nothing here runs the code. The screen run is the wiring gate.
string CallsIn(string code, string member) => Member(code, member) is { } body
    ? string.Join(" ", Regex.Matches(body, @"[A-Za-z_][A-Za-z0-9_]*(?=\()").Select(m => m.Value).OrderBy(x => x, StringComparer.Ordinal))
    : "(member missing or not unique)";
void Fingerprint(string label, string code, string member, string calls, params (string Local, int Mentions)[] locals)
{
    string got = CallsIn(code, member);
    Check($"D (round 4) {label}: exactly these calls, by name: {calls}", got == calls, "got: " + got);
    foreach (var (local, mentions) in locals)
        Check($"D (round 4) {label}: '{local}' is mentioned exactly {mentions} times (an added assignment, compound or not, or an added use is red)",
              CountIn(code, member, local) == mentions, $"{CountIn(code, member, local)} mentions");
}
const string ctxSig = "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)";
const string imgSig = "private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft, bool shapeSawMark)";
const string pushSig = "private async Task<PushOutcome> WriteSelectionToClipboardAsync()";

// (The member text includes its signature, so a signature's name and
// parameters are in the lists and the counts.)
Fingerprint("Ctrl+V's accelerator", mw, accelSig,
    "PasteAfterCopyAsync ReadClipboardShapeChecked RunAcceleratorPaste WaitsForCopy if privatevoidPasteAccel_Invoked",
    ("read", 3), ("RunAcceleratorPaste", 1), ("PasteAfterCopyAsync", 1));
Fingerprint("the window's Ctrl+V decision", mw, runSig,
    "ForAccelerator NewBoxAt PasteAfterBusyClipboardAsync PasteImageAsync PasteTextIntoBoxAsync PasteTextIntoBoxAsync ShowStatus privateboolRunAcceleratorPaste switch",
    ("clip", 5), ("OtherTextInputFocused", 1), ("readFailed", 2));
Fingerprint("Ctrl+Shift+V's accelerator", mw, plainSig,
    "ForPlainAccelerator PasteTextIntoBoxAsync ReadClipboardShape TryClaim privatevoidPastePlainTextAccel_Invoked switch",
    ("fresh", 2), ("box", 2));
Fingerprint("the box's Paste event", mw, boxSig,
    "ForBoxPasteEvent PasteImageAsync PasteTextIntoBoxAsync PlainPasteChordHeld ReadClipboardShape TryClaim privatevoidOnTextBoxPaste switch",
    ("fresh", 2), ("plain", 3));
Fingerprint("the canvas menu's Paste as plain text", mw, menuPlainSig,
    "ForContextMenuPlain PasteTextIntoBoxAsync ReadClipboardShape ReclaimMenuBox if privatevoidPastePlainText",
    ("box", 3));
Fingerprint("the canvas menu's Paste", mw, ctxSig,
    "ForContextMenu NewBoxAt ReadWithRetryAsync ReclaimMenuBox ShowProblem ShowStatus WaitForCopyAsync awaitPasteImageAsync awaitPasteTextIntoBoxAsync awaitPasteTextIntoBoxAsync if if privateasyncvoidContextPaste switch",
    ("box", 5), ("world", 3), ("clip", 5), ("read", 3), ("CopyIsLanding", 1));
Fingerprint("the one inserter", mw, insSig,
    "Contains Contains ForText GetContent GetRtfAsync GetTextAsync Insert IsLiveTextBox MaterializePendingText NotePastedNewBox ScheduleSave ShowProblem ShowProblem ShowStatus SpawnTextBoxAt WhenBoxLoadedAsync elseif if if if if if if if if if if privateasyncTaskPasteTextIntoBoxAsync",
    ("target", 8), ("done", 5), ("newBoxAt", 3), ("madeHere", 3));
Fingerprint("every image answer", mw, imgSig,
    "AsRandomAccessStream CanCreateOnActiveLayer Combine Combine Contains CreateAsync CreateAsync CreateDirectory FlushAsync GetBitmapAsync GetContent "
    + "GetSoftwareBitmapAsync ImageAnswerAsync InsertImage InsertImageAt NewGuid OpenReadAsync PasteCanvasAt PasteCanvasAtViewCenter SelectTool SetMouseMode SetSoftwareBitmap "
    + "ShowProblem ShowProblem ShowStatus ShowStatus ShowStatus if if if if if if if if if newFileStream privateasyncTaskPasteImageAsync using",
    ("answer", 3), ("worldTopLeft", 3), ("shapeSawMark", 2));
Fingerprint("the canvas copy's clipboard push", mw, pushSig,
    "CaptureSelectionAsync CreateAsync CreateFromStream DataPackage DataPackagePackage FlushAsync InMemoryRandomAccessStream Package Package Payload PushAsync SetBitmap SetContent SetData SetPixelData ShouldPush WriteSelectionToClipboardAsync if if if if",
    ("marked", 5), ("token", 4), ("attempt", 2));

Check("D (59.19) Quill calls Selection.Paste nowhere, and round 2's _selfPaste is gone",
      Count(mw, "Selection.Paste(") == 0 && Count(mw, ".Paste(0)") == 0 && Count(mw, "_selfPaste") == 0 && Count(ink, "Selection.Paste(") == 0,
      $"{Count(mw, "Selection.Paste(")} Paste calls");
Check("D (59.19) nothing in MainWindow types pasted text: no TypeText( anywhere in its paste members",
      new[] { accelSig, plainSig, boxSig, insSig, menuPlainSig }.All(m => CountIn(mw, m, "TypeText(") == 0));
Check("D the old second-paste path is gone", Count(mw, "HandleTextPasteAsync") == 0 && Count(mw, "MarkdownToRtf(") == 0);
var boxPaste = CodeOf("src", "Quill", "Services", "BoxPaste.cs");
Check("D (A8) BoxPaste never calls Paste or TypeText; its behaviour is tools/PasteEngineProof's to measure",
      Count(boxPaste, ".Paste(") == 0 && Count(boxPaste, "TypeText(") == 0);
Pin("(round 5, 59.38) the RTF insert asks IsRtf first, reads back what the engine inserted, and takes a literal insert back out",
    boxPaste, "private static bool InsertRtf(RichEditTextDocument doc, string rtf)",
    "if (!PasteRoute.IsRtf(rtf)) return false;",
    "sel.SetText(TextSetOptions.FormatRtf, rtf);",
    "if (sel.StartPosition == sel.EndPosition) return false;",
    "sel.GetText(TextGetOptions.None, out string put);",
    "if (PasteRoute.InsertedAsLiteral(put, rtf)) { sel.SetText(TextSetOptions.None, \"\"); return false; }");
Pin("the canvas menu's Paste uses ForContextMenu, with the box focused when the menu OPENED (59.19); (round 10, 59.68) a copy still being written is waited for first",
    mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)",
    "if (CopyIsLanding) await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);",
    "var box = ReclaimMenuBox(opened);",
    "bool boxFocused = box != null;",
    "var read = await ClipboardFlow.ReadWithRetryAsync(ReadClipboardShapeChecked, Task.Delay);",
    "if (read.Failed) { ShowProblem(ClipboardBusyPaste); return; }",
    "var clip = read.Value;",
    "switch (PasteRoute.ForContextMenu(boxFocused, clip))",
    "case PasteAction.TextIntoBox: await PasteTextIntoBoxAsync(box, clip, plain: false); return;",
    "case PasteAction.CanvasImage: await PasteImageAsync(world, clip.HasCanvasMark); return;",
    "case PasteAction.TextIntoNewBox: await PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(world, null, Surface.ViewCentreWorld)); return;",
    "default: ShowStatus(\"Nothing to paste.\"); return;");
Check("D (round 4, 59.35) the canvas menu pastes the canvas clipboard only through PasteImageAsync(world), which puts it at the CLICK point (PasteCanvasAt(at)), and itself calls PasteCanvasAt nowhere",
      CountIn(mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)", "PasteCanvasAt") == 0
      && CountIn(mw, "private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft, bool shapeSawMark)", "PasteCanvasAt(at)") == 1
      && CountIn(mw, accelSig, "PasteCanvasAt") == 0);
Check("D (A5) the menu's Paste asks nothing about the focus at click time",
      CountIn(mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)", "FocusState") == 0
      && CountIn(mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)", "ActiveTextBox") == 0
      && CountIn(mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)", "boxFocused=") == 1);
Pin("(A5) IsLiveTextBox asks the page's live boxes", ink, "public bool IsLiveTextBox(RichEditBox box)",
    "foreach (var ui in _textUi.Values)", "if (ReferenceEquals(ui.Box, box)) return true;", "return false;");
// §59.19 (A8, the round 2 review's W10): the wired lines must be compiled.
// SourcePins drops #if false only; a line under any other #if (a symbol
// nobody defines) is dead code that still reads as a pin.
int IfDepthOf(string rel, string line)
{
    var src = File.ReadAllText(FindUp(rel) ?? throw new FileNotFoundException(rel)).Replace("\r\n", "\n").Split('\n');
    int depth = 0, found = -2;
    foreach (var l in src)
    {
        string t = l.Trim();
        if (t.StartsWith("#if", StringComparison.Ordinal)) depth++;
        else if (t.StartsWith("#endif", StringComparison.Ordinal)) depth--;
        else if (t == line) found = found == -2 ? depth : -1;   // -1: more than one
    }
    return found;
}
Check("D (A8) every text box's Paste forward is compiled: exactly one, under no #if",
      IfDepthOf(Path.Combine("src", "Quill", "Controls", "InkSurface.cs"), "box.Paste += (_, e) => TextBoxPasting?.Invoke(box, e);") == 0);
Check("D (A8) the constructor's subscription is compiled: exactly one, under no #if",
      IfDepthOf(Path.Combine("src", "Quill", "MainWindow.xaml.cs"), "Surface.TextBoxPasting += OnTextBoxPaste;") == 0);

// §59.19 (A4): Quill's own canvas copy.
Pin("a canvas copy puts the mark with its token beside the PNG; (round 8, 59.58) nothing to put is Failed, each try is one SetContent that says whether it threw, the loop is ClipboardFlow.PushAsync and the answer is a PushOutcome",
    mw, "private async Task<PushOutcome> WriteSelectionToClipboardAsync()",
    "string? token = InkSurface.CanvasClipboardToken;",
    "dp.SetData(CanvasCopyMark.Format, CanvasCopyMark.Payload(token));",
    "dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));",
    "if (!CanvasCopyMark.ShouldPush(markedFirst, cap != null)) return PushOutcome.Failed;",
    "return await ClipboardFlow.PushAsync(token, () => InkSurface.CanvasClipboardToken,",
    "try { Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(attempt == 0 ? first : Package(out _)); return true; }",
    "catch { return false; }",
    "}, Task.Delay);",
    "catch { return PushOutcome.Failed; }");
// Round 8 (59.58): a cut deletes only after its copy LANDED. The control restates round 5's
// Ctrl+X (the selection deleted, then the copy pushed) and the pin is run against it.
#if NEGATIVE_CUTPINFIRST
Console.WriteLine("  NEGATIVE CONTROL CUTPINFIRST: Ctrl+X deletes the selection and then pushes the copy");
var cutAccelCode = Code("private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args) { Surface.CommitActiveSelection(); "
    + "if (Surface.HasCanvasSelection) { Surface.CopySelection(); Surface.DeleteSelection(); ShowStatus(\"Cut.\"); await PushSelectionToClipboardAsync(); args.Handled = true; } else args.Handled = false; }");
#else
var cutAccelCode = mw;
#endif
const string cutAccelSig = "private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)";
const string cutMenuSig = "private async void ContextCut()";
Pin("(round 8, 59.58) Ctrl+X claims the key press before its first await, takes the copy, and deletes the selection ONLY through ClipboardFlow.CutAsync - after its own push LANDED - then says 'Cut.' or 'Not cut' for the copy that is the current one",
    cutAccelCode, cutAccelSig,
    "args.Handled = true;",
    "if (!Surface.CopySelection()) return;",
    "var cutTarget = Surface.CaptureCutTarget();",
    "string? cutToken = InkSurface.CanvasClipboardToken;",
    "var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));",
    "if (cut == CutResult.Cut) ShowStatus(\"Cut.\");",
    "else if (cut == CutResult.NotCut) ShowProblem(ClipboardBusyCut);",
    "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);");
Check("D (round 10, 59.68; round 8, 59.58) Ctrl+X's member captures WHAT it copied (CaptureCutTarget, once, right after the copy and before the push), names the deletion once, only as DeleteCutTarget(cutTarget) handed to CutAsync inside a lambda (never called by itself, and never the Delete key's DeleteSelection), and awaits once",
      CountIn(cutAccelCode, cutAccelSig, "Surface.DeleteCutTarget(cutTarget)") == 1 && CountIn(cutAccelCode, cutAccelSig, "DeleteCutTarget") == 1
      && CountIn(cutAccelCode, cutAccelSig, "DeleteSelection") == 0 && CountIn(cutAccelCode, cutAccelSig, "CaptureCutTarget(") == 1
      && CountIn(cutAccelCode, cutAccelSig, "await") == 1 && CountIn(cutAccelCode, cutAccelSig, "args.Handled=true;") == 1,
      $"DeleteCutTarget {CountIn(cutAccelCode, cutAccelSig, "DeleteCutTarget")}, DeleteSelection {CountIn(cutAccelCode, cutAccelSig, "DeleteSelection")}, captures {CountIn(cutAccelCode, cutAccelSig, "CaptureCutTarget(")}, awaits {CountIn(cutAccelCode, cutAccelSig, "await")}");
Pin("(round 8, 59.58) the canvas menu's Cut takes the copy and deletes the selection ONLY through ClipboardFlow.CutAsync - after its own push LANDED",
    mw, cutMenuSig,
    "if (!Surface.CopySelection()) return;",
    "var cutTarget = Surface.CaptureCutTarget();",
    "string? cutToken = InkSurface.CanvasClipboardToken;",
    "var cut = await ClipboardFlow.CutAsync(PushSelectionToClipboardAsync, () => cutToken == InkSurface.CanvasClipboardToken, () => Surface.DeleteCutTarget(cutTarget));",
    "if (cut == CutResult.Cut) ShowStatus(",
    "else if (cut == CutResult.NotCut) ShowProblem(ClipboardBusyCut);",
    "else if (cut == CutResult.NothingRemoved && !Surface.LastCutStoppedByFlush) ShowProblem(CutNothingRemoved);");
Check("D (round 10, 59.68; round 8, 59.58) the canvas menu's Cut captures what it copied once, names the deletion once, only as DeleteCutTarget(cutTarget) handed to CutAsync inside a lambda, and awaits once",
      CountIn(mw, cutMenuSig, "Surface.DeleteCutTarget(cutTarget)") == 1 && CountIn(mw, cutMenuSig, "DeleteCutTarget") == 1
      && CountIn(mw, cutMenuSig, "DeleteSelection") == 0 && CountIn(mw, cutMenuSig, "CaptureCutTarget(") == 1 && CountIn(mw, cutMenuSig, "await") == 1);
Check("D (round 10, 59.68; round 8, 59.58) every deletion of a selection in the window, counted: the selection chrome's Delete, the Delete key, handwriting-to-text and the canvas menu's Delete item (4 Surface.DeleteSelection); the two cuts delete only through Surface.DeleteCutTarget (2) - a new CUT route that deletes by itself adds a mention and is red",
      Count(mw, "Surface.DeleteSelection") == 4 && Count(mw, "Surface.DeleteCutTarget(") == 2, $"{Count(mw, "Surface.DeleteSelection")} DeleteSelection mentions, {Count(mw, "Surface.DeleteCutTarget(")} DeleteCutTarget");
// Round 10 (59.69): THE ROUTES. The round 9 review's mutants S3 and S4 rewired a cut route to the Delete key's handler
// with one token and passed every check, because every pin above looks INSIDE CutAccel_Invoked and ContextCut and the
// wiring that reaches them was unpinned. The key table and the menu items are pinned here, and the Delete key's handler
// is named in exactly two places (its own signature and its key-table entry), so no route can call it.
Pin("(round 10, 59.69) the key commands bind Copy, Cut, Paste, Paste as plain text, Duplicate and Delete each to its OWN handler, in this order - rewiring Ctrl+X to another handler is red",
    mw, "private (string Id, string Label, TypedEventHandler<KeyboardAccelerator, KeyboardAcceleratorInvokedEventArgs> Run)[] KeyCommands",
    "(\"Copy\", \"Copy (ink, images and text)\", CopyAccel_Invoked),",
    "(\"Cut\", \"Cut\", CutAccel_Invoked),",
    "(\"Paste\", \"Paste\", PasteAccel_Invoked),",
    "(\"PastePlain\", \"Paste as plain text\", PastePlainTextAccel_Invoked),",
    "(\"Duplicate\", \"Duplicate the selection\", DuplicateAccel_Invoked),",
    "(\"Delete\", \"Remove the selection\", DeleteAccel_Invoked),");
Check("D (round 10, 59.69) the Delete key's handler is named exactly twice in the window (its signature and its key-table entry) and the cut and copy handlers likewise: no route calls DeleteAccel_Invoked, and no second entry binds one",
      Count(mw, "DeleteAccel_Invoked") == 2 && Count(mw, "CutAccel_Invoked") == 2 && Count(mw, "CopyAccel_Invoked") == 2 && Count(mw, "PasteAccel_Invoked") == 2,
      $"Delete {Count(mw, "DeleteAccel_Invoked")}, Cut {Count(mw, "CutAccel_Invoked")}, Copy {Count(mw, "CopyAccel_Invoked")}, Paste {Count(mw, "PasteAccel_Invoked")}");
Pin("(round 10, 59.69) the canvas menu binds Copy, Cut and Paste each to its OWN handler, and its Delete item to the Delete the selection chrome makes - rewiring the Cut item to another handler is red",
    mw, "private void ShowCanvasContextMenu(Point pos)",
    "copy.Click += (_, _) => ContextCopy();",
    "cut.Click += (_, _) => ContextCut();",
    "paste.Click += (_, _) => ContextPaste(world, opened);",
    "del.Click += (_, _) => { if (!Surface.DeleteSelection()) { if (Surface.SelectionLocked) ShowProblem(\"The selection is locked\"); return; } };");
Check("D (round 10, 59.69) ContextCut and ContextCopy are named exactly twice each (signature and menu item)",
      Count(mw, "ContextCut(") == 2 && Count(mw, "ContextCopy(") == 2, $"ContextCut {Count(mw, "ContextCut(")}, ContextCopy {Count(mw, "ContextCopy(")}");
// Round 9 (59.65): the review's mutant R6 added `if (cut == CutResult.NotCut) DeleteAccel_Invoked(sender, args);` to
// Ctrl+X, a compiling edit that deleted the stroke when its copy did NOT land and passed every check: the
// count of Surface.DeleteSelection above sees only direct mentions. A member's CALLS are counted by name
// here, and so is every mention of `cut`, so an added call to another handler, or an added branch on the
// result, is red. NOT caught: an edit that adds no call and no mention of `cut` or `cutToken` in these two
// members (a changed operator or a callee that deletes on its own), and nothing runs the code - the screen
// run's cut with a held clipboard (59.66 step 1) is the gate.
Fingerprint("Ctrl+X's accelerator", mw, cutAccelSig,
    "CaptureCutTarget CommitActiveSelection CopySelection CutAsync DeleteCutTarget ShowProblem ShowProblem ShowStatus elseif elseif if if if if privateasyncvoidCutAccel_Invoked",
    ("cut", 8), ("cutToken", 2), ("cutTarget", 2), ("CutResult", 3), ("ClipboardBusyCut", 1), ("CutNothingRemoved", 1), ("args", 4));
Fingerprint("the canvas menu's Cut", mw, cutMenuSig,
    "CaptureCutTarget CommitActiveSelection CopySelection Cut CutAsync DeleteCutTarget HasTextSelection ShowProblem ShowProblem ShowStatus elseif elseif if if if if privateasyncvoidContextCut",
    ("cut", 8), ("cutToken", 2), ("cutTarget", 2), ("CutResult", 3), ("ClipboardBusyCut", 1), ("CutNothingRemoved", 1));
Check("D (round 9, 59.65) neither cut route mentions anything that deletes besides the one Surface.DeleteCutTarget handed to CutAsync (round 10; no call of the Delete key's handler, no second deletion)",
      CountIn(mw, cutAccelSig, "Delete") == 1 && CountIn(mw, cutMenuSig, "Delete") == 1,
      $"{CountIn(mw, cutAccelSig, "Delete")} / {CountIn(mw, cutMenuSig, "Delete")} mentions of 'Delete' in Ctrl+X / the menu's Cut");
Check("D (round 8, 59.58) the words: a refused cut says 'Not cut: another program is holding the clipboard - try again.'",
      Count(mw, "private const string ClipboardBusyCut = \"Not cut: another program is holding the clipboard - try again.\";") == 1);
Check("D (round 11, 59.72) the words of a cut that removed nothing (orchestrator default, not the owner's): 'Copied, but nothing was removed: what was cut is padlocked or no longer on the page.' - it never says 'Cut.', and the string is used by the two cut routes only",
      Count(mw, "private const string CutNothingRemoved = \"Copied, but nothing was removed: what was cut is padlocked or no longer on the page.\";") == 1
      && Count(mw, "CutNothingRemoved") == 3, $"{Count(mw, "CutNothingRemoved")} mentions");
Pin("(round 8, 59.58) Ctrl+C claims the key press before its first await; only the copy that is the current one says anything (a stood-down push is silent)",
    mw, "private async void CopyAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "args.Handled = true;", "if (!Surface.CopySelection()) return;",
    "var pushed = await PushSelectionToClipboardAsync();",
    "if (pushed == PushOutcome.Landed) ShowStatus(\"Copied.\");",
    "else if (pushed == PushOutcome.Failed) ShowProblem(ClipboardBusyCopy);");
Pin("(item 3) the canvas menu's Copy also reports a busy clipboard with ShowProblem(ClipboardBusyCopy)",
    mw, "private async void ContextCopy()",
    "if (!Surface.CopySelection()) return;",
    "var pushed = await PushSelectionToClipboardAsync();",
    "if (pushed == PushOutcome.Landed) ShowStatus(",
    "else if (pushed == PushOutcome.Failed) ShowProblem(ClipboardBusyCopy);");
// Round 9 (59.65): the command palette's "paste image" is routed by no key press, so it reads the shape
// itself; a shape that could not be read counts as having seen the mark (the review's mutant R5 dropped
// `read.Failed ||` and passed every check: the mark is then not retried and a held clipboard can paste
// Quill's own copy as a picture). A pin on the member, and its calls.
Pin("(round 10, 59.68) the command palette's paste image is the async member below",
    mw, "private void PasteImageFromCommand()", "=> _ = PasteImageFromCommandAsync();");
Pin("(round 9, 59.65; round 10, 59.68) the command palette's paste image waits for a copy still being written, then reads the shape checked, and treats a shape that could not be read as having seen Quill's mark",
    mw, "private async Task PasteImageFromCommandAsync()",
    "if (CopyIsLanding) await ClipboardFlow.WaitForCopyAsync(_copyInFlight, ClipboardFlow.CopyWaitMs, Task.Delay);",
    "var read = ReadClipboardShapeChecked();",
    "await PasteImageAsync(null, read.Failed || read.Shape.HasCanvasMark);");
Check("D (round 9, 59.65) the palette's PasteImage is bound to PasteImageFromCommand and to nothing that reads the shape unchecked",
      Count(mw, "PasteImage = PasteImageFromCommand,") == 1 && Count(mw, "PasteImage = ") == 1);
Fingerprint("the command palette's paste image", mw, "private async Task PasteImageFromCommandAsync()",
    "ReadClipboardShapeChecked WaitForCopyAsync awaitPasteImageAsync if privateasyncTaskPasteImageFromCommandAsync",
    ("read", 3), ("Failed", 1));
// Round 8 (59.58): the image answer is a LOOP over single reads, and only a read that
// succeeded and found another token is final. The control restates the old one-read
// member and the pin is run against it.
#if NEGATIVE_MARKBUSY
var imgPinCode = Code("private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft, bool shapeSawMark) { try { var read = await ReadMarkOnceAsync(); "
    + "if (read == CanvasCopyMark.MarkRead.Ours && InkSurface.HasCanvasClipboard) { bool pasted = worldTopLeft is { } at ? Surface.PasteCanvasAt(at) : Surface.PasteCanvasAtViewCenter(); if (pasted) ShowStatus(\"Pasted.\"); return; } "
    + "var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent(); var streamRef = await content.GetBitmapAsync(); } catch { } }");
#else
var imgPinCode = mw;
#endif
Pin("every image answer reads the mark first with the bounded retries (ClipboardFlow.ImageAnswerAsync, round 8); a mark that stays unreadable says the clipboard is held - never a picture of Quill's own copy - and Quill's own copy pastes the canvas clipboard",
    imgPinCode, imgSig,
    "var answer = await ClipboardFlow.ImageAnswerAsync(shapeSawMark, InkSurface.HasCanvasClipboard, ReadMarkOnceAsync, Task.Delay);",
    "if (answer == ClipboardFlow.ImageAnswer.Busy) { ShowProblem(ClipboardBusyPaste); return; }",
    "if (answer == ClipboardFlow.ImageAnswer.CanvasInk)",
    "bool pasted = worldTopLeft is { } at ? Surface.PasteCanvasAt(at) : Surface.PasteCanvasAtViewCenter();",
    "return; }",
    "var content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();",
    "var streamRef = await content.GetBitmapAsync();");
Pin("(round 8; round 6, 59.45) one try of the mark read: no canvas copy in memory is final (Stale); a clipboard that cannot be opened is Busy, not 'not ours'; otherwise the mark is judged on a FRESH view of the clipboard",
    mw, "private static async Task<CanvasCopyMark.MarkRead> ReadMarkOnceAsync()",
    "string? token = InkSurface.CanvasClipboardToken;",
    "if (token == null) return CanvasCopyMark.MarkRead.Stale;",
    "content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();",
    "catch { return CanvasCopyMark.MarkRead.Busy; }",
    "return await ReadMarkAsync(content, token);");
Pin("(round 6, 59.45) one read of the mark: no mark, the token judged by CanvasCopyMark.Judge, and a read that threw is Busy - never 'not ours'",
    mw, "private static async Task<CanvasCopyMark.MarkRead> ReadMarkAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, string token)",
    "if (!content.Contains(CanvasCopyMark.Format)) return CanvasCopyMark.MarkRead.NoMark;",
    "object data = await content.GetDataAsync(CanvasCopyMark.Format);",
    "return CanvasCopyMark.Judge(true, mark, token);",
    "catch { return CanvasCopyMark.MarkRead.Busy; }");
Check("D (A4; round 11, 59.72) CopySelection makes a fresh token each time it fills the canvas clipboard (the one fill, from the one subject; round 10 had one per branch)",
      CountIn(ink, "public bool CopySelection()", "CanvasClipboardToken=Services.CanvasCopyMark.NewToken();") == 1,
      CountIn(ink, "public bool CopySelection()", "CanvasClipboardToken=Services.CanvasCopyMark.NewToken();").ToString());
Check("D (A4) nothing else sets the token", Count(ink, "CanvasClipboardToken=") == 1 && Count(mw, "CanvasClipboardToken=") == 0);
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

// ROUND 8 (59.61), screen run 30 step 1 h2: an empty Text-tool box that a RELEASE (the window
// closing, a page switch) used to save and restore as an invisible element. The decision
// (which boxes) is PasteRoute.DiscardEmptyOnRelease and tools/PasteEngineProof part L runs it
// on the engine; these pins are the wiring, which only the screen run proves.
#if NEGATIVE_SAVENOWUNWIRED
Console.WriteLine("  NEGATIVE CONTROL SAVENOWUNWIRED: SaveNow without the release's discard (round 7)");
var saveNowCode = Code("private void SaveNow(bool releasing = false, bool allowNotice = true) { if (!_libraryReady) return; bool saved = false; TextFlushSafety.FlushAndSave(() => Surface.FlushTexts(releasing), () => saved = LibraryStore.Save(_library), null, null); }");
#else
var saveNowCode = mw;
#endif
Pin("(round 8, 59.61) a RELEASE (SaveNow(releasing: true): the window closing, a page switch) discards the empty boxes LostFocus would have discarded BEFORE the releasing flush stores the page, and a failure of the discard cannot stop the save",
    saveNowCode, "private void SaveNow(bool releasing = false, bool allowNotice = true)",
    "if (!_libraryReady) return;",
    "if (releasing) { try { Surface.DiscardEmptyBoxesOnRelease(); } catch { } }",
    "() => Surface.FlushTexts(releasing),",
    "() => saved = LibraryStore.Save(_library),");
Check("D (round 8, 59.61; updated for speed2 step 2 F6) only SaveNow and SwitchToPageInternal call the release discard, and SaveNow(releasing: true) is made by the window closing and the page switch only",
      Count(mw, "DiscardEmptyBoxesOnRelease()") == 2 && Count(mw, "SaveNow(releasing: true") == 2,
      $"{Count(mw, "DiscardEmptyBoxesOnRelease()")} calls, {Count(mw, "SaveNow(releasing: true")} releasing saves");
Pin("(speed2 step 2 F6) SwitchToPageInternal runs the empty-box release discard BEFORE the releasing text flush and PageLeaveSavePolicy.NeedsSave, so empty boxes are swept even when the departure save is skipped",
    mw, "private bool SwitchToPageInternal(Notebook nb, Section sec, NotePage page)",
    "try { discarded = Surface.DiscardEmptyBoxesOnRelease(); } catch { }",
    "bool flushOk = TryFlushSurfaceTexts(\"page switch\", releasing: true, notify: false);",
    "if (PageLeaveSavePolicy.NeedsSave(unsavedBefore, flushChanged, discarded > 0, !flushOk, LibraryStore.WriteError != null))",
    "SaveNow(releasing: true);");
Pin("(round 8, 59.61) a box's LostFocus still discards an empty box (a table cell never) - through the one DiscardEmptyTextBox a release shares",
    ink, "private void BuildTextUi(TextElement t)",
    "box.LostFocus += (_, _) =>",
    "if (t.TableId != null) return;",
    "box.Document.GetText(TextGetOptions.None, out string plain);",
    "if (string.IsNullOrWhiteSpace(plain))",
    "DiscardEmptyTextBox(t, box, container, raiseChanged: true);");
Pin("(round 8, 59.61) the one discard: the element leaves the page, its creation is retired from the history if it is the latest action, the box's UI and latches are torn down (no full rebuild: it would steal the focus), and the box is forgotten as made this visit",
    ink, "private void DiscardEmptyTextBox(TextElement t, RichEditBox box, UIElement container, bool raiseChanged)",
    "_page.Texts.Remove(t);",
    "UndoManager.TryDiscardTop(a => a is AddTextAction ata && ReferenceEquals(ata.Text, t));",
    "_textLayer.Children.Remove(container);",
    "_textUi.Remove(t.Id);",
    "_textReached.Remove(t.Id);",
    "_textMadeThisVisit.Remove(t.Id);",
    "if (raiseChanged) ContentChanged?.Invoke();");
Absent("(round 8, 59.61) the one discard does not rebuild the text layer",
    ink, "private void DiscardEmptyTextBox(TextElement t, RichEditBox box, UIElement container, bool raiseChanged)", "RebuildTextLayer(");
Pin("(round 8, 59.61) the release asks PasteRoute.DiscardEmptyOnRelease about every live box - empty NOW and made this visit, never a table cell - and discards through the one DiscardEmptyTextBox; a box that cannot be read or torn down is left as it was",
    ink, "public int DiscardEmptyBoxesOnRelease()",
    "foreach (var (id, ui) in _textUi.ToList())",
    "try { ui.Box.Document.GetText(TextGetOptions.None, out string plain); live = plain; } catch { }",
    "if (!PasteRoute.DiscardEmptyOnRelease(t.TableId != null, _textMadeThisVisit.Contains(id), live)) continue;",
    "DiscardEmptyTextBox(t, ui.Box, ui.Container, raiseChanged: false);",
    "catch { }");
Absent("(round 8, 59.61) the release does not decide by the reach baseline: a Text-tool box is reached AFTER its first key, so its baseline is never empty (the first round 8 attempt's rule would have kept the very box this is for)",
    ink, "public int DiscardEmptyBoxesOnRelease()", "_textReached", "NoteTextReached");
Pin("(round 8, 59.61) the Text tool's box is recorded as made this visit where it is made, after its creation is on the history and before its UI is built",
    ink, "private RichEditBox? SpawnTextBox(Vector2 worldPos, string? initial)",
    "PushAction(new AddTextAction(t), _page);",
    "_textMadeThisVisit.Add(t.Id);",
    "BuildTextUi(t);");
Check("D (round 8, 59.61) the made-this-visit latch is added to in exactly one place (SpawnTextBox), cleared by LoadPage only - not by a rebuild of the text layer, which an Undo makes - and removed by the one discard",
      Count(ink, "_textMadeThisVisit.Add(") == 1 && CountIn(ink, "public void LoadPage(NotePage page)", "_textMadeThisVisit.Clear();") == 1
      && Count(ink, "_textMadeThisVisit.Clear(") == 1 && CountIn(ink, "public void RebuildTextLayer()", "_textMadeThisVisit") == 0,
      $"adds {Count(ink, "_textMadeThisVisit.Add(")}, clears {Count(ink, "_textMadeThisVisit.Clear(")}");

// ROUND 10 (59.68): the cut deletes what it copied; leftover empty boxes go on load; a fresh library starts on Ink.
// The DECISIONS run in tools/Round10Proof; these are the wiring, which only the screen run proves.
// ROUND 11 (59.72): WHAT a copy holds is ONE decision, CanvasSubject.Of (tools/Round10Proof A12 to A14 run it). These pins are
// the wiring: the copy clones from it, the cut captures what THAT copy cloned, and the member that deletes is exactly what it
// was. EXACT pins (the member's whole text) catch ANY edit of those members - the round 10 review's mutant X1 (one added line in
// DeleteCutTarget that re-captured the live selection) and X9 (CopySelection dropping an element) each changed one of them and
// passed every harness, because the pins only looked for the needles. They do not run the members (InkSurface is Win2D) and do not
// see an edit to a field or a callee: the screen run (59.72's step 1) is the wiring gate.
void Exact(string label, string code, string signature, string expected)
{
    string? body = Member(code, signature);
    Check("D " + label, body != null && body == Squash(expected), body == null ? "member missing or not unique" : "the member's text is not the expected one");
}
Exact("(round 11, 59.72) CopySelection is EXACTLY this: commit, forget the last subject, refuse when nothing is selected or the GUARDED flush fails (save-flush: false, nothing copied), ONE subject (CanvasSubject.Of over the multi-selection and the active shape), kept as the last copy's subject, cloned by the subject's own Copy, those clones put in the order they are drawn across layers (74.5), the canvas clipboard filled from them with a fresh token - nothing else, no second reading of the selection (the review's mutant X9 is red)",
    ink, "public bool CopySelection()",
    @"public bool CopySelection()
    {
        CommitActiveSelection();
        _lastCopied = CanvasSubject.None;
        if (!HasMultiSelection && _activeShape == null) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return false;
        _lastCopied = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);
        var held = _lastCopied.Copy(_page?.Texts);
        if (held == null) return false;
        LayerPaste.StackAsDrawn(_page, held.Strokes, s => s.LayerKey);
        LayerPaste.StackAsDrawn(_page, held.Shapes, s => s.LayerKey);
        LayerPaste.StackAsDrawn(_page, held.Texts, t => t.LayerKey);
        _clipStrokes = held.Strokes;
        _clipShapes = held.Shapes;
        _clipTexts = held.Texts;
        CanvasClipboardToken = Services.CanvasCopyMark.NewToken();
        return true;
    }");
Exact("(round 11, 59.72) the cut's capture is the subject the last copy cloned from, by identity - not a second reading of the live selection in another order (round 10's mutant, red)",
    ink, "public CutTarget CaptureCutTarget()",
    "public CutTarget CaptureCutTarget() => CutTarget.Capture(_lastCopied);");
Exact("(round 11, 59.72; round 10, 59.68) the deletion of a cut is EXACTLY this: stopped (false, nothing deleted) when the GUARDED flush fails (save-flush), then the plan (CutTarget.Plan) of the captured target, pushed as the one undoable action, the live selection letting go of exactly those elements, any other selection left alone, and whether anything was removed returned - no other line (the review's mutant X1, which re-captured the live selection at landing, is red)",
    ink, "public bool DeleteCutTarget(CutTarget target)",
    @"public bool DeleteCutTarget(CutTarget target)
    {
        LastCutStoppedByFlush = false;
        if (_page == null) return false;
        if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) { LastCutStoppedByFlush = true; return false; }
        var plan = target.Plan(_page);
        if (plan == null) return false;
        if (TableOps.ShouldDisarmBeforeUndoRedo(plan.Action) && !FlushAndDisarmTexts()) { LastCutStoppedByFlush = true; return false; }
        PushAction(plan.Action, _page);
        var goneStrokes = new HashSet<PenStroke>(plan.Strokes);
        var goneShapes = new HashSet<ShapeElement>(plan.Shapes);
        var goneTexts = new HashSet<TextElement>(plan.Texts);
        _selected.RemoveAll(goneStrokes.Contains);
        foreach (var s in plan.Strokes) _selectedSet.Remove(s);
        _selShapes.RemoveAll(goneShapes.Contains);
        foreach (var sh in plan.Shapes) _selShapeSet.Remove(sh);
        _selTexts.RemoveAll(goneTexts.Contains);
        foreach (var tx in plan.Texts) _textMoveOrig.Remove(tx);
        if (plan.Active != null && ReferenceEquals(_activeShape, plan.Active)) _activeShape = null;
        if (!HasMultiSelection) { _movingSel = false; _moveDx = _moveDy = 0; }
        RecomputeSelectionBounds();
        if (plan.Action.TouchesText) RebuildTextLayer();
        _canvas.Invalidate();
        ContentChanged?.Invoke();
        return true;
    }");
Check("D (round 11, 59.72) the subject is decided in InkSurface in exactly two places - the copy and the picture of the copy - and the cut target is made from it in exactly one (CaptureCutTarget); the last copy's subject is mentioned exactly five times (its field, its reset when nothing is copied, its assignment, its clone, its capture)",
      Count(ink, "CanvasSubject.Of(") == 2 && Count(ink, "CutTarget.Capture(") == 1 && Count(ink, "_lastCopied") == 5,
      $"Of {Count(ink, "CanvasSubject.Of(")}, Capture {Count(ink, "CutTarget.Capture(")}, _lastCopied {Count(ink, "_lastCopied")}");
Pin("(round 11, 59.72) the picture of the copy (the PNG on the system clipboard) is made of the SAME subject: with a table active and its row selected it is the row, as the copy is",
    ink, "public async Task<(byte[] Pixels, int Width, int Height)?> CaptureSelectionAsync()",
    "var subject = CanvasSubject.Of(_selected, _selShapes, _selTexts, _activeShape);", "if (subject.IsEmpty) return null;",
    "if (subject.Active != null)", "bounds = ShapeBounds(subject.Active);",
    "if (subject.Active != null)", "DrawShape(ds, subject.Active);");
Absent("(round 11, 59.72) the picture of the copy does not read the active shape on its own any more",
    ink, "public async Task<(byte[] Pixels, int Width, int Height)?> CaptureSelectionAsync()", "_activeShape.", "_activeShape !=", "_activeShape ==");

// ROUND 11 (59.72), the owner's ruling of 2026-10-20: the empty boxes are swept ONCE per library. NOTHING in a page load removes
// anything; the one caller of the sweep is the window, when a library is first opened by this build, BEFORE the op-log shadow is
// primed (the removals are this PC's own housekeeping, not deletes announced to the other PCs) and saved at once.
Pin("(round 11, 59.72) a page load removes nothing: it clears the history and the selection, resets the view and heals the table cells, as before round 10 - and names no leftover box",
    ink, "public void LoadPage(NotePage page)",
    "UndoManager.Clear();", "ClearSelection();", "_activeShape = null;",
    "ViewOffset = new Vector2((float)page.ViewX, (float)page.ViewY);", "RebuildTextLayer(notifyFlushOutcome: false, forceTeardown: true);");
Absent("(round 11, 59.72) LoadPage does not mention the leftover boxes, the sweep, or any removal of a text element (round 10 removed them here, and LoadPage runs on a sync tick, in the export loops and on a tree click)",
    ink, "public void LoadPage(NotePage page)", "Leftover", "SweepOnce", "RemoveLeftover", "Texts.Remove", "removed-empty-boxes", "HoldsNothing");
Check("D (round 11, 59.72) InkSurface does not know the leftover boxes at all, and its page load has no private removal method either (round 10's RemoveLeftoverEmptyBoxes and its log write are gone)",
      Count(ink, "LeftoverBoxes") == 0 && Count(ink, "RemoveLeftoverEmptyBoxes") == 0 && Count(ink, "removed-empty-boxes") == 0 && Count(ink, "HoldsNothing") == 0,
      $"LeftoverBoxes {Count(ink, "LeftoverBoxes")}, RemoveLeftoverEmptyBoxes {Count(ink, "RemoveLeftoverEmptyBoxes")}");
// every source file of the app, as code: the sweep and the leftover test are reached from ONE place
{
    string appDir = System.IO.Path.GetDirectoryName(FindUp(System.IO.Path.Combine("src", "Quill", "MainWindow.xaml.cs")) ?? "") ?? "";
    var files = appDir.Length == 0 ? new List<(string Name, string Code)>()
        : System.IO.Directory.EnumerateFiles(appDir, "*.cs", System.IO.SearchOption.AllDirectories)
            .Where(f => !f.Contains(System.IO.Path.DirectorySeparatorChar + "obj" + System.IO.Path.DirectorySeparatorChar) && !f.Contains(System.IO.Path.DirectorySeparatorChar + "bin" + System.IO.Path.DirectorySeparatorChar))
            .Select(f => (Name: System.IO.Path.GetFileName(f), Code: System.IO.Path.GetFileName(f) == "MainWindow.xaml.cs" ? mw : System.IO.Path.GetFileName(f) == "InkSurface.cs" ? ink : Code(System.IO.File.ReadAllText(f))))
            .ToList();
    var knowsLeftover = files.Where(f => f.Code.Contains("LeftoverBoxes", StringComparison.Ordinal)).Select(f => f.Name).OrderBy(x => x, StringComparer.Ordinal).ToList();
    int sweepCalls = files.Sum(f => Count(f.Code, "SweepOnce("));
    int findCalls = files.Sum(f => Count(f.Code, "LeftoverBoxes.Find(") + Count(f.Code, ".IsLeftover(") + Count(f.Code, "HoldsNothing("));
    Check("D (round 11, 59.72) of all " + files.Count + " source files, exactly MainWindow.xaml.cs and LeftoverBoxes.cs name the leftover boxes; SweepOnce( occurs twice (its definition and the window's one call); the leftover test (Find, IsLeftover, HoldsNothing) is called only inside LeftoverBoxes.cs and defined in RtfPlainText.cs - so no page load, sync merge, export loop or tree click can remove an empty box",
          files.Count > 50 && knowsLeftover.SequenceEqual(new[] { "LeftoverBoxes.cs", "MainWindow.xaml.cs" }) && sweepCalls == 2 && findCalls == 2,
          $"files {files.Count}: [{string.Join(", ", knowsLeftover)}], SweepOnce( {sweepCalls}, test mentions {findCalls}");
}
Pin("(round 11, 59.72) the window sweeps a library the first time it opens it, BEFORE the op-log shadow is primed, and saves at once when it did: after the failed-load gate and the settings, before SyncLog.Initialize, before saving is enabled, the save right after - then the rest of startup",
    mw, "private async Task BeginLibraryLoadAsync()",
    "if (LibraryStore.LoadFailed)", "LibraryStore.AdoptInPlace(_library, loaded);", "LibraryStore.ApplySettings(_library);",
    "bool swept = RunEmptyBoxSweep();", "SyncLog.Initialize(_library);", "LibraryStore.EnableSaving();",
    "if (swept) LibraryStore.Save(_library);", "FinishStartup();");
Exact("(round 11, 59.72) the window's sweep is EXACTLY this: LeftoverBoxes.SweepOnce over the library with the log written beside it (removed-empty-boxes.log, never crash.log), whether it ran returned, and a failure never stops the library from opening",
    mw, "private bool RunEmptyBoxSweep()",
    @"private bool RunEmptyBoxSweep()
    {
        try
        {
            var r = LeftoverBoxes.SweepOnce(_library, DateTime.Now,
                lines => System.IO.File.AppendAllLines(System.IO.Path.Combine(LibraryStore.Dir, ""removed-empty-boxes.log""), lines));
            return r.Ran;
        }
        catch { return false; }
    }");
Check("D (round 11, 59.72) the window's sweep is called from one place (the library load) and nowhere else - not the sync merge, not a page switch, not an export",
      Count(mw, "RunEmptyBoxSweep(") == 2 && Count(mw, "LeftoverBoxes.") == 1, $"RunEmptyBoxSweep {Count(mw, "RunEmptyBoxSweep(")}, LeftoverBoxes. {Count(mw, "LeftoverBoxes.")}");
{
    var libStore = CodeOf("src", "Quill", "Services", "LibraryStore.cs");
    Check("D (round 11, 59.72) the record is part of the library file and not a setting: LibraryStore mirrors no 'EmptyBoxSweepDone' to settings.json (a stale settings file must not unset it), and Library carries it as a plain property that is written only when true",
          Count(libStore, "EmptyBoxSweepDone") == 0
          && Count(CodeOf("src", "Quill", "Models", "NoteModels.cs"), "[JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]publicboolEmptyBoxSweepDone{get;set;}") == 1);
}
Pin("(round 10, 59.68) the first launch of a library: the pens are SEEDED (PenSeeding.Seed: the first-run pens, Ink first, THEN the one-time Oil seed) in FinishStartup, and the pen the launch selects is Pens[0]",
    mw, "private void FinishStartup()", "SeedPens();", "ApplyPreset(_library.Pens[0]);");
Pin("(round 10, 59.68) SeedPens is PenSeeding.Seed over the library - nothing seeds Oil ahead of the first-run pens any more",
    mw, "private void SeedPens()", "PenSeeding.Seed(_library);");
Check("D (round 10, 59.68) the Oil seed lives in PenSeeding only: OilBrush.SeedOilPreset is gone and nothing in the window seeds a pen by itself",
      Count(mw, "SeedOilPreset") == 0 && Count(mw, "_library.Pens.AddRange(") == 0 && Count(mw, "SeedPens()") == 2,
      $"SeedOilPreset {Count(mw, "SeedOilPreset")}, AddRange {Count(mw, "_library.Pens.AddRange(")}, SeedPens() {Count(mw, "SeedPens()")}");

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
