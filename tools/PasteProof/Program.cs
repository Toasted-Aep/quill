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
// picture - a read of the mark that FAILED was taken for "not ours". The loop in
// MainWindow.ClipboardIsOwnCanvasCopyAsync is modelled here with the SHIPPED
// decisions (CanvasCopyMark.ShouldRetry and RetryDelayMs); the loop itself is
// pinned in part D, which runs nothing. A script is what each successive read
// of the clipboard returns.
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
    "switch (PasteRoute.ForAccelerator(TextBoxFocused, Surface.HasPendingText, clip, OtherTextInputFocused))",
    "case PasteAction.TextIntoBox: args.Handled = true; _ = PasteTextIntoBoxAsync(null, clip, plain: false); return;",
    "case PasteAction.TextIntoNewBox: args.Handled = true; _ = PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(null, Surface.PointerWorld, Surface.ViewCentreWorld)); return;",
    "case PasteAction.NothingToPaste: args.Handled = true; ShowStatus(\"Nothing to paste.\"); return;",
    "default: args.Handled = false; return;");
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
    "case PasteAction.CanvasImage: e.Handled = true; _ = PasteImageAsync(); return;",
    "case PasteAction.TextIntoBox: e.Handled = true; _ = PasteTextIntoBoxAsync(box, clip, plain); return;",
    "case PasteAction.Swallow: e.Handled = true; return;");
Pin("the plain chord is read from the PastePlain binding, with Ctrl, Shift and Alt each read",
    mw, "private bool PlainPasteChordHeld()",
    "if (Down(VKey.Control)) mods |= VMod.Control;",
    "if (Down(VKey.Shift)) mods |= VMod.Shift;",
    "if (Down(VKey.Menu)) mods |= VMod.Menu;",
    "foreach (var b in EffectiveBinds(KeyPresetId(_library.KeyPreset)))",
    "if (b.Id == \"PastePlain\" && PasteRoute.ChordHeld(Down(b.Key), (int)b.Mods, (int)mods)) return true;");
Pin("the clipboard shape reads a bitmap, text, RTF and HTML, and carries them all",
    mw, "private static ClipboardShape ReadClipboardShape()",
    "hasBitmap = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Bitmap);",
    "hasText = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Text);",
    "hasRtf = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Rtf);",
    "hasHtml = content.Contains(Windows.ApplicationModel.DataTransfer.StandardDataFormats.Html);",
    "hasMark = content.Contains(CanvasCopyMark.Format);",
    "return new ClipboardShape(hasBitmap, hasText, InkSurface.HasCanvasClipboard, hasRtf, hasHtml, hasMark);");
Pin("the one inserter (59.19): the text and the RTF read, then ForText and ONE BoxPaste.Insert",
    mw, "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)",
    "text = await content.GetTextAsync();",
    "rtf = await content.GetRtfAsync();",
    "target = newBoxAt is { } at ? Surface.SpawnTextBoxAt(at) : Surface.HasPendingText ? Surface.MaterializePendingText() : null;",
    "madeHere = true;",
    "await Surface.WhenBoxLoadedAsync(target);",
    "var done = BoxPaste.Insert(target.Document, PasteRoute.ForText(text, clip, plain), text, rtf, _library.DefaultFont, _library.DefaultFontSize);",
    "if (madeHere && done != BoxPasteOutcome.Nothing) Surface.NotePastedNewBox(target);",
    "else if (done == BoxPasteOutcome.Nothing) ShowStatus(\"Could not paste that text.\");");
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
    "DispatcherQueue.TryEnqueue(() => RemovePastedBoxIfUndone(pb));");
Pin("(round 6, 59.42; round 7) the box is taken off through PAGE HISTORY - Undo, with the pasted RTF put back after its flush - only when PasteRoute.PastedBoxUndone says so, 'empty' read by PasteRoute.StoryIsEmpty, and the surface then takes the keyboard (its returned value looked at)",
    ink, "private void RemovePastedBoxIfUndone(PasteBorn pb)",
    "if (!ReferenceEquals(_pasteBorn, pb) || _page == null) return;",
    "empty = PasteRoute.StoryIsEmpty(plain);",
    "canRedo = pb.Box.Document.CanRedo();",
    "UndoManager.PeekUndo is AddTextAction a && ReferenceEquals(a.Text, pb.Text);",
    "if (!PasteRoute.PastedBoxUndone(empty, canRedo, creationOnTop)) return;",
    "_afterUndoFlush = () => pb.Text.Rtf = pb.PastedRtf;", "Undo();",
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
    "if (!TextFlushSafety.ShouldProceed(TextFlushOp.InPageRebuildOrSnapshot, FlushTextsGuarded(stopOnFail: true))) return;", "_afterUndoFlush?.Invoke();", "UndoManager.Undo(_page);");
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
const string plainSig = "private void PastePlainTextAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)";
const string boxSig = "private void OnTextBoxPaste(RichEditBox box, TextControlPasteEventArgs e)";
const string insSig = "private async Task PasteTextIntoBoxAsync(RichEditBox? target, ClipboardShape clip, bool plain, System.Numerics.Vector2? newBoxAt = null)";
Check("D (A8) Ctrl+V's accelerator calls PasteTextIntoBoxAsync exactly twice - once for a pending caret, once for the new box (round 4) - and never names LeaveToBox (round 1's C2 double)",
      CountIn(mw, accelSig, "PasteTextIntoBoxAsync(") == 2 && CountIn(mw, accelSig, "LeaveToBox") == 0 && CountIn(mw, accelSig, "ActiveTextBox") == 0,
      $"{CountIn(mw, accelSig, "PasteTextIntoBoxAsync(")} calls, LeaveToBox named {CountIn(mw, accelSig, "LeaveToBox")}, ActiveTextBox {CountIn(mw, accelSig, "ActiveTextBox")}");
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
const string imgSig = "private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft = null)";
const string pushSig = "private async Task<bool> PushSelectionToClipboardAsync()";
// (The member text includes its signature, so a signature's name and
// parameters are in the lists and the counts.)
Fingerprint("Ctrl+V's accelerator", mw, accelSig,
    "ForAccelerator NewBoxAt PasteImageAsync PasteTextIntoBoxAsync PasteTextIntoBoxAsync ReadClipboardShape ShowStatus privatevoidPasteAccel_Invoked switch",
    ("clip", 4), ("OtherTextInputFocused", 1));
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
    "ForContextMenu NewBoxAt ReadClipboardShape ReclaimMenuBox ShowStatus awaitPasteImageAsync awaitPasteTextIntoBoxAsync awaitPasteTextIntoBoxAsync privateasyncvoidContextPaste switch",
    ("box", 5), ("world", 3), ("clip", 4));
Fingerprint("the one inserter", mw, insSig,
    "Contains Contains ForText GetContent GetRtfAsync GetTextAsync Insert IsLiveTextBox MaterializePendingText NotePastedNewBox ShowStatus ShowStatus ShowStatus SpawnTextBoxAt WhenBoxLoadedAsync elseif if if if if if if if if if privateasyncTaskPasteTextIntoBoxAsync",
    ("target", 8), ("done", 4), ("newBoxAt", 3), ("madeHere", 3));
Fingerprint("every image answer", mw, imgSig,
    "AsRandomAccessStream CanCreateOnActiveLayer Combine Combine Contains Contains CreateAsync CreateAsync CreateDirectory FlushAsync ForImage GetBitmapAsync GetContent "
    + "GetSoftwareBitmapAsync InsertImage InsertImageAt NewGuid OpenReadAsync PasteCanvasAt PasteCanvasAtViewCenter SelectTool SetMouseMode SetSoftwareBitmap "
    + "ShowProblem ShowStatus ShowStatus ShowStatus awaitClipboardIsOwnCanvasCopyAsync if if if if if if if if newFileStream privateasyncTaskPasteImageAsync using",
    ("own", 2), ("worldTopLeft", 3), ("sawMark", 3));
Fingerprint("the canvas copy's clipboard push", mw, pushSig,
    "CaptureSelectionAsync CreateAsync CreateFromStream DataPackage DataPackagePackage Delay FlushAsync InMemoryRandomAccessStream Package Package Payload PushSelectionToClipboardAsync RetryDelayMs SetBitmap SetContent SetData SetPixelData ShouldPush for if if if if if if",
    ("marked", 5), ("token", 4), ("attempt", 4));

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
Pin("the canvas menu's Paste uses ForContextMenu, with the box focused when the menu OPENED (59.19)",
    mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)",
    "var box = ReclaimMenuBox(opened);",
    "bool boxFocused = box != null;",
    "switch (PasteRoute.ForContextMenu(boxFocused, clip))",
    "case PasteAction.TextIntoBox: await PasteTextIntoBoxAsync(box, clip, plain: false); return;",
    "case PasteAction.CanvasImage: await PasteImageAsync(world); return;",
    "case PasteAction.TextIntoNewBox: await PasteTextIntoBoxAsync(null, clip, plain: false, PasteRoute.NewBoxAt(world, null, Surface.ViewCentreWorld)); return;",
    "default: ShowStatus(\"Nothing to paste.\"); return;");
Check("D (round 4, 59.35) the canvas menu pastes the canvas clipboard only through PasteImageAsync(world), which puts it at the CLICK point (PasteCanvasAt(at)), and itself calls PasteCanvasAt nowhere",
      CountIn(mw, "private async void ContextPaste(System.Numerics.Vector2 world, MenuBox? opened)", "PasteCanvasAt") == 0
      && CountIn(mw, "private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft = null)", "PasteCanvasAt(at)") == 1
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
Pin("a canvas copy puts the mark with its token beside the PNG, tries SetContent again while another program holds the clipboard, and says whether it landed (round 6, 59.45)",
    mw, "private async Task<bool> PushSelectionToClipboardAsync()",
    "string? token = InkSurface.CanvasClipboardToken;",
    "dp.SetData(CanvasCopyMark.Format, CanvasCopyMark.Payload(token));",
    "dp.SetBitmap(Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream));",
    "if (!CanvasCopyMark.ShouldPush(markedFirst, cap != null)) return true;",
    "if (token != InkSurface.CanvasClipboardToken) return true;",
    "Windows.ApplicationModel.DataTransfer.Clipboard.SetContent(attempt == 0 ? first : Package(out _)); return true;",
    "int wait = CanvasCopyMark.RetryDelayMs(attempt);",
    "if (wait < 0) return false;",
    "await Task.Delay(wait);");
Pin("(round 6, 59.45) a cut whose copy did not reach the clipboard deletes nothing, on both routes",
    mw, "private async void CutAccel_Invoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)",
    "if (!await PushSelectionToClipboardAsync()) { ShowStatus(ClipboardBusyCut); args.Handled = true; return; }",
    "if (!Surface.DeleteSelection()) { args.Handled = true; return; }");
Pin("(round 6, 59.45) the menu's cut deletes nothing when the copy did not land",
    mw, "private async void ContextCut()",
    "if (!await PushSelectionToClipboardAsync()) { ShowStatus(ClipboardBusyCut); return; }",
    "if (!Surface.DeleteSelection()) return;");
Pin("every image answer reads the mark first, and pastes the canvas clipboard for Quill's own copy",
    mw, "private async Task PasteImageAsync(System.Numerics.Vector2? worldTopLeft = null)",
    "bool own = await ClipboardIsOwnCanvasCopyAsync(content, sawMark);",
    "if (PasteRoute.ForImage(own, InkSurface.HasCanvasClipboard) == PasteAction.CanvasClipboard)",
    "bool pasted = worldTopLeft is { } at ? Surface.PasteCanvasAt(at) : Surface.PasteCanvasAtViewCenter();",
    "return; }",
    "var streamRef = await content.GetBitmapAsync();");
// Round 6 (59.45): the read is a LOOP over single reads, and only a read that
// succeeded and found another token is final. The control restates the old
// one-read member and the pin is run against it.
#if NEGATIVE_MARKBUSY
var markLoop = Code("private static async Task<bool> ClipboardIsOwnCanvasCopyAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, bool shapeSawMark) { "
    + "string? token = InkSurface.CanvasClipboardToken; try { if (token == null || !content.Contains(CanvasCopyMark.Format)) return false; "
    + "object data = await content.GetDataAsync(CanvasCopyMark.Format); return CanvasCopyMark.IsOurs(data?.ToString(), token); } catch { return false; } }");
#else
var markLoop = mw;
#endif
Pin("(round 6, 59.45) a read of the mark that failed is tried again, with a fresh view of the clipboard, by CanvasCopyMark.ShouldRetry and RetryDelayMs - not taken for 'not ours'",
    markLoop, "private static async Task<bool> ClipboardIsOwnCanvasCopyAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, bool shapeSawMark)",
    "string? token = InkSurface.CanvasClipboardToken;",
    "if (token == null) return false;",
    "var read = await ReadMarkAsync(content, token);",
    "if (!CanvasCopyMark.ShouldRetry(read, shapeSawMark)) return read == CanvasCopyMark.MarkRead.Ours;",
    "int wait = CanvasCopyMark.RetryDelayMs(attempt);",
    "if (wait < 0) return false;",
    "await Task.Delay(wait);",
    "content = Windows.ApplicationModel.DataTransfer.Clipboard.GetContent();");
Pin("(round 6, 59.45) one read of the mark: no mark, the token judged by CanvasCopyMark.Judge, and a read that threw is Busy - never 'not ours'",
    mw, "private static async Task<CanvasCopyMark.MarkRead> ReadMarkAsync(Windows.ApplicationModel.DataTransfer.DataPackageView content, string token)",
    "if (!content.Contains(CanvasCopyMark.Format)) return CanvasCopyMark.MarkRead.NoMark;",
    "object data = await content.GetDataAsync(CanvasCopyMark.Format);",
    "return CanvasCopyMark.Judge(true, mark, token);",
    "catch { return CanvasCopyMark.MarkRead.Busy; }");
Check("D (A4) CopySelection makes a fresh token each time it fills the canvas clipboard (both branches)",
      CountIn(ink, "public bool CopySelection()", "CanvasClipboardToken=Services.CanvasCopyMark.NewToken();") == 2,
      CountIn(ink, "public bool CopySelection()", "CanvasClipboardToken=Services.CanvasCopyMark.NewToken();").ToString());
Check("D (A4) nothing else sets the token", Count(ink, "CanvasClipboardToken=") == 2 && Count(mw, "CanvasClipboardToken=") == 0);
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
