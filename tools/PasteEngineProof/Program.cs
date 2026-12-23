// CONCEPTS-REF 59.19 - THE PASTE, AGAINST THE ENGINE QUILL SHIPS.
//
// tools/PasteProof proves the DECISIONS (PasteRoute) against a model in which
// "the text went in" is assumed. That is how round 2 passed 1824 scenarios
// while the engine put a picture in the box. This tool runs the code that
// INSERTS and asks the engine what happened.
//
//   LINKED   - src/Quill/Services/BoxPaste.cs (the one inserter
//              MainWindow.PasteTextIntoBoxAsync calls), MarkdownRtf.cs and
//              PasteRoute.cs, compiled as the app compiles them.
//   ENGINE   - WinUIEdit.dll, the RichEdit build every RichEditBox runs on,
//              reached through Microsoft.UI.Text, hosted by a MESSAGE-ONLY
//              window (never shown, never focused, given no input).
//   COMPARED - RichEdit's OWN paste: a System.Windows.Forms.DataObject handed
//              straight to IRichEditOle::ImportDataObject, the import
//              Selection.Paste runs on the clipboard's data object. The
//              system clipboard is never read or written.
//   NOT SEEN - everything XAML adds: the template, focus, key routing, the
//              real clipboard, and MainWindow's glue (tools/PasteProof part
//              D pins it; the screen run is the wiring gate).
//
// Part A  the engine is Quill's, and the premise: RichEdit's own paste takes
//         a bitmap over text when there is no RTF.
// Part B  (A1) text beside a bitmap goes in as TEXT.
// Part C  (A2) HTML + real markdown converts; HTML + ordinary text is words
//         in the box's format; RTF keeps its own formatting.
// Part D  (A3) markdown blocks: every line keeps its format, the last
//         included; a block mid-line gets lines of its own; the user's line
//         is never bulleted; inline marks stay inline; the caret and what is
//         typed next.
// Part E  (A7) plain paste never overwrites, even in overtype.
// Part F  exactly once, nothing dropped: a sweep of words x positions x
//         overtype, and the RTF path against RichEdit's own RTF import.
// Part G  (round 4) one Undo gives the box back exactly - the story, every
//         paragraph's and every character's format - and a second Undo
//         undoes exactly the edit before the paste: every block shape at
//         every position (empty box, new box, empty line mid-box, the final
//         paragraph, after a user's bullet, selections), and every other
//         kind of paste at the same positions.
// Part H  (round 4) an RTF that is empty, not RTF, or inserts nothing: the
//         words instead, or outcome Nothing - never the raw payload. (F3,
//         round 4: the caret after an RTF paste is where RichEdit's own RTF
//         paste leaves it.) Round 5 (59.38): the engine's own verdict on a
//         table of RTF-shaped payloads, and PasteRoute.IsRtf equal to it on
//         every one ({\rtf, {\rtfx some words, {\rtf2 words}, {\rtf some code
//         in text} are literal text to the engine); one Undo after each
//         fallback.
// Part J  (round 6, screen run 29 step 6, TODO 8.20) what is SAVED after an
//         Undo is what the box shows: the flush InkSurface runs per box
//         (TextTrim.FlushBox, linked) replayed across a paste, the autosave
//         after it, the Undo, the autosave after that, the close, a Redo -
//         the model's text, loaded back, equals the box's, and a box back at
//         the document it was reached with gets its pre-edit text back
//         byte for byte (stored run colours kept, nothing re-serialised).
//         ROUND 7 (the round 6 review's P1 to P4): that restore never writes
//         an EMPTY or OLDER text over a box that shows something else - a new
//         box whose model is empty at its first write and whose words were in
//         it before it was reached (the Text tool's first key, a paste), two
//         writes between the reach and the return, paste then type then two
//         Undos, two typed characters deleted - and when the remembered text is
//         not what the box shows the box's own serialisation is written.
// Part M  (round 10, 59.68) which SAVED boxes a page load removes: RtfPlainText.HoldsNothing
//         asked of the RTF the shipped flush stores for the states the real engine leaves a
//         box in - the old bug's emptied box, a box of one space, a tab or a blank line, a box
//         with words
// Part L  (round 8, 59.61, screen run 30 step 1 h2) the empty box a release would save
//         as an invisible element: which boxes a release discards
// Part K  (round 6, the owner's ruling of 2026-10-05, screen run 29 step 16)
//         ONE Ctrl+Z after text pasted as a NEW box removes the whole box: the
//         facts the removal rests on, on the engine - the control's own undo
//         leaves a new box EMPTY with the undone paste still to REDO (a box a
//         user empties by hand has nothing to redo), the same after typing
//         over the paste, and the RTF taken after the paste is what a Redo
//         brings back. The decision is PasteRoute.PastedBoxUndone. ROUND 7
//         (the review's M8): "empty" is asked of a REAL emptied story with
//         PasteRoute.StoryIsEmpty, the sense the LostFocus discard uses - an
//         emptied RichEdit story still holds its final paragraph mark, so a
//         test for a zero length would never remove the box (K7).
// Part I  (round 4, the owner's "Stale canvas copy" ruling) a NEW box made
//         for pasted text: what each kind of text leaves in an empty box that
//         has only the story's final paragraph, with the caret in the box's
//         default format as SpawnTextBox sets it - the story, every
//         paragraph's format, the caret, what is typed next, no picture - and
//         one Undo gives the empty box back exactly. The XAML box,
//         SpawnTextBox itself and the click point are not here: PasteProof
//         pins them, and the screen run is the wiring gate.
//         CORRECTED (round 7, the round 6 review; 59.35 and 59.42 say it where
//         they stand): this part's box is NOT "exactly as SpawnTextBox leaves
//         it". It is a SETTLED engine document (Lines(true, ("", false)) with
//         the caret's format set), which the app's box is not at the moment a
//         paste meets it - a box just built has not been through its template
//         (40.5, 46.1). Run 29 found the 12 pt heading this model could not
//         show (TODO 8.30). Part I proves what the paste does to a document the
//         engine has settled; nothing in it says what the template does first.
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Text;
using Quill.Services;
using WinForms = System.Windows.Forms;

int rc = 2;
var th = new Thread(() => { rc = Proof.Run(); });
th.SetApartmentState(ApartmentState.STA);
th.Start();
th.Join();
return rc;

// A clipboard as the harness builds it: what Quill's synchronous read would
// report (Shape), the strings Quill's async read would get, and a bitmap.
record Clip(string Name, ClipboardShape Shape, string? Text, string? Rtf = null, string? Html = null, bool Dib = false);

static class Proof
{
    const string Nl = "\r\n";
    const string Font = "Segoe UI";
    const double Size = 16;
    static int _checks, _fails;

    static void Check(string label, bool ok, string detail = "")
    {
        _checks++;
        if (!ok) _fails++;
        Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {label}{(detail.Length > 0 ? "   -- " + detail : "")}");
    }

    // ---------------------------------------------------------------------
    // What the harness pastes WITH. Quill's path, or, under a negative
    // control, ONE pre-fix restatement in its place.
    // ---------------------------------------------------------------------
    static void Paste(RichEditTextDocument d, IntPtr ole, Clip c, bool plain = false)
    {
#if NEGATIVE_PASTE0
        // Round 2 (3829eaf): markdown only for bare text; RTF or HTML, and
        // every other text, through Selection.Paste(0) - RichEdit's own best
        // format import of the clipboard's data object.
        if (!plain && (c.Shape.HasRtf || c.Shape.HasHtml || c.Text == null || !PasteRoute.LooksLikeMarkdown(c.Text)))
        {
            Import(ole, c, 0);
            return;
        }
#endif
#if NEGATIVE_OVERTYPE
        // Round 2's plain paste: Selection.TypeText.
        if (plain) { d.Selection.TypeText(PasteRoute.ForTyping(c.Text!)); return; }
#endif
        var how = PasteRoute.ForText(c.Text, c.Shape, plain);
#if NEGATIVE_HTMLMD
        // Round 2's text rule: any HTML beside the text stops the conversion.
        if (c.Shape.HasHtml && how == TextInsert.Markdown) how = TextInsert.Text;
#endif
#if NEGATIVE_LASTLINE
        if (how == TextInsert.Markdown)
        {
            // Round 2's insert: SetText(FormatRtf, the round-2 conversion),
            // Collapse, the caret format put back.
            var sel = d.Selection;
            var cf = sel.CharacterFormat.GetClone();
            sel.SetText(TextSetOptions.FormatRtf, Round2Convert(c.Text!, Font, Size));
            sel.Collapse(false);
            sel.CharacterFormat.SetClone(cf);
            return;
        }
#elif NEGATIVE_USERLINE
        if (how == TextInsert.Markdown)
        {
            // Round 3's conversion, inserted where the caret is: no line of
            // its own, no merge.
            var sel = d.Selection;
            var cf = sel.CharacterFormat.GetClone();
            sel.SetText(TextSetOptions.FormatRtf, MarkdownRtf.Convert(c.Text!, Font, Size));
            sel.Collapse(false);
            sel.CharacterFormat.SetClone(cf);
            return;
        }
#endif
#if NEGATIVE_UNDOMERGE
        // Round 3's block insert (2cac661), restated: when nothing followed
        // the caret, the block's OWN last mark was deleted first and its
        // format set afterwards on a degenerate range.
        if (how == TextInsert.Markdown && MarkdownRtf.HasBlock(c.Text!)) { Round3Block(d, c.Text!); return; }
#endif
        BoxPaste.Insert(d, how, c.Text, c.Shape.HasRtf ? c.Rtf : null, Font, Size);
    }

    // Part H's paste of a clipboard with RTF (and words, or none): Quill's
    // path, or under RTFRAW round 3's RTF insert restated.
    static BoxPasteOutcome PasteRtf(RichEditTextDocument d, string? words, string rtf)
    {
#if NEGATIVE_RTFRAW
        // Round 3 (2cac661): whatever the payload, SetText(FormatRtf), and
        // the outcome is Rtf unless the engine threw.
        try
        {
            var sel = d.Selection;
            sel.SetText(TextSetOptions.FormatRtf, rtf);
            sel.Collapse(false);
            return BoxPasteOutcome.Rtf;
        }
        catch { }
#elif NEGATIVE_RTFLITERAL
        // Round 4 (76d0de0): IsRtf was only StartsWith("{\rtf"), and a payload
        // the engine took as literal text was never noticed - the box got the
        // raw payload and the words were dropped, outcome Rtf.
        if (rtf.StartsWith(@"{\rtf", StringComparison.Ordinal))
        {
            try
            {
                var sel = d.Selection;
                sel.SetText(TextSetOptions.FormatRtf, rtf);
                if (sel.StartPosition != sel.EndPosition) { sel.Collapse(false); return BoxPasteOutcome.Rtf; }
            }
            catch { }
        }
#endif
        return BoxPaste.Insert(d, PasteRoute.ForText(words, new ClipboardShape(false, words != null, false, true, false)), words, rtf, Font, Size);
    }

#if NEGATIVE_UNDOMERGE
    static void Round3Block(RichEditTextDocument doc, string md)
    {
        doc.BeginUndoGroup();
        try
        {
            var sel = doc.Selection;
            var caretFormat = sel.CharacterFormat.GetClone();
            string rtf = MarkdownRtf.Convert(md, Font, Size);
            if (sel.StartPosition != sel.EndPosition) sel.SetText(TextSetOptions.None, "");
            sel.Collapse(true);
            if (sel.StartPosition > 0 && At(doc, sel.StartPosition - 1) != '\r') { sel.SetText(TextSetOptions.None, "\r"); sel.Collapse(false); }
            int start = sel.StartPosition;
            sel.SetText(TextSetOptions.FormatRtf, rtf);
            int end = sel.EndPosition, caret = end;
            if (!MarkdownRtf.EndsWithLineBreak(md) && end > start && At(doc, end - 1) == '\r')
            {
                caret = end - 1;
                if (At(doc, end) == '\r')
                {
                    var mark = doc.GetRange(end - 1, end);
                    var own = mark.ParagraphFormat.GetClone();
                    mark.SetText(TextSetOptions.None, "");
                    doc.GetRange(end - 1, end - 1).ParagraphFormat.SetClone(own);
                }
            }
            sel.SetRange(caret, caret);
            sel.CharacterFormat.SetClone(caretFormat);
        }
        finally { doc.EndUndoGroup(); }
    }

    static char At(RichEditTextDocument d, int at)
    {
        d.GetRange(at, at + 1).GetText(TextGetOptions.None, out string c);
        return c.Length > 0 ? c[0] : '\0';
    }
#endif

    public static int Run()
    {
        Console.WriteLine("PasteEngineProof - CONCEPTS-REF 59.19");
#if NEGATIVE_PASTE0
        Console.WriteLine("  NEGATIVE CONTROL PASTE0: round 2's Selection.Paste(0) for non-markdown text");
#elif NEGATIVE_LASTLINE
        Console.WriteLine("  NEGATIVE CONTROL LASTLINE: round 2's markdown conversion and insert");
#elif NEGATIVE_USERLINE
        Console.WriteLine("  NEGATIVE CONTROL USERLINE: the block inserted at the caret, no line of its own");
#elif NEGATIVE_OVERTYPE
        Console.WriteLine("  NEGATIVE CONTROL OVERTYPE: round 2's TypeText plain paste");
#elif NEGATIVE_HTMLMD
        Console.WriteLine("  NEGATIVE CONTROL HTMLMD: round 2's text rule (HTML stops markdown)");
#elif NEGATIVE_UNDOMERGE
        Console.WriteLine("  NEGATIVE CONTROL UNDOMERGE: round 3's merge (the block's own mark deleted, the format set after)");
#elif NEGATIVE_RTFRAW
        Console.WriteLine("  NEGATIVE CONTROL RTFRAW: round 3's RTF insert (any payload through SetText(FormatRtf))");
#elif NEGATIVE_STALESAVE
        Console.WriteLine("  NEGATIVE CONTROL STALESAVE: the flush before round 6 (a paste that is undone stays in the model)");
#elif NEGATIVE_EMPTYSAVE
        Console.WriteLine("  NEGATIVE CONTROL EMPTYSAVE: round 6's flush (1019021) - the remembered text goes back whenever the box is at its baseline, an empty one too");
#elif NEGATIVE_BOXHAND
        Console.WriteLine("  NEGATIVE CONTROL BOXHAND: a pasted box is taken off whenever it is empty, undone or emptied by hand");
#elif NEGATIVE_RTFLITERAL
        Console.WriteLine("  NEGATIVE CONTROL RTFLITERAL: round 4's RTF insert (a payload starting {\\rtf is handed to the engine, a literal insert goes unnoticed)");
#endif
        // ---- Part A: the engine is Quill's; the premise ---------------------
        Console.WriteLine("Part A: the engine, and RichEdit's own paste");
        string root = FindRoot();
        string ownDll = Path.Combine(AppContext.BaseDirectory, "WinUIEdit.dll");
        string appDll = Path.Combine(root, @"src\Quill\bin\x64\Debug\net8.0-windows10.0.19041.0\WinUIEdit.dll");
        string ownSha = Sha(ownDll), appSha = File.Exists(appDll) ? Sha(appDll) : "(Quill not built)";
        Check("A1 the WinUIEdit.dll driven here is byte-identical to the one in Quill's own build output",
              File.Exists(appDll) && ownSha == appSha, $"here {ownSha[..16]}, Quill {(appSha.Length >= 16 ? appSha[..16] : appSha)}");
        Engine.Init(ownDll);

        var excelNoRtf = new Clip("text 'A1<TAB>B1' + bitmap, no rich", new(true, true, false), "A1\tB1", Dib: true);
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Import(ole, excelNoRtf, 0);
            Check("A2 PREMISE: RichEdit's own paste (ImportDataObject, format 0) of text + bitmap with no RTF puts a PICTURE in the box and drops the text - why Quill no longer calls Selection.Paste",
                  HasPicture(d) && !Story(d).Contains("A1"), Esc(Story(d)));
        }

        // ---- Part B: A1, text over a bitmap ---------------------------------
        Console.WriteLine("Part B: text beside a bitmap goes in as text (A1)");
        foreach (var c in new[]
        {
            excelNoRtf,
            new Clip("HTML + text 'A1 B1' + bitmap (a browser selection with an image)", new(true, true, false, false, true), "A1 B1",
                     Html: CfHtml("A1 B1<img src=x>"), Dib: true),
            new Clip("two rows + bitmap, no rich", new(true, true, false), "A1\tB1\r\nA2\tB2", Dib: true),
        })
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, c);
            string want = "alpha notes" + PasteRoute.ForTyping(c.Text!);
            string s = Story(d);
            Check($"B1 {c.Name}: the text goes in once, no picture", s.StartsWith(want + "\r", StringComparison.Ordinal) && !HasPicture(d)
                  && Count(s, "A1") == 1, Esc(s));
            Check($"B2 {c.Name}: in the box's own format (12 pt, #282828, not bold)", IsBody(d, 11), Fmt(d, 11));
            Check($"B3 {c.Name}: the caret after the pasted text", Caret(d) == want.Length, $"caret {Caret(d)}, want {want.Length}");
        }
        {
            // A Text-tool caret materialises an EMPTY box; the text goes into it.
            var (d, ole) = Doc(Box(""), 0);
            Paste(d, ole, excelNoRtf);
            Check("B4 (A6) text + bitmap into a freshly materialised box: the text, no picture",
                  Story(d).StartsWith("A1\tB1\r", StringComparison.Ordinal) && !HasPicture(d), Esc(Story(d)));
        }

        // ---- Part C: A2, what HTML and RTF do -------------------------------
        Console.WriteLine("Part C: HTML + markdown converts, HTML + words is words, RTF keeps its formatting (A2)");
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, new Clip("HTML + '**b**'", new(false, true, false, false, true), "**b**", Html: CfHtml("<b>b</b>")));
            Check("C1 HTML + '**b**' (VS Code): converted - 'b' bold, no stars", Story(d).StartsWith("alpha notesb\r", StringComparison.Ordinal)
                  && Bold(d, 11), Esc(Story(d)) + " " + Fmt(d, 11));
        }
        {
            var (d, ole) = Doc(Box(""), 0);
            Paste(d, ole, new Clip("HTML + '# Title\\n- one'", new(false, true, false, false, true), "# Title\n- one", Html: CfHtml("<h1>Title</h1><ul><li>one</li></ul>")));
            var p = Paras(d);
            Check("C2 HTML + '# Title\\n- one' (VS Code): a heading and a bullet", p.Count >= 2 && p[0].Text == "Title" && p[0].Size == 20 && p[0].Bold
                  && p[1].Text == "one" && p[1].List == MarkerType.Bullet, Show(p));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, new Clip("HTML + 'plain words'", new(false, true, false, false, true), "plain words", Html: CfHtml("<i>plain</i> words")));
            Check("C3 HTML + ordinary words: the words, in the box's own format", Story(d).StartsWith("alpha notesplain words\r", StringComparison.Ordinal)
                  && IsBody(d, 11) && IsBody(d, 17), Fmt(d, 11));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            var rtf = @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}";
            Paste(d, ole, new Clip("RTF + '# Heading'", new(false, true, false, true, false), "# Heading", Rtf: rtf));
            Check("C4 RTF whose plain form is '# Heading': the RTF, its own formatting (Arial 10, 'bold' bold), no markdown",
                  Story(d).StartsWith("alpha notesbold word\r", StringComparison.Ordinal) && Bold(d, 11) && Fmt(d, 11).Contains("Arial"), Fmt(d, 11));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, new Clip("'#'", new(false, true, false), "#"));
            Check("C5 a lone '#': one '#', in the box's own format", Story(d).StartsWith("alpha notes#\r", StringComparison.Ordinal) && IsBody(d, 11), Fmt(d, 11));
        }

        // ---- Part D: A3, markdown blocks -------------------------------------
        Console.WriteLine("Part D: markdown blocks keep every line's format and get lines of their own (A3)");
        var md = new ClipboardShape(false, true, false);
        Clip M(string text) => new($"'{Show(text)}'", md, text);

        {
            var (d, ole) = Doc(Box(""), 0);
            int before = Paras(d).Count;
            Paste(d, ole, M("- only"));
            var p = Paras(d);
            Check("D1 '- only' into an empty box: a bullet, and no paragraph added", p[0].Text == "only" && p[0].List == MarkerType.Bullet
                  && p.Count == before, Show(p));
            TypedIsBody(d, "D1");
        }
        {
            var (d, ole) = Doc(Box(""), 0);
            int before = Paras(d).Count;
            Paste(d, ole, M("# Title\n- one"));
            var p = Paras(d);
            Check("D2 '# Title\\n- one' into an empty box: a 20 pt bold heading, then a bullet (the last line)", p[0].Text == "Title" && p[0].Size == 20
                  && p[0].Bold && p[0].List == MarkerType.None && p[1].Text == "one" && p[1].List == MarkerType.Bullet && p.Count == before + 1, Show(p));
            Check("D2b the caret at the end of 'one'", Caret(d) == "Title\rone".Length, $"caret {Caret(d)}");
            TypedIsBody(d, "D2");
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            var p0 = Paras(d);
            Paste(d, ole, M("- a\n- b"));
            var p = Paras(d);
            Check("D3 '- a\\n- b' at the END of 'alpha notes': the user's line untouched, two bullets, no extra empty paragraph",
                  p[0].Text == "alpha notes" && p[0].List == MarkerType.None && p[1].Text == "a" && p[1].List == MarkerType.Bullet
                  && p[2].Text == "b" && p[2].List == MarkerType.Bullet && p.Count == p0.Count + 2, Show(p));
            Check("D3b the caret at the end of 'b'", Caret(d) == "alpha notes\ra\rb".Length, $"caret {Caret(d)}");
            Check("D3c the user's line keeps its format (12 pt #282828, its line spacing)", IsBody(d, 0) && p[0].LineSpacing == p0[0].LineSpacing,
                  Fmt(d, 0) + $" spacing {p0[0].LineSpacing} -> {p[0].LineSpacing}");
            TypedIsBody(d, "D3");
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            int before = Paras(d).Count;
            Paste(d, ole, M("- a\n- b"));
            var p = Paras(d);
            Check("D4 '- a\\n- b' MID-LINE (after 'alpha '): 'alpha ' stays the user's line, the block on its own lines, 'notes' on the line below",
                  p[0].Text == "alpha " && p[0].List == MarkerType.None && p[1].Text == "a" && p[1].List == MarkerType.Bullet
                  && p[2].Text == "b" && p[2].List == MarkerType.Bullet && p[3].Text == "notes" && p[3].List == MarkerType.None
                  && p.Count == before + 3, Show(p));
            Check("D4b the caret at the end of 'b'", Caret(d) == "alpha \ra\rb".Length, $"caret {Caret(d)}");
            Check("D4c both halves of the user's line keep its format", IsBody(d, 0) && IsBody(d, "alpha \ra\rb\r".Length), Fmt(d, 0));
            TypedIsBody(d, "D4");
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            string before = Story(d);
            Paste(d, ole, M("- a\n- b"));
            var undo = TryUndo(d);
            Check("D4d the whole block paste (split, insert, caret) is ONE undo step: one Undo gives the box back as it was",
                  undo == before, Esc(undo ?? "(undo threw)"));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            Paste(d, ole, M("# Title\n- one"));
            var p = Paras(d);
            Check("D5 '# Title\\n- one' mid-line: 'alpha ', a heading, a bullet, 'notes' - the heading and bullet on lines of their own",
                  p[0].Text == "alpha " && p[1].Text == "Title" && p[1].Size == 20 && p[1].Bold && p[2].Text == "one" && p[2].List == MarkerType.Bullet
                  && p[3].Text == "notes" && p[3].List == MarkerType.None && p[0].List == MarkerType.None, Show(p));
            Check("D5b 'alpha' and 'notes' keep the box's character format", IsBody(d, 0) && IsBody(d, "alpha \rTitle\rone\r".Length), Fmt(d, 0));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            int before = Paras(d).Count;
            Paste(d, ole, M("- a\n- b\n"));
            var p = Paras(d);
            // The pasted newline is b's own mark, and the caret goes on the
            // line after it - the (empty) rest of the user's line: +3 marks,
            // the block's leading break and the two the clipboard carried.
            Check("D6 '- a\\n- b\\n' (trailing newline) at the end of 'alpha notes': two bullets, then the rest of the user's line",
                  p[0].Text == "alpha notes" && p[1].List == MarkerType.Bullet && p[2].Text == "b" && p[2].List == MarkerType.Bullet
                  && p[3].Text == "" && p[3].List == MarkerType.None && p.Count == before + 3, Show(p));
            Check("D6b the caret after the pasted newline", Caret(d) == "alpha notes\ra\rb\r".Length, $"caret {Caret(d)}");
        }
        {
            var (d, ole) = Doc(Box(""), 0);
            Paste(d, ole, M("- a\n\n- b"));
            var p = Paras(d);
            Check("D7 '- a\\n\\n- b': bullet, a plain empty line, bullet", p[0].Text == "a" && p[0].List == MarkerType.Bullet && p[1].Text == ""
                  && p[1].List == MarkerType.None && p[2].Text == "b" && p[2].List == MarkerType.Bullet, Show(p));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            d.Selection.SetRange(6, 11);
            int before = Paras(d).Count;
            Paste(d, ole, M("- x"));
            var p = Paras(d);
            Check("D8 '- x' over the selected 'notes': the selection replaced, 'x' a bullet on its own line, 'alpha ' untouched",
                  p[0].Text == "alpha " && p[0].List == MarkerType.None && p[1].Text == "x" && p[1].List == MarkerType.Bullet
                  && !Story(d).Contains("notes") && p.Count == before + 1, Show(p));
        }
        {
            var (d, ole) = Doc(BulletBox("item one"), 4);
            Paste(d, ole, M("# Title"));
            var p = Paras(d);
            Check("D9 '# Title' into the middle of a user's BULLET line: both halves stay bullets, the heading is not one",
                  p[0].Text == "item" && p[0].List == MarkerType.Bullet && p[1].Text == "Title" && p[1].List == MarkerType.None
                  && p[1].Size == 20 && p[2].Text == " one" && p[2].List == MarkerType.Bullet, Show(p));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            int before = Paras(d).Count;
            var spacing = Paras(d)[0].LineSpacing;
            Paste(d, ole, M("**b** and `c`"));
            var p = Paras(d);
            Check("D10 inline '**b** and `c`' mid-line stays INLINE: one line 'alpha b and cnotes', no paragraph added",
                  p[0].Text == "alpha b and cnotes" && p.Count == before && p[0].List == MarkerType.None && p[0].LineSpacing == spacing, Show(p));
            Check("D10b 'b' bold, 'c' Courier New, 'notes' still the box's format", Bold(d, 6) && Fmt(d, 12).Contains("Courier New") && IsBody(d, 13),
                  Fmt(d, 6) + " | " + Fmt(d, 12) + " | " + Fmt(d, 13));
            Check("D10c the caret after 'c'", Caret(d) == "alpha b and c".Length, $"caret {Caret(d)}");
            TypedIsBody(d, "D10");
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 6);
            var spacing = Paras(d)[0].LineSpacing;
            Paste(d, ole, M("**a**\nb"));
            var p = Paras(d);
            Info("D11 inline marks over two lines, mid-line: " + Show(p) + $"; the user's line spacing {spacing} -> {p[0].LineSpacing}");
            Check("D11 inline marks over two lines mid-line: nothing dropped, the user's line is never bulleted and keeps its spacing",
                  Story(d).StartsWith("alpha a\rbnotes\r", StringComparison.Ordinal) && p.All(x => x.List == MarkerType.None)
                  && p[0].LineSpacing == spacing, Esc(Story(d)));
        }

        // ---- Part E: A7, plain paste never overwrites ------------------------
        Console.WriteLine("Part E: plain paste inserts, never overwrites (A7)");
        var plainClip = new ClipboardShape(false, true, false);
        {
            var (d, ole) = Doc(Box("abcdef"), 3);
            d.Selection.Options |= SelectionOptions.Overtype;
            Paste(d, ole, new Clip("'XY'", plainClip, "XY"), plain: true);
            Check("E1 plain 'XY' at 3 of 'abcdef' with OVERTYPE on: 'abcXYdef' (round 2's TypeText gave 'abcXYf')",
                  Story(d).StartsWith("abcXYdef\r", StringComparison.Ordinal), Esc(Story(d)));
            Check("E1b the caret after 'XY'", Caret(d) == 5, $"caret {Caret(d)}");
        }
        {
            var (d, ole) = Doc(Box("abcdef"), 3);
            Paste(d, ole, new Clip("'L1\\r\\nL2'", plainClip, "L1\r\nL2"), plain: true);
            Check("E2 plain 'L1\\r\\nL2': one paragraph mark per line break", Story(d).StartsWith("abcL1\rL2def\r", StringComparison.Ordinal), Esc(Story(d)));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, new Clip("'# Title'", plainClip, "# Title"), plain: true);
            Check("E3 plain '# Title': the characters, not converted, in the box's format", Story(d).StartsWith("alpha notes# Title\r", StringComparison.Ordinal)
                  && IsBody(d, 11), Esc(Story(d)));
        }
        {
            var (d, ole) = Doc(Box("alpha notes"), 11);
            Paste(d, ole, excelNoRtf, plain: true);
            Check("E4 plain paste of text + bitmap: the text, no picture", Story(d).StartsWith("alpha notesA1\tB1\r", StringComparison.Ordinal) && !HasPicture(d),
                  Esc(Story(d)));
        }

        // ---- Part F: exactly once, nothing dropped ---------------------------
        Console.WriteLine("Part F: exactly once, nothing dropped");
        int sweep = 0, wrong = 0;
        string firstWrong = "";
        foreach (var words in new[] { "y", "!", "#", "plain words", "A1\tB1", "x\r\ny", "a\nb\nc", "\u00E9\u4E2D\uD83D\uDE00", "2 * 3 * 4", "#tag" })
        foreach (bool bitmap in new[] { false, true })
        foreach (bool html in new[] { false, true })
        foreach (bool plain in new[] { false, true })
        foreach (bool over in new[] { false, true })
        foreach (var (s0, e0) in new[] { (0, 0), (3, 3), (6, 6), (11, 11), (6, 11), (0, 11) })
        {
            if (PasteRoute.LooksLikeMarkdown(words)) continue;   // markdown is Part D's
            var c = new Clip(words, new(bitmap, true, false, false, html), words, Html: html ? CfHtml(words) : null, Dib: bitmap);
            var (d, ole) = Doc(Box("alpha notes"), s0);
            d.Selection.SetRange(s0, e0);
            if (over) d.Selection.Options |= SelectionOptions.Overtype;
            string before = Story(d);
            Paste(d, ole, c, plain);
            string want = before[..s0] + PasteRoute.ForTyping(words) + before[e0..];
            sweep++;
            bool ok = Story(d) == want && !HasPicture(d) && Caret(d) == s0 + PasteRoute.ForTyping(words).Length;
            if (!ok && wrong++ == 0) firstWrong = $"'{Show(words)}' bitmap={bitmap} html={html} plain={plain} overtype={over} sel={s0}..{e0}: got {Esc(Story(d))}, want {Esc(want)}, caret {Caret(d)}";
        }
        Check($"F1 words x bitmap x HTML x plain x overtype x caret/selection: the story is exactly the old one with the words once in place of the selection, no picture, the caret after them ({sweep} pastes)",
              wrong == 0, wrong == 0 ? "" : $"{wrong} wrong; first: {firstWrong}");

        foreach (var (name, rtf) in new[]
        {
            ("Excel-like range", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20 A1\tab B1\par}"),
            ("a bold word", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}"),
            ("two paragraphs", @"{\rtf1\ansi{\fonttbl{\f0\froman Times New Roman;}}\f0\fs24 one\par two\par}"),
        })
        {
            var (d1, ole1) = Doc(Box("alpha notes"), 6);
            Paste(d1, ole1, new Clip(name, new(true, true, false, true, false), "plain form", Rtf: rtf, Dib: true));
            var (d2, ole2) = Doc(Box("alpha notes"), 6);
            Import(ole2, new Clip(name, default, "plain form", Rtf: rtf), (ushort)WinForms.DataFormats.GetFormat(WinForms.DataFormats.Rtf).Id);
            Check($"F2 RTF '{name}' + bitmap: Quill's insert gives the story RichEdit's own RTF paste gives, and no picture",
                  Story(d1) == Story(d2) && !HasPicture(d1), $"Quill {Esc(Story(d1))} / RichEdit {Esc(Story(d2))}");
            Check($"F2b RTF '{name}': the same character format at the first pasted character", Fmt(d1, 6) == Fmt(d2, 6), Fmt(d1, 6) + " / " + Fmt(d2, 6));
        }
        {
            // Round 4 (the round 3 review's E9): WHERE the caret ends after an
            // RTF paste - the same place RichEdit's own RTF paste leaves it.
            int n = 0, bad = 0;
            string first = "";
            foreach (var (name, rtf) in new[]
            {
                ("centred, no final \\par", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\pard\qc\f0\fs20 centred}"),
                ("centred + \\par", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\pard\qc\f0\fs20 centred\par}"),
                ("Word-like two paragraphs", @"{\rtf1\ansi\deff0{\fonttbl{\f0\froman Times New Roman;}}\pard\sa200\sl276\slmult1\f0\fs22 one\par\pard\sa200\sl276\slmult1 two\par}"),
                ("bulleted list", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}{\f1\fnil\fcharset2 Symbol;}}\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720\f0\fs20 a\par{\pntext\f1\'B7\tab}b\par}"),
                ("bulleted, no final \\par", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}{\f1\fnil\fcharset2 Symbol;}}\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720\f0\fs20 a}"),
                ("indented", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\pard\li1440\f0\fs20 indented}"),
                ("a browser's colour and bold", @"{\rtf1\ansi\ansicpg1252{\fonttbl{\f0\fswiss Calibri;}}{\colortbl;\red255\green0\blue0;}\pard\f0\fs24\cf1 red {\b bold}\par}"),
            })
            foreach (var (s0, e0) in new[] { (0, 0), (6, 6), (11, 11), (6, 11) })
            {
                var (d1, ole1) = Doc(Box("alpha notes"), s0);
                d1.Selection.SetRange(s0, e0);
                Paste(d1, ole1, new Clip(name, new(false, true, false, true, false), "plain form", Rtf: rtf));
                var (d2, ole2) = Doc(Box("alpha notes"), s0);
                d2.Selection.SetRange(s0, e0);
                Import(ole2, new Clip(name, default, "plain form", Rtf: rtf), (ushort)WinForms.DataFormats.GetFormat(WinForms.DataFormats.Rtf).Id);
                n++;
                if ((Caret(d1) != Caret(d2) || Caret(d1) < 0 || Story(d1) != Story(d2)) && bad++ == 0)
                    first = $"'{name}' at {s0}..{e0}: caret {Caret(d1)} vs RichEdit's {Caret(d2)}, story {Esc(Story(d1))} vs {Esc(Story(d2))}";
            }
            Check($"F3 after an RTF paste the caret sits where RichEdit's own RTF paste leaves it, after the pasted text ({n} pastes: 7 RTFs x caret at start, middle, end, and over a selection)",
                  bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
        }

        // ---- Part H: round 4, an RTF that is not RTF --------------------------
        Console.WriteLine("Part H: an RTF that is empty or not RTF falls back to the words, or reports nothing went in (rounds 4 and 5)");
        // The round 4 review's payloads (59.38) are the last four: the engine
        // inserts each of them as LITERAL text, so round 4's StartsWith("{\rtf")
        // test called them RTF and the box got the raw payload.
        var notRtf = new (string Name, string Bad)[]
        {
            ("words offered as RTF", "not rtf at all"), ("an empty RTF string", ""), ("RTF that holds nothing", @"{\rtf1\ansi }"),
            ("'{\\rtf' alone", @"{\rtf"), ("'{\\rtfx' and words", @"{\rtfx some words"), ("'{\\rtf2' and words", @"{\rtf2 words}"),
            ("'{\\rtf' and code-like text", @"{\rtf some code in text}"),
        };
        foreach (var (name, bad) in notRtf)
        foreach (var (s0, e0) in new[] { (6, 6), (6, 11) })
        {
            {
                var (d, _) = Doc(Box("alpha notes"), s0);
                d.Selection.SetRange(s0, e0);
                string before = Story(d);
                var outcome = PasteRtf(d, "fallback words", bad);
                string want = before[..s0] + "fallback words" + before[e0..];
                Check($"H1 {name} beside the words 'fallback words', {(s0 == e0 ? "at the caret" : "over a selection")}: the WORDS go in once, in the box's format, the caret after them, never the raw payload (outcome {outcome})",
                      outcome == BoxPasteOutcome.FellBackToText && Story(d) == want && IsBody(d, s0) && Caret(d) == s0 + "fallback words".Length
                      && (bad.Length == 0 || !Story(d).Contains(bad)), Esc(Story(d)));
            }
            {
                var (d, _) = Doc(Box("alpha notes"), s0);
                d.Selection.SetRange(s0, e0);
                string before = Story(d);
                var outcome = PasteRtf(d, null, bad);
                // A payload that is not RTF is never handed to the engine, so
                // a selection stays; real RTF that holds nothing has already
                // replaced the selection (inside the paste's one undo step).
                // The engine's rule, by hand: it reads {\rtf1 and nothing else.
                bool handed = bad.StartsWith(@"{\rtf1", StringComparison.Ordinal);
                Check($"H2 {name} and NO words, {(s0 == e0 ? "at the caret" : "over a selection")}: outcome Nothing (Quill then says 'Could not paste that text.'), the payload never inserted",
                      outcome == BoxPasteOutcome.Nothing && Story(d) == (handed ? before[..s0] + before[e0..] : before)
                      && (bad.Length == 0 || !Story(d).Contains(bad)), $"{outcome} {Esc(Story(d))}");
            }
        }
        {
            var (d, _) = Doc(Box("alpha notes"), 11);
            var outcome = PasteRtf(d, "w", @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}");
            Check("H3 real RTF still goes in as RTF (outcome Rtf, its own formatting)", outcome == BoxPasteOutcome.Rtf && Story(d).StartsWith("alpha notesbold word\r", StringComparison.Ordinal)
                  && Bold(d, 11), $"{outcome} {Esc(Story(d))}");
        }
        {
            // H4 (round 5, 59.38): THE ENGINE'S OWN VERDICT on RTF-shaped
            // payloads, read by handing each to SetText(FormatRtf) at a caret:
            // 'literal' = the story grew by exactly the raw payload. Then
            // PasteRoute.IsRtf must say "not RTF" for exactly those, and
            // PasteRoute.InsertedAsLiteral must recognise exactly those.
            var table = new[]
            {
                @"{\rtf", @"{\rtfx some words", @"{\rtf2 words}", @"{\rtf some code in text}", @"{\rtf0 hello}", @"{\rtf-1 hello}", @"{\rtf\ansi hello}", @"{\rtf \ansi hello}",
                @"{\RTF1 hello}", @" {\rtf1 hello}", @"{ \rtf1 hello}", @"{\urtf1 hello}", "x{\\rtf1 hello}", "not rtf at all", @"{\par hello}", @"\rtf1 hello",
                @"{\rtf1}", @"{\rtf1 }", @"{\rtf1", @"{\rtf1\", @"{\rtf1\ansi", @"{\rtf1 hello}", @"{\rtf1hello}", @"{\rtf12 hello}", @"{\rtf1x hello}", @"{\rtf1  hello}",
                @"{\rtf1 unterminated", @"{\rtf1 hello world", @"{\rtf1}}", @"{\rtf1 hello} trailing", "{\\rtf1\n hello}", @"{\rtf1\ansi hello}", @"{\rtf1\ansi\deff0 hello",
                @"{\rtf1\par}", @"{\rtf1{\b hello}}", @"{\rtf1\b hello}", @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}\f0 hello}", @"{\rtf1 {\*\generator X} hello}", @"{\rtf1 {\*\generator X}}",
                @"{\rtf1\ansi\ansicpg1252 {\fonttbl{\f0 A;}}}", @"{\rtf1\ansi{\colortbl;\red1\green1\blue1;}}", "{\\rtf1\\ansié}", @"{\rtf1\bin2147483647 x}", @"{\rtf1\bin99999 x}",
                @"{\rtf1 \u-99999999? x}", @"{\rtf1\ansicpg99999 hello}", @"{\rtf1\*\foo bar hello}", @"{\rtf1{\pict\pngblip 89504e47}}", @"{\rtf1\object\objemb{\*\objclass X}}",
                @"{\rtf1{\field{\*\fldinst HYPERLINK ""x""}{\fldrslt link}}}", "{\\rtf1\0 hello}", "{\\rtf1 hello\0", @"{\rtf1\trowd\cellx1000\intbl a\cell\row}", @"{\rtf1\mac hello}",
                @"{\rtf1\pc hello}", @"{\rtf1\ansi\uc0\u233 x}", @"{\rtf1\ansi\bin0 hello}", @"{\rtf1\ansi\viewkind4\uc1\pard hello}",
                new string('{', 5000) + @"\rtf1 hello", @"{\rtf1" + new string('{', 5000) + " hello", @"{\rtf1 hello" + new string('}', 5000),
            };
            int literal = 0, badRtf = 0, badLit = 0;
            string firstRtf = "", firstLit = "";
            foreach (var p in table)
            {
                var (d, _) = Doc(Box("alpha"), 5);
                int len0 = Story(d).Length;
                d.Selection.SetText(TextSetOptions.FormatRtf, p);
                string after = Story(d);
                string ins = after.Substring(5, Math.Max(0, after.Length - len0));
                // the raw payload, its line breaks as the engine stores them (restated here by hand)
                bool engineLiteral = ins == p.Replace("\r\n", "\r").Replace('\n', '\r');
                if (engineLiteral) literal++;
                if (PasteRoute.IsRtf(p) == engineLiteral && badRtf++ == 0) firstRtf = $"{Esc(p.Length > 40 ? p[..20] : p)}: engine literal={engineLiteral}, IsRtf={PasteRoute.IsRtf(p)}";
                if (PasteRoute.InsertedAsLiteral(ins, p) != engineLiteral && badLit++ == 0) firstLit = $"{Esc(p.Length > 40 ? p[..20] : p)}: engine literal={engineLiteral}, InsertedAsLiteral={PasteRoute.InsertedAsLiteral(ins, p)}";
            }
            Check($"H4a PasteRoute.IsRtf is the engine's own verdict: for each of {table.Length} RTF-shaped payloads ({literal} the engine inserts as literal text, {table.Length - literal} it parses) IsRtf says RTF exactly when the engine parses it",
                  badRtf == 0 && literal > 10 && table.Length - literal > 20, badRtf == 0 ? $"{literal} literal" : $"{badRtf} disagree; first {firstRtf}");
            Check($"H4b PasteRoute.InsertedAsLiteral recognises exactly the payloads the engine took as literal text, and no parsed one ({table.Length} payloads)",
                  badLit == 0, badLit == 0 ? "" : $"{badLit} disagree; first {firstLit}");
        }
        {
            // H5 (round 5): after a fallback, ONE Undo gives the box back
            // exactly and a second Undo undoes the edit before the paste.
            int n = 0, bad = 0;
            string first = "";
            foreach (var (name, p) in notRtf)
            foreach (var (s0, e0) in new[] { (6, 6), (6, 11), (11, 11) })
            {
                var (d, _) = Doc(Box("alpha notes"), 0);
                d.GetRange(s0, s0).SetText(TextSetOptions.None, "zz");
                string a0 = Snap(d);
                d.GetRange(s0, s0 + 2).SetText(TextSetOptions.None, "");
                string a1 = Snap(d);
                d.Selection.SetRange(s0, e0);
                var outcome = PasteRtf(d, "fallback words", p);
                n++;
                d.Undo();
                string u1 = Snap(d);
                d.Undo();
                string u2 = Snap(d);
                if ((outcome != BoxPasteOutcome.FellBackToText || u1 != a1 || u2 != a0) && bad++ == 0)
                    first = $"{name} at {s0}..{e0}: outcome {outcome}, {(u1 != a1 ? "one Undo " + Short(u1) + " want " + Short(a1) : "second Undo " + Short(u2) + " want " + Short(a0))}";
            }
            Check($"H5 an RTF that is not RTF falls back to the words ({n} pastes: 7 payloads x caret, selection, end): ONE Undo gives the box back exactly, a second Undo the edit before it",
                  bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
        }

        // ---- Part G: round 4, one Undo, at every position ----------------------
        // The round 3 review: a block whose last line is a list item, pasted
        // onto an EMPTY line, came back from one Undo as an empty BULLET line,
        // and the next Undo undid the user's previous edit. Every position x
        // every block shape: the user's edit before the paste deletes "zz" at
        // the caret (S0 -> S1), the paste (S1 -> S2), then Undo must give S1
        // exactly - the story, every paragraph's format, every character's
        // format - and a second Undo S0 exactly.
        Console.WriteLine("Part G: one Undo gives the box back exactly, a second Undo the edit before the paste (round 4)");
        var seedA = new List<(string, bool)> { ("alpha notes", false) };
        for (int i = 0; i < 48; i++) seedA.Add(("", false));
        int seedFinal = "alpha notes".Length + 1 + 48;
        var positions = new (string Name, string Rtf, int S, int E)[]
        {
            ("an empty box (an empty line, then the final paragraph)", Lines(false, ("", false)), 0, 0),
            ("a new box (only the story's final paragraph)", Lines(true, ("", false)), 0, 0),
            ("seed box A (run 27), the empty line at offset 12", Lines(false, seedA.ToArray()), 12, 12),
            ("seed box A, its LAST empty line", Lines(false, seedA.ToArray()), seedFinal - 1, seedFinal - 1),
            ("seed box A, the story's final paragraph", Lines(false, seedA.ToArray()), seedFinal, seedFinal),
            ("the empty second line of a two-line box", Lines(false, ("first", false), ("", false), ("", false)), 6, 6),
            ("an empty LAST line (the final paragraph) after 'first'", Lines(true, ("first", false), ("", false)), 6, 6),
            ("the end of a user's bullet line", Lines(false, ("item one", true), ("", false)), 8, 8),
            ("the end of a user's bullet line that is the final paragraph", Lines(true, ("item one", true)), 8, 8),
            ("an empty line after a user's bullet line", Lines(false, ("item one", true), ("", false), ("", false)), 9, 9),
            ("an empty BULLET line after a user's bullet line", Lines(false, ("item one", true), ("", true), ("", false)), 9, 9),
            ("an empty BULLET line that is the final paragraph", Lines(true, ("item one", true), ("", true)), 9, 9),
            ("the end of 'alpha notes'", Lines(false, ("alpha notes", false), ("", false)), 11, 11),
            ("the end of 'alpha notes', the final paragraph", Lines(true, ("alpha notes", false)), 11, 11),
            ("mid-line, after 'alpha '", Lines(false, ("alpha notes", false), ("", false)), 6, 6),
            ("the start of 'alpha notes'", Lines(false, ("alpha notes", false), ("", false)), 0, 0),
            ("the whole line 'alpha notes' selected", Lines(false, ("alpha notes", false), ("", false)), 0, 11),
            ("the whole final line 'alpha notes' selected", Lines(true, ("alpha notes", false)), 0, 11),
            ("Ctrl+A over seed box A", Lines(false, seedA.ToArray()), 0, -1),
            ("'second' selected, the final paragraph", Lines(true, ("first", false), ("second", false)), 6, 12),
        };
        var blocks = new[] { "- only", "# Title", "- a\n- b", "# Title\n- one", "- one\n# Title", "- a\n\n- b", "- only\n", "# Title\r\n- one\r\n", "- a\r\n- b" };
        foreach (var (name, rtf, s, e) in positions)
        {
            int n = 0, badShape = 0, badOne = 0, badTwo = 0;
            string firstShape = "", firstOne = "", firstTwo = "";
            foreach (var text in blocks)
            {
                var (d, ole) = Doc(rtf, 0);
                int end = e < 0 ? Story(d).Length : e;
                d.GetRange(s, s).SetText(TextSetOptions.None, "zz");
                string s0 = Snap(d);
                d.GetRange(s, s + 2).SetText(TextSetOptions.None, "");
                string s1 = Snap(d), before = Story(d);
                d.Selection.SetRange(s, end);
                Paste(d, ole, M(text));
                n++;

                // What the block leaves: the story round 3 specified, the
                // caret after the pasted text, the last line's own format.
                // (a selection that takes in the story's final mark leaves it:
                // the engine never deletes that one)
                string pre = before[..s], rest = before[Math.Min(end, before.Length - 1)..];
                bool split = s > 0 && before[s - 1] != '\r', lf = text.EndsWith('\n');
                var lines = text.Split('\n').Select(l => l.TrimEnd('\r')).ToList();
                if (lf) lines.RemoveAt(lines.Count - 1);
                string joined = string.Join("\r", lines.Select(l => MarkdownRtf.IsListItem(l) ? l[2..] : MarkdownRtf.HeadingLevel(l) > 0 ? l[(MarkdownRtf.HeadingLevel(l) + 1)..] : l));
                bool merged = !lf && rest.StartsWith('\r');
                string want = pre + (split ? "\r" : "") + joined + (merged ? "" : "\r") + rest;
                int caret = (pre + (split ? "\r" : "") + joined).Length + (lf ? 1 : 0);
                var last = lines[^1];
                var lastPara = d.GetRange(caret - (lf ? 2 : 1), caret - (lf ? 2 : 1));
                lastPara.Expand(TextRangeUnit.Paragraph);
                bool lastOk = MarkdownRtf.IsListItem(last) ? lastPara.ParagraphFormat.ListType == MarkerType.Bullet
                            : lastPara.ParagraphFormat.ListType == MarkerType.None && d.GetRange(lastPara.StartPosition, lastPara.StartPosition + 1).CharacterFormat.Size == 20;
                if (!(Story(d) == want && Caret(d) == caret && lastOk) && badShape++ == 0)
                    firstShape = $"{Esc(text)}: story {Esc(Story(d)[..Math.Min(40, Story(d).Length)])} want {Esc(want[..Math.Min(40, want.Length)])}, caret {Caret(d)} want {caret}, last line's format {(lastOk ? "right" : "WRONG")}";

                d.Undo();
                string u1 = Snap(d);
                d.Undo();
                string u2 = Snap(d);
                if (u1 != s1 && badOne++ == 0) firstOne = $"{Esc(text)}: before {Short(s1)} | undone {Short(u1)}";
                if (u2 != s0 && badTwo++ == 0) firstTwo = $"{Esc(text)}: want {Short(s0)} | got {Short(u2)}";
            }
            Check($"G1 at {name}: {n} blocks each give the story round 3 specified, the caret after the pasted text, and the last line its own format",
                  badShape == 0, badShape == 0 ? "" : $"{badShape} wrong; first {firstShape}");
            Check($"G2 at {name}: after each of the {n} blocks ONE Undo gives the box back exactly (story, every paragraph's and every character's format)",
                  badOne == 0, badOne == 0 ? "" : $"{badOne} wrong; first {firstOne}");
            Check($"G3 at {name}: after each of the {n} blocks a SECOND Undo undoes exactly the user's edit before the paste",
                  badTwo == 0, badTwo == 0 ? "" : $"{badTwo} wrong; first {firstTwo}");
        }
        {
            // Every other kind of paste, at the positions that matter: one
            // Undo, then the edit before it.
            var kinds = new (string Name, Clip C, bool Plain)[]
            {
                ("inline markdown '**b** word'", M("**b** word"), false),
                ("words 'plain words'", new Clip("words", new(false, true, false), "plain words"), false),
                ("plain '# Title'", new Clip("plain", new(false, true, false), "# Title"), true),
                ("RTF with a paragraph", new Clip("rtf", new(false, true, false, true, false), "w", Rtf: @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\pard\qc\f0\fs20{\b bold} word\par}"), false),
                ("an RTF the engine takes as literal text, with words (round 5)", new Clip("rtf-literal", new(false, true, false, true, false), "w", Rtf: @"{\rtf some code in text}"), false),
            };
            int n = 0, bad = 0;
            string first = "";
            foreach (var (kname, c, plain) in kinds)
            foreach (var (name, rtf, s, e) in positions)
            {
                var (d, ole) = Doc(rtf, 0);
                int end = e < 0 ? Story(d).Length : e;
                d.GetRange(s, s).SetText(TextSetOptions.None, "zz");
                string s0 = Snap(d);
                d.GetRange(s, s + 2).SetText(TextSetOptions.None, "");
                string s1 = Snap(d);
                d.Selection.SetRange(s, end);
                Paste(d, ole, c, plain);
                n++;
                d.Undo();
                string u1 = Snap(d);
                d.Undo();
                string u2 = Snap(d);
                if ((u1 != s1 || u2 != s0) && bad++ == 0) first = $"{kname} at {name}: {(u1 != s1 ? "one Undo " + Short(u1) + " want " + Short(s1) : "second Undo " + Short(u2) + " want " + Short(s0))}";
            }
            Check($"G4 inline markdown, words, plain and RTF at every position ({n} pastes): one Undo gives the box back exactly, a second the edit before it",
                  bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
        }

        // ---- Part I: round 4, a new box for pasted text ------------------------
        Console.WriteLine("Part I: text pasted with no box makes a new box that holds exactly the text (round 4, owner's ruling)");
        {
            const string newBox = "a new box (only the story's final paragraph)";
            // A new box as InkSurface.SpawnTextBox leaves it: only the story's
            // final paragraph, and the caret's character format set to the
            // box's default - the font and size, and the control's ink.
            (RichEditTextDocument D, IntPtr Ole) NewBox()
            {
                var (nd, nole) = Doc(Lines(true, ("", false)), 0);
                var cf = nd.Selection.CharacterFormat;
                cf.Name = Font;
                cf.Size = (float)Size;
                cf.ForegroundColor = Windows.UI.Color.FromArgb(255, 0x28, 0x28, 0x28);
                return (nd, nole);
            }
            bool IsDefault(RichEditTextDocument nd, int at)
            {
                var cf = nd.GetRange(at, at + 1).CharacterFormat;
                var col = cf.ForegroundColor;
                return cf.Size == (float)Size && cf.Name == Font && cf.Bold != FormatEffect.On && col.R == 0x28 && col.G == 0x28 && col.B == 0x28;
            }
            var cases = new (string Name, Clip C, string Story, int Caret, Func<RichEditTextDocument, string?> Extra)[]
            {
                ("words 'plain words'", new Clip("words", new(false, true, true), "plain words"), "plain words\r", 11,
                    d => Paras(d).Count == 1 && IsDefault(d, 0) && IsDefault(d, 10) ? null : "paragraphs/format " + Show(Paras(d)) + " " + Fmt(d, 0)),
                ("CRLF words", new Clip("words2", new(false, true, true), "line one\r\nline two"), "line one\rline two\r", 17,
                    d => Paras(d).Count == 2 && IsDefault(d, 0) && IsDefault(d, 9) ? null : "paragraphs/format " + Show(Paras(d)) + " " + Fmt(d, 0)),
                ("markdown block '# Title' + two bullets", M("# Title\n- one\n- two"), "Title\rone\rtwo\r", 13,
                    d => { var p = Paras(d); return p.Count == 3 && p[0].Size == 20 && p[0].Bold && p[0].List == MarkerType.None
                        && p[1].List == MarkerType.Bullet && p[2].List == MarkerType.Bullet && p[2].Text == "two" ? null : "paragraphs " + Show(p); }),
                ("markdown '- only'", M("- only"), "only\r", 4,
                    d => { var p = Paras(d); return p.Count == 1 && p[0].List == MarkerType.Bullet ? null : "paragraphs " + Show(p); }),
                ("markdown block with a trailing newline", M("# T\n- x\n"), "T\rx\r\r", 4,
                    d => { var p = Paras(d); return p.Count == 3 && p[0].Size == 20 && p[1].List == MarkerType.Bullet && p[2].List == MarkerType.None
                        && p[2].Text == "" ? null : "paragraphs " + Show(p); }),
                ("inline markdown '**b** word'", M("**b** word"), "b word\r", 6,
                    d => Bold(d, 0) && !Bold(d, 2) && Paras(d).Count == 1 ? null : "format " + Fmt(d, 0) + " / " + Fmt(d, 2)),
                ("RTF with its own bold word", new Clip("rtf", new(false, true, true, true, false), "w", Rtf: @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}"), "bold word\r", 9,
                    d => Bold(d, 0) && !Bold(d, 5) ? null : "format " + Fmt(d, 0) + " / " + Fmt(d, 5)),
            };
            foreach (var (name, c, story, caret, extra) in cases)
            {
                var (d, ole) = NewBox();
                string empty = Snap(d);
                Paste(d, ole, c);
                string bad = Story(d) != story ? $"story {Esc(Story(d))} want {Esc(story)}"
                           : Caret(d) != caret ? $"caret {Caret(d)} want {caret}"
                           : HasPicture(d) ? "a picture went in"
                           : extra(d) ?? "";
                Check($"I1 {name} into {newBox}: exactly the text, its formats, the caret after it, no picture", bad.Length == 0, bad);
                d.Undo();
                string u = Snap(d);
                Check($"I2 {name} into {newBox}: one Undo gives the empty box back exactly (story and every format)", u == empty,
                      u == empty ? "" : $"before {Short(empty)} | undone {Short(u)}");
            }
            foreach (var (name, c) in new[] { ("a markdown block", M("# Title\n- one")), ("inline markdown", M("**b** word")), ("plain words", new Clip("words", new(false, true, true), "plain words")) })
            {
                var (d, ole) = NewBox();
                Paste(d, ole, c);
                int at = Caret(d);
                d.Selection.TypeText("q");
                Check($"I3 after {name} into {newBox}, the next typed character has the box's default format", at >= 0 && IsDefault(d, at), at >= 0 ? Fmt(d, at) : "no caret");
            }
        }

        // ---- Part J: round 6, what is saved after an Undo ------------------------
        // Screen run 29, step 6: paste into a focused box, ONE Ctrl+Z (the screen
        // shows the paste undone), and library.json - re-written 0.2 s later and
        // again on a polite close - held the pasted text. TextFlushPolicy's
        // "unedited" test compares the live document with the one the box was
        // reached with; after an Undo they are the same, while the model already
        // held the paste from the autosave in between. Replayed here through the
        // linked TextTrim.FlushBox, in InkSurface's order, on the engine.
        Console.WriteLine("Part J: what is SAVED after an Undo is what the box shows (round 6, 59.41)");
        {
            // The run colours a user chose must survive: a box whose stored RTF has
            // a red run (\\cf2), the shape section 50 protects.
            string red = Box("alpha notes").Replace(@"{\colortbl ;\red40\green40\blue40;}", @"{\colortbl ;\red40\green40\blue40;\red200\green30\blue30;}")
                                         .Replace(@"\cf1\f0\fs24 alpha notes", @"\cf1\f0\fs24 alpha \cf2 notes\cf1 ");
            var seeds = new (string Name, string Rtf, int S, int E)[]
            {
                ("alpha notes, caret after 'alpha '", Box("alpha notes"), 6, 6),
                ("alpha notes, caret at the end", Box("alpha notes"), 11, 11),
                ("alpha notes, 'notes' selected", Box("alpha notes"), 6, 11),
                ("an empty box", Box(""), 0, 0),
                ("seed box A (48 empty lines), the empty line at 12", Lines(false, seedA.ToArray()), 12, 12),
                ("a box with a red run the user chose", red, 6, 6),
            };
            var pastes = new (string Name, Clip C, bool Plain)[]
            {
                ("markdown block '# Title' + a bullet", M("# Title\n- one"), false),
                ("markdown bullets", M("- a\n- b"), false),
                ("inline markdown '**b** word'", M("**b** word"), false),
                ("plain words", new Clip("words", new(false, true, false), "plain words"), false),
                ("plain '# Title' (Paste as plain text)", new Clip("plain", new(false, true, false), "# Title"), true),
                ("RTF with a bold word", new Clip("rtf", new(false, true, false, true, false), "w", Rtf: @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}"), false),
            };
            int n = 0, sameBase = 0, badShown = 0, badBack = 0, badRedo = 0, badFirst = 0;
            string firstShown = "", firstBack = "", firstRedo = "", firstFirst = "";
            foreach (var (sname, srtf, s0, e0) in seeds)
            foreach (var (pname, c, plain) in pastes)
            {
                var b = new Sim(srtf, 0);
                Reach(b);                                            // GotFocus: the reach baseline
                b.D.Selection.SetRange(s0, e0);
                Paste(b.D, b.Ole, c, plain);
                n++;
                string pastedShown = Shown(b);
                Flush(b, false);                                     // the autosave after the paste
                if (Saved(b) != pastedShown && badFirst++ == 0) firstFirst = $"{sname} + {pname}: saved {Esc(Saved(b))} but the box shows {Esc(pastedShown)}";
                b.D.Undo();                                          // ONE Ctrl+Z
                bool back = Rtf(b.D) == b.Baseline;
                if (back) sameBase++;
                Flush(b, false);                                     // the autosave 0.2 s after the undo
                bool ok1 = Saved(b) == Shown(b) && (!back || b.Model == b.Original);
                Flush(b, true);                                      // the polite close, the box still focused
                bool ok2 = Saved(b) == Shown(b) && (!back || b.Model == b.Original);
                if (!(ok1 && ok2) && badBack++ == 0)
                    firstBack = $"{sname} + {pname}: after the undo the box shows {Esc(Shown(b))}, the model holds {Esc(Saved(b))} (back at the baseline: {back}, model == original: {b.Model == b.Original})";
                // Redo: the paste again, saved; then undone and closed again.
                var sim2 = new Sim(srtf, 0);
                Reach(sim2);
                sim2.D.Selection.SetRange(s0, e0);
                Paste(sim2.D, sim2.Ole, c, plain);
                Flush(sim2, false);
                sim2.D.Undo(); Flush(sim2, false);
                sim2.D.Redo(); Flush(sim2, false);
                bool redoOk = Saved(sim2) == Shown(sim2) && Shown(sim2) == pastedShown;
                sim2.D.Undo(); Flush(sim2, true);
                redoOk &= Saved(sim2) == Shown(sim2);
                if (!redoOk && badRedo++ == 0)
                    firstRedo = $"{sname} + {pname}: after redo/undo the box shows {Esc(Shown(sim2))}, the model {Esc(Saved(sim2))}";
                if (Saved(b) != Shown(b) && badShown++ == 0) firstShown = $"{sname} + {pname}: {Esc(Saved(b))} vs {Esc(Shown(b))}";
            }
            Info($"J: after ONE Undo the live serialisation is the reach baseline byte for byte in {sameBase} of {n} pastes");
            Check($"J1 a paste, the autosave after it: the model holds what the box shows ({n} pastes: {seeds.Length} boxes x {pastes.Length} kinds)",
                  badFirst == 0, badFirst == 0 ? "" : $"{badFirst} wrong; first {firstFirst}");
            Check($"J2 the same paste, ONE Undo, the autosave after it and then the close with the box still focused: the model holds what the box shows, and a box back at its reach baseline has its text from before the paste back BYTE FOR BYTE ({n} pastes)",
                  badBack == 0 && badShown == 0, badBack == 0 ? (badShown == 0 ? "" : $"{badShown} wrong; first {firstShown}") : $"{badBack} wrong; first {firstBack}");
            Check($"J3 Redo after the Undo saves the paste again, and one more Undo and a close saves the box as it shows ({n} pastes)",
                  badRedo == 0, badRedo == 0 ? "" : $"{badRedo} wrong; first {firstRedo}");
            Check($"J4 the engine returns the reach baseline byte for byte after one Undo, so the restore is reached on every paste measured here",
                  sameBase == n, $"{sameBase} of {n}");
        }
        {
            // A keystroke typed and deleted again: the same defect without a paste.
            var b = new Sim(Box("alpha notes"), 11);
            Reach(b);
            b.D.Selection.TypeText("q");
            Flush(b, false);
            bool typedSaved = Saved(b).Contains("alpha notesq", StringComparison.Ordinal);
            b.D.Selection.SetRange(11, 12);
            b.D.Selection.SetText(TextSetOptions.None, "");
            Flush(b, false);
            bool back = Rtf(b.D) == b.Baseline;
            Flush(b, true);
            Check("J5 a character typed, saved, then deleted again: the model holds what the box shows (and, back at the baseline, its original text)",
                  typedSaved && Saved(b) == Shown(b) && (!back || b.Model == b.Original), $"typed saved: {typedSaved}, shown {Esc(Shown(b))}, saved {Esc(Saved(b))}, at baseline: {back}");
        }
        {
            // The protections stay: a box that is reached and never edited is never
            // written; an Undo that does NOT reach the baseline (an earlier edit of
            // the user's) stores what the box shows; a second edit is remembered afresh.
            var b = new Sim(Box("alpha notes"), 11);
            Reach(b);
            var o1 = Flush(b, false); var o2 = Flush(b, false); var o3 = Flush(b, true);
            Check("J6 section 50 is intact: a box reached and never edited is not written by any flush, and nothing is remembered for it",
                  o1 == TextTrim.FlushOutcome.NotWritten && o2 == TextTrim.FlushOutcome.NotWritten && o3 == TextTrim.FlushOutcome.NotWritten
                  && b.Model == b.Original && b.Before == null, $"{o1} {o2} {o3}");

            var c2 = new Sim(Box("alpha notes"), 11);
            Reach(c2);
            c2.D.Selection.TypeText("zz");                            // the user's earlier edit
            Flush(c2, false);
            Paste(c2.D, c2.Ole, M("- a\n- b"));
            Flush(c2, false);
            c2.D.Undo();                                              // the paste undone; 'zz' stays
            var oz = Flush(c2, false);
            Check("J7 an Undo that does not reach the reach baseline (an earlier edit of the user's stays): the flush writes what the box shows, and the earlier edit is in it",
                  oz == TextTrim.FlushOutcome.Written && Saved(c2) == Shown(c2) && Shown(c2).Contains("zz", StringComparison.Ordinal) && !Saved(c2).Contains("a\rb", StringComparison.Ordinal),
                  $"{oz}, saved {Esc(Saved(c2))}");

            var d2 = new Sim(Box("alpha notes"), 6);
            Reach(d2);
            Paste(d2.D, d2.Ole, M("**b** word")); Flush(d2, false);
            d2.D.Undo(); var or1 = Flush(d2, false);
            Paste(d2.D, d2.Ole, M("- x\n- y")); Flush(d2, false);
            d2.D.Undo(); var or2 = Flush(d2, true);
            Check("J8 after a restore the next edit is remembered afresh: paste, undo, paste again, undo - the model is the original both times",
                  or1 == TextTrim.FlushOutcome.Restored && or2 == TextTrim.FlushOutcome.Restored && d2.Model == d2.Original && Saved(d2) == Shown(d2),
                  $"{or1}, {or2}, model == original: {d2.Model == d2.Original}");
        }

        // ---- Part J, round 7: the round 6 review's P1 to P4 ------------------------
        // Round 6 remembered the model's text from before the first write and put
        // it back whenever the box returned to its reach baseline. For a NEW box
        // that text is EMPTY (TextElement.Rtf defaults to ""), and the box has its
        // words in it before GotFocus lands: SpawnTextBox(at, "k") focuses and
        // types "k" in one pass, a pasted box has its paste in before it is first
        // reached. Back at that baseline the restore wrote "" over a box showing
        // "k". The invariant now: what is written is what the box shows.
        Console.WriteLine("Part J (round 7): what is written is what the box shows - never an empty or an older text (the round 6 review's P1 to P4)");
        {
            var firsts = new (string Name, Action<Sim> Make)[]
            {
                ("the Text tool's first key 'k'", s => s.D.Selection.TypeText("k")),
                ("pasted plain words", s => Paste(s.D, s.Ole, new Clip("words", new(false, true, false), "pasted words"))),
                ("a pasted markdown block", s => Paste(s.D, s.Ole, M("# Title\n- one"))),
            };
            int n = 0, atBase = 0, bad = 0, emptied = 0, restored = 0, merged = 0, mergedOther = 0;
            string first = "";
            foreach (var (fname, make) in firsts)
            foreach (int writes in new[] { 1, 2, 3 })
            foreach (bool byUndo in new[] { false, true })
            {
                var b = new Sim(Lines(true, ("", false)), 0);
                b.Model = ""; b.Original = "";                       // a new box: nothing stored yet
                make(b);                                              // the words are in BEFORE the reach
                string words = Shown(b);
                Reach(b);
                n++;
                string err = "";
                void Look(string where)
                {
                    if (Saved(b).Length == 0 && Shown(b).Length > 0) emptied++;
                    if (err.Length == 0 && Saved(b) != Shown(b)) err = $"{where}: the box shows {Esc(Shown(b))}, the model holds {Esc(Saved(b))}";
                }
                Flush(b, false); Look("the autosave after the words went in");
                int at = Caret(b.D);
                for (int i = 0; i < writes; i++)
                {
                    b.D.Selection.TypeText(i == 0 ? "e" : "y");
                    Flush(b, false); Look($"the autosave after typing character {i + 1}");
                }
                if (byUndo) { for (int g = 0; g < writes + 3 && Shown(b) != words; g++) b.D.Undo(); }
                else { b.D.Selection.SetRange(at, at + writes); b.D.Selection.SetText(TextSetOptions.None, ""); }
                // The engine joins consecutive typing into ONE undo group: an Undo after the Text
                // tool's 'k' and the typed 'ey' takes all three, and the box is EMPTY (not at its
                // baseline). That is the engine's, and the invariant must hold for it too, so such a
                // scenario is counted and still looked at after every flush.
                bool wentPast = byUndo && Shown(b).Length == 0 && words.Length > 0;
                if (wentPast) { merged++; if (!fname.StartsWith("the Text tool", StringComparison.Ordinal)) mergedOther++; }
                if (Rtf(b.D) == b.Baseline) atBase++;
                var o1 = Flush(b, false); Look("the autosave after the box is back at its baseline");
                if (o1 == TextTrim.FlushOutcome.Restored) restored++;
                Flush(b, true); Look("the close with the box still focused");
                if (Shown(b) != words && !wentPast) err += " (the harness's box does not show its starting words)";
                if (err.Length > 0 && bad++ == 0) first = $"{fname}, {writes} write(s), {(byUndo ? "Undo" : "deleted by hand")}: {err}";
            }
            Info($"J (round 7): back at the reach baseline byte for byte in {atBase} of {n}; the flush that returned to it wrote in {restored}; an Undo that took the Text tool's typed 'k' with the typing: {merged}");
            Check($"J9 a NEW box (its model empty at the first write) whose words were in it before it was reached: after the first autosave, each of 1 to 3 typed characters, the return to the baseline by hand or by Undo and the close, the model holds what the box shows ({n} scenarios: 3 first texts x 3 write counts x 2 ways back)",
                  bad == 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
            Check($"J10 ... and the model is never the EMPTY string over a box that shows words (counted at every flush of the {n} scenarios)", emptied == 0, $"{emptied} flushes saved nothing over a box that showed words");
            Check($"J11 ... and the box does come back to its baseline byte for byte (every scenario but the Undos that take the Text tool's first key with the typing, which is one engine undo group), and the flush that finds it there writes - so the restore path was the one run",
                  atBase + merged == n && restored == atBase && mergedOther == 0, $"at baseline {atBase}, merged into one undo group {merged} (other kinds {mergedOther}), wrote {restored}, of {n}");
        }
        {
            // P3 and P4 on a box that has stored text: two writes between the reach and
            // the return to the baseline must still give the FIRST pre-edit text back
            // byte for byte (the latest one would be an edited text).
            string redBox = Box("alpha notes").Replace(@"{\colortbl ;\red40\green40\blue40;}", @"{\colortbl ;\red40\green40\blue40;\red200\green30\blue30;}")
                                              .Replace(@"\cf1\f0\fs24 alpha notes", @"\cf1\f0\fs24 alpha \cf2 notes\cf1 ");
            var seeds3 = new (string Name, string Rtf, int At)[]
            {
                ("alpha notes", Box("alpha notes"), 6),
                ("a box with a red run the user chose", redBox, 6),
                ("seed box A (48 empty lines)", Lines(false, seedA.ToArray()), 12),
            };
            var pastes3 = new (string Name, Clip C)[]
            {
                ("a markdown block", M("# Title\n- one")),
                ("plain words", new Clip("words", new(false, true, false), "plain words")),
            };
            int n3 = 0, bad3 = 0, base3 = 0, n4 = 0, bad4 = 0, base4 = 0;
            string f3 = "", f4 = "";
            foreach (var (sname, srtf, s0) in seeds3)
            {
                foreach (var (pname, c) in pastes3)
                {
                    // P3: paste, autosave, type, autosave, Undo, Undo, then the autosave and the close.
                    var b = new Sim(srtf, 0);
                    Reach(b);
                    b.D.Selection.SetRange(s0, s0);
                    Paste(b.D, b.Ole, c);
                    Flush(b, false);
                    b.D.Selection.TypeText("q");
                    Flush(b, false);
                    for (int g = 0; g < 4 && Rtf(b.D) != b.Baseline; g++) b.D.Undo();
                    bool back = Rtf(b.D) == b.Baseline;
                    n3++; if (back) base3++;
                    Flush(b, false); Flush(b, true);
                    if (!(Saved(b) == Shown(b) && back && b.Model == b.Original) && bad3++ == 0)
                        f3 = $"{sname} + {pname}: shows {Esc(Shown(b))}, model {Esc(Saved(b))}, at baseline {back}, model == original {b.Model == b.Original}";
                }
                foreach (bool byUndo in new[] { false, true })
                {
                    // P4: two typed characters, each autosaved, both taken back.
                    var b = new Sim(srtf, 0);
                    Reach(b);
                    b.D.Selection.SetRange(s0, s0);
                    int at = Caret(b.D);
                    b.D.Selection.TypeText("q"); Flush(b, false);
                    b.D.Selection.TypeText("z"); Flush(b, false);
                    if (byUndo) { for (int g = 0; g < 4 && Rtf(b.D) != b.Baseline; g++) b.D.Undo(); }
                    else { b.D.Selection.SetRange(at, at + 2); b.D.Selection.SetText(TextSetOptions.None, ""); }
                    bool back = Rtf(b.D) == b.Baseline;
                    n4++; if (back) base4++;
                    Flush(b, false); Flush(b, true);
                    if (!(Saved(b) == Shown(b) && back && b.Model == b.Original) && bad4++ == 0)
                        f4 = $"{sname}, {(byUndo ? "Undo" : "by hand")}: shows {Esc(Shown(b))}, model {Esc(Saved(b))}, at baseline {back}, model == original {b.Model == b.Original}";
                }
            }
            Check($"J12 paste, autosave, type, autosave, Undo, Undo (two writes between the reach and the return): the box is back at its baseline, the model holds what it shows, and it is the ORIGINAL text byte for byte, run colours kept ({n3} scenarios)",
                  bad3 == 0 && base3 == n3, bad3 == 0 ? $"back at baseline {base3} of {n3}" : $"{bad3} wrong; first {f3}");
            Check($"J13 two typed characters, each autosaved, both taken back by hand or by Undo: the original text byte for byte ({n4} scenarios)",
                  bad4 == 0 && base4 == n4, bad4 == 0 ? $"back at baseline {base4} of {n4}" : $"{bad4} wrong; first {f4}");
        }
        {
            // An OLDER text: the model holds "alpha" but the box was reached showing "alpha notes"
            // (something changed the box between its build and its reach). Back at that baseline
            // the model must not be put back to "alpha".
            var o = new Sim(Box("alpha notes"), 11);
            o.Model = Box("alpha"); o.Original = o.Model;
            Reach(o);
            o.D.Selection.TypeText("q");
            Flush(o, false);
            o.D.Selection.SetRange(11, 12);
            o.D.Selection.SetText(TextSetOptions.None, "");
            bool back = Rtf(o.D) == o.Baseline;
            Flush(o, false); Flush(o, true);
            Check("J14 a box reached showing 'alpha notes' over a model that holds the OLDER 'alpha': a typed and deleted character is saved as 'alpha notes' - the older text is never put back over what the box shows",
                  back && Shown(o) == "alpha notes" && Saved(o) == Shown(o), $"at baseline {back}, shows {Esc(Shown(o))}, model {Esc(Saved(o))}");
        }
        {
            // The two decisions as functions, so a restatement in the harness cannot hide them.
            string a = Box("alpha"), an = Box("alpha notes"), ae = Box("");
            string aExtra = a.Replace(Nl + "}" + Nl, Nl + @"\pard\sl300\slmult1\par" + Nl + "}" + Nl);
            bool ok = true; string why = "";
            void T(string label, bool cond) { if (!cond && ok) { ok = false; why = label; } }
            T("a remembered text that has the box's words", TextFlushPolicy.StoredIsWhatTheBoxShows(a, a));
            T("the words of an RTF that carries one more final paragraph (section 50)", aExtra != a && TextFlushPolicy.StoredIsWhatTheBoxShows(a, aExtra));
            T("an older text is not what the box shows", !TextFlushPolicy.StoredIsWhatTheBoxShows(a, an));
            T("an empty string is never what the box shows, even over an empty box", !TextFlushPolicy.StoredIsWhatTheBoxShows("", ae));
            T("a missing text is never what the box shows", !TextFlushPolicy.StoredIsWhatTheBoxShows(null, an));
            T("nothing remembered: nothing to put back", TextFlushPolicy.StoredToRestore(null, an, an, an) == null);
            T("no baseline: nothing to put back", TextFlushPolicy.StoredToRestore(a, an, null, an) == null);
            T("not at the baseline: nothing to put back", TextFlushPolicy.StoredToRestore(a, an, a, an) == null);
            T("a model that is empty before the first write is never put back: the box's own text is", TextFlushPolicy.StoredToRestore("", a, an, an) == an);
            T("an older text is never put back over a box that shows more: the box's own text is", TextFlushPolicy.StoredToRestore(a, aExtra, an, an) == an);
            T("the pre-edit text that has the box's words is put back, byte for byte", TextFlushPolicy.StoredToRestore(a, an, aExtra, aExtra) == a);
            T("the model already holds what is to be written: nothing", TextFlushPolicy.StoredToRestore(a, a, aExtra, aExtra) == null &&TextFlushPolicy.StoredToRestore("", a, an, an) is { } x0 && TextFlushPolicy.StoredToRestore("", x0, an, an) == null);
            Check("J15 StoredToRestore and StoredIsWhatTheBoxShows as functions (12 cases): an empty or older remembered text is never written over a box that shows something else", ok, why);
        }

        // ---- Part K: round 6, one Ctrl+Z removes a box a paste made ---------------
        Console.WriteLine("Part K: the facts behind 'one Ctrl+Z removes the whole box' (round 6, 59.42)");
        {
            // A new box as InkSurface.SpawnTextBox leaves it (part I's).
            (RichEditTextDocument D, IntPtr Ole) NewBoxK()
            {
                var (nd, nole) = Doc(Lines(true, ("", false)), 0);
                var cf = nd.Selection.CharacterFormat;
                cf.Name = Font;
                cf.Size = (float)Size;
                cf.ForegroundColor = Windows.UI.Color.FromArgb(255, 0x28, 0x28, 0x28);
                return (nd, nole);
            }
            // What InkSurface.RemovePastedBoxIfUndone reads: the box is empty (the
            // test an empty box is discarded by), the control has something to
            // redo, and the box's creation is the last page action (taken as true
            // here: the history is not the engine's).
            bool Removable(RichEditTextDocument d)
            {
                bool empty = PasteRoute.StoryIsEmpty(Story(d));
#if NEGATIVE_BOXHAND
                return empty;
#else
                return PasteRoute.PastedBoxUndone(empty, d.CanRedo(), true);
#endif
            }
            var kinds = new (string Name, Clip C, bool Plain)[]
            {
                ("a markdown block '# Title' + a bullet", M("# Title\n- one"), false),
                ("markdown bullets", M("- a\n- b"), false),
                ("inline markdown", M("**b** word"), false),
                ("plain words", new Clip("words", new(false, true, true), "plain words"), false),
                ("CRLF words", new Clip("words2", new(false, true, true), "line one\r\nline two"), false),
                ("plain '# Title'", new Clip("plain", new(false, true, true), "# Title"), true),
                ("RTF with a bold word", new Clip("rtf", new(false, true, true, true, false), "w", Rtf: @"{\rtf1\ansi{\fonttbl{\f0\fswiss Arial;}}\f0\fs20{\b bold} word}"), false),
            };
            int n = 0, badUndo = 0, badTyped = 0, badHand = 0, badRedo = 0, badFresh = 0;
            string fUndo = "", fTyped = "", fHand = "", fRedo = "", fFresh = "";
            foreach (var (name, c, plain) in kinds)
            {
                n++;
                // (a) a fresh new box, and the box right after the paste: nothing to remove
                var (d, ole) = NewBoxK();
                bool freshRemovable = Removable(d);
                Paste(d, ole, c, plain);
                string pastedStory = Story(d);
                string pastedRtf = Rtf(d);                                  // NotePastedNewBox's snapshot
                if ((freshRemovable || Removable(d)) && badFresh++ == 0) fFresh = $"{name}: removable fresh {freshRemovable}, after the paste {Removable(d)}";
                // (b) ONE Undo: empty, and the paste is waiting in the redo queue
                d.Undo();
                Info($"K probe: {name}: after one Undo canUndo={d.CanUndo()} canRedo={d.CanRedo()}");
                if (!Removable(d) && badUndo++ == 0) fUndo = $"{name}: after one Undo the box shows {Esc(Story(d))}, can redo {d.CanRedo()}";
                // (c) what a Redo brings back: the snapshot, loaded, is the pasted story
                var back = Doc(pastedRtf, 0).Doc;
                if (Story(back).TrimEnd('\r') != pastedStory.TrimEnd('\r') && badRedo++ == 0) fRedo = $"{name}: the snapshot reads {Esc(Story(back))}, the paste left {Esc(pastedStory)}";
                // (d) typed over the paste, then Undo: the typing goes first (not empty), the next Undo empties it
                var (d2, ole2) = NewBoxK();
                Paste(d2, ole2, c, plain);
                d2.Selection.TypeText("q");
                d2.Undo();
                bool afterTyping = Removable(d2);
                d2.Undo();
                if ((afterTyping || !Removable(d2)) && badTyped++ == 0) fTyped = $"{name}: after undoing the typing removable {afterTyping}; after the second Undo {Esc(Story(d2))}, can redo {d2.CanRedo()}";
                // (e) a user empties the box BY HAND: select all, Delete - nothing to redo, not removable
                var (d3, ole3) = NewBoxK();
                Paste(d3, ole3, c, plain);
                d3.Selection.SetRange(0, Story(d3).Length);
                d3.Selection.SetText(TextSetOptions.None, "");
                if (string.IsNullOrWhiteSpace(Story(d3)) && Removable(d3) && badHand++ == 0) fHand = $"{name}: emptied by hand, empty, can redo {d3.CanRedo()}, still removable";
            }
            Check($"K1 a new box, and the same box right after the paste: nothing to remove ({n} kinds of paste)", badFresh == 0, badFresh == 0 ? "" : $"{badFresh} wrong; first {fFresh}");
            Check($"K2 ONE Undo after the paste leaves the new box EMPTY with the paste still in the control's redo queue - the state the box is taken off the page in ({n} kinds of paste)",
                  badUndo == 0, badUndo == 0 ? "" : $"{badUndo} wrong; first {fUndo}");
            Check($"K3 typed over the paste: the first Undo takes the typing (the pasted text is back, nothing removed), the second empties the box and the paste is waiting to be redone ({n} kinds)",
                  badTyped == 0, badTyped == 0 ? "" : $"{badTyped} wrong; first {fTyped}");
            Check($"K4 a box the user EMPTIED BY HAND (select all, Delete) is not taken off: it is empty but there is nothing to redo, so a paste they typed over and deleted does not make the box vanish under their caret ({n} kinds)",
                  badHand == 0, badHand == 0 ? "" : $"{badHand} wrong; first {fHand}");
            Check($"K5 the RTF read right after the paste, loaded into a new box, is the pasted text - what Redo brings back after the box has been taken off ({n} kinds)",
                  badRedo == 0, badRedo == 0 ? "" : $"{badRedo} wrong; first {fRedo}");
            bool table = true;
            foreach (bool e in new[] { false, true })
            foreach (bool r in new[] { false, true })
            foreach (bool top in new[] { false, true })
                table &= PasteRoute.PastedBoxUndone(e, r, top) == (e && r && top);
            Check("K6 PasteRoute.PastedBoxUndone is true exactly when the box is empty, there is something to redo, and the box's creation is the last page action (8 combinations)", table);

            // Round 7 (the round 6 review's M8): "empty" is asked of a REAL emptied story.
            // A RichEdit story that has been emptied still holds its final paragraph mark,
            // so its length is not 0; PasteRoute.StoryIsEmpty (IsNullOrWhiteSpace, the
            // LostFocus discard's own sense) is what reads it as empty. A test for
            // Length == 0 would never remove the pasted box.
            int n7 = 0, zero = 0, notEmpty = 0, handZero = 0, handNotEmpty = 0;
            string f7 = "";
            foreach (var (name, c, plain) in kinds)
            {
                var (d, ole) = NewBoxK();
                Paste(d, ole, c, plain);
                d.Undo();
                string s = Story(d);
                n7++;
                if (s.Length == 0) zero++;
                if (!PasteRoute.StoryIsEmpty(s) && notEmpty++ == 0) f7 = $"{name}: after the Undo the story is {Esc(s)}";
                var (d2, ole2) = NewBoxK();
                Paste(d2, ole2, c, plain);
                d2.Selection.SetRange(0, Story(d2).Length);
                d2.Selection.SetText(TextSetOptions.None, "");
                string s2 = Story(d2);
                if (s2.Length == 0) handZero++;
                if (!PasteRoute.StoryIsEmpty(s2)) handNotEmpty++;
            }
            Check($"K7 a story the control's own Undo emptied (and one the user emptied by hand) is NOT zero-length - it holds its final paragraph mark - and PasteRoute.StoryIsEmpty reads it as empty, as the LostFocus discard does; a test for Length == 0 would never remove the box ({n7} kinds, both ways)",
                  zero == 0 && notEmpty == 0 && handZero == 0 && handNotEmpty == 0,
                  $"zero-length after Undo {zero}, not empty after Undo {notEmpty}, zero-length by hand {handZero}, not empty by hand {handNotEmpty}{(f7.Length > 0 ? "; first " + f7 : "")}");
            Check("K8 StoryIsEmpty as a function: null, empty, only paragraph marks and spaces are empty; any word is not",
                  PasteRoute.StoryIsEmpty(null) && PasteRoute.StoryIsEmpty("") && PasteRoute.StoryIsEmpty("\r") && PasteRoute.StoryIsEmpty("\r\r \r") && !PasteRoute.StoryIsEmpty("a\r") && !PasteRoute.StoryIsEmpty("\rb"));

            // Item 2 (paste-undo): on the real engine, Redo after Undo restores the pasted
            // RTF identically (so ClearPasteBorn keeps _pasteBorn on a redo), while typing
            // new text after emptying (either by hand or after Undo) clears _pasteBorn so
            // Ctrl+Z then Ctrl+Y brings back the typed text, not the old pasted RTF.
            int badRedoRtf = 0, badTypedHand = 0, badTypedUndo = 0, badRoundTrip = 0;
            string fRedoRtf = "", fTypedHand = "", fTypedUndo = "", fRoundTrip = "";
            foreach (var (name, c, plain) in kinds)
            {
                // K9: paste -> Undo -> Redo keeps _pasteBorn (matchesPasted == true)
                var (dr, oler) = NewBoxK();
                Paste(dr, oler, c, plain);
                string pRtf = Rtf(dr);
                dr.Undo();
                bool sawEmptyR = PasteRoute.StoryIsEmpty(Story(dr));
                dr.Redo();
                string afterRedoRtf = Rtf(dr);
                bool matchesR = string.Equals(afterRedoRtf, pRtf, StringComparison.Ordinal);
                if ((!sawEmptyR || !matchesR || PasteRoute.ClearPasteBorn(sawEmptyR, PasteRoute.StoryIsEmpty(Story(dr)), dr.CanRedo(), matchesR)) && badRedoRtf++ == 0)
                    fRedoRtf = $"{name}: sawEmpty={sawEmptyR} matchesRtf={matchesR} canRedo={dr.CanRedo()} len={pRtf.Length}->{afterRedoRtf.Length}";

                // K10a: paste -> select all + Delete -> type new text -> ClearPasteBorn == true -> Undo + Redo keeps typed text
                var (dh, oleh) = NewBoxK();
                Paste(dh, oleh, c, plain);
                string pRtfH = Rtf(dh);
                dh.Selection.SetRange(0, Story(dh).Length);
                dh.Selection.SetText(TextSetOptions.None, "");
                bool sawEmptyH = PasteRoute.StoryIsEmpty(Story(dh));
                dh.Selection.TypeText("new words");
                bool emptyH = PasteRoute.StoryIsEmpty(Story(dh));
                bool matchesH = string.Equals(Rtf(dh), pRtfH, StringComparison.Ordinal);
                if ((!sawEmptyH || !PasteRoute.ClearPasteBorn(sawEmptyH, emptyH, dh.CanRedo(), matchesH)) && badTypedHand++ == 0)
                    fTypedHand = $"{name}: sawEmpty={sawEmptyH} empty={emptyH} canRedo={dh.CanRedo()} matches={matchesH}";
                dh.Undo();
                dh.Redo();
                if (Story(dh).TrimEnd('\r') != "new words" && badRoundTrip++ == 0)
                    fRoundTrip = $"{name} (hand): got {Esc(Story(dh))}";

                // K10b: paste -> Undo (flush failed) -> type new text -> ClearPasteBorn == true -> Undo + Redo keeps typed text
                var (du, oleu) = NewBoxK();
                Paste(du, oleu, c, plain);
                string pRtfU = Rtf(du);
                du.Undo();
                bool sawEmptyU = PasteRoute.StoryIsEmpty(Story(du));
                du.Selection.TypeText("fresh typed");
                bool emptyU = PasteRoute.StoryIsEmpty(Story(du));
                bool matchesU = string.Equals(Rtf(du), pRtfU, StringComparison.Ordinal);
                if ((!sawEmptyU || !PasteRoute.ClearPasteBorn(sawEmptyU, emptyU, du.CanRedo(), matchesU)) && badTypedUndo++ == 0)
                    fTypedUndo = $"{name}: sawEmpty={sawEmptyU} empty={emptyU} canRedo={du.CanRedo()} matches={matchesU}";
                du.Undo();
                du.Redo();
                if (Story(du).TrimEnd('\r') != "fresh typed" && badRoundTrip++ == 0)
                    fRoundTrip = $"{name} (undo): got {Esc(Story(du))}";
            }
            Check($"K9 paste, Undo, Redo on the engine: RTF matches PastedRtf identically so ClearPasteBorn keeps _pasteBorn on a redo ({n} kinds)",
                  badRedoRtf == 0, badRedoRtf == 0 ? "" : $"{badRedoRtf} wrong; first {fRedoRtf}");
            Check($"K10 emptying a pasted box (by hand or via Undo) and typing new text triggers ClearPasteBorn, and Undo then Redo restores the typed text ({n} kinds, both ways)",
                  badTypedHand == 0 && badTypedUndo == 0 && badRoundTrip == 0,
                  $"hand={badTypedHand} ({fTypedHand}), undo={badTypedUndo} ({fTypedUndo}), rt={badRoundTrip} ({fRoundTrip})");
        }

        // ---- Part L: round 8 (59.61), screen run 30 step 1 h2 -----------------------
        // A Text-tool box emptied by ONE Ctrl+Z (the engine joined the tool's first key 'k' and the
        // typing 'ey' into one undo group) and closed while it still had the focus was saved as an
        // empty text element: invisible on the page, counted in it (Texts 2 -> 3), restored on every
        // reopen - because a box's LostFocus discards an empty box and a release (the window
        // closing, a page switch) never raises it. The release now asks
        // PasteRoute.DiscardEmptyOnRelease about every live box. THE RULE: discard a box that is
        // EMPTY NOW and was MADE by this page visit's Text tool or paste; KEEP a pre-existing box
        // the user emptied, and any box that holds anything. The first attempt at this round keyed
        // the rule on "empty when first reached" - and a Text-tool box is reached AFTER its first
        // key is in it (SpawnTextBox focuses and types in one pass; part J's premise), so its
        // baseline is 'k', never empty: that rule would have kept the very box this is for
        // (control RELEASEREACHED).
        //
        // What runs here: the engine (WinUIEdit.dll) produces the states a box is left in, the
        // shipped decision (PasteRoute.DiscardEmptyOnRelease, StoryIsEmpty) is asked about each,
        // and the shipped flush (TextTrim.FlushBox) runs for every box that is NOT discarded. What
        // does not run: InkSurface.DiscardEmptyBoxesOnRelease and MainWindow.SaveNow themselves
        // (pinned in tools/PasteProof part D; the screen run is the wiring gate), and the order in
        // which a real RichEditBox raises GotFocus against SpawnTextBox's TypeText (taken from the
        // source and from run 30 step 1 h, where 'k', 'ey', Backspace twice saved the very file
        // that 'k' alone had saved).
        Console.WriteLine("Part L: an empty box that a release would save as an invisible element (round 8, 59.61)");
        {
            // the release's decision for ONE box, as InkSurface.DiscardEmptyBoxesOnRelease asks it
            bool ReleaseDiscards(Sim b, bool tableCell, bool madeThisVisit)
            {
                string live = Story(b.D);
#if NEGATIVE_RELEASENONE
                return false;                                   // round 7: a release discards nothing
#elif NEGATIVE_RELEASEALL
                return !tableCell && PasteRoute.StoryIsEmpty(live);   // every empty box, a pre-existing one too
#elif NEGATIVE_RELEASEREACHED
                // the first round 8 attempt: empty now AND empty when first reached
                string? reachedPlain = b.Baseline is null ? null : RtfPlainText.Extract(b.Baseline);
                return !tableCell && b.Baseline != null && reachedPlain != null && PasteRoute.StoryIsEmpty(live) && PasteRoute.StoryIsEmpty(reachedPlain);
#else
                return PasteRoute.DiscardEmptyOnRelease(tableCell, madeThisVisit, live);
#endif
            }

            // L1: boxes the Text tool or a paste MADE this visit
            var firsts = new (string Name, Action<Sim> Make)[]
            {
                ("the Text tool's first key 'k'", s => s.D.Selection.TypeText("k")),
                ("pasted plain words", s => Paste(s.D, s.Ole, new Clip("words", new(false, true, false), "pasted words"))),
                ("a pasted markdown block", s => Paste(s.D, s.Ole, M("# Title\n- one"))),
            };
            int n = 0, bad = 0, discarded = 0, keptWords = 0, undoEmptied = 0, textToolUndoEmptied = 0, textToolDiscarded = 0, baselineEmpty = 0; string first = "";
            foreach (var (fname, make) in firsts)
            foreach (int writes in new[] { 0, 1, 2, 3 })
            foreach (string way in new[] { "Undo until empty", "select all + Delete", "left as it is" })
            {
                var b = new Sim(Lines(true, ("", false)), 0);
                b.Model = ""; b.Original = "";                         // a new box: nothing stored yet
                make(b);                                                // the first words are in BEFORE the reach
                Reach(b);
                if (PasteRoute.StoryIsEmpty(RtfPlainText.Extract(b.Baseline!))) baselineEmpty++;
                Flush(b, false);                                        // the autosave after the words went in
                for (int i = 0; i < writes; i++) { b.D.Selection.TypeText(i == 0 ? "e" : "y"); Flush(b, false); }
                int undos = 0;
                if (way == "Undo until empty") { for (; undos < 8 && !PasteRoute.StoryIsEmpty(Story(b.D)); undos++) b.D.Undo(); }
                else if (way == "select all + Delete") { b.D.Selection.SetRange(0, Story(b.D).Length); b.D.Selection.SetText(TextSetOptions.None, ""); }
                Flush(b, false);                                        // the autosave after the box was emptied
                bool shownEmpty = PasteRoute.StoryIsEmpty(Story(b.D));
                if (way == "Undo until empty" && shownEmpty) { undoEmptied++; if (fname.StartsWith("the Text tool", StringComparison.Ordinal) && undos == 1) textToolUndoEmptied++; }
                bool discards = ReleaseDiscards(b, false, true);
                if (way == "Undo until empty" && shownEmpty && fname.StartsWith("the Text tool", StringComparison.Ordinal) && undos == 1 && discards) textToolDiscarded++;
                string err = "";
                if (discards != shownEmpty) err = $"the box shows {Esc(Shown(b))} and the release {(discards ? "discarded" : "kept")} it";
                if (discards) discarded++;
                else
                {
                    Flush(b, true);                                     // the close with the box still focused
                    if (Saved(b) != Shown(b)) err += $"{(err.Length > 0 ? "; " : "")}the box shows {Esc(Shown(b))} but the model holds {Esc(Saved(b))}";
                    if (Shown(b).Length > 0) keptWords++;
                }
                n++;
                if (err.Length > 0 && bad++ == 0) first = $"{fname}, {writes} write(s), {way}: {err}";
            }
            Check($"L1 a box the Text tool or a paste made this visit ({n} scenarios: 3 first texts x 0 to 3 typed characters x 3 ways of ending): the release discards it exactly when it shows nothing, and a box that shows anything is KEPT and saved as it shows (the flush of part J); {discarded} were discarded, {keptWords} kept with words",
                  bad == 0 && discarded > 0 && keptWords > 0, bad == 0 ? "" : $"{bad} wrong; first {first}");
            Check($"L2 the run 30 case itself, on the engine: the Text tool's 'k' and the typing after it taken back by ONE Undo leaves the box EMPTY ({textToolUndoEmptied} scenarios) - and the release discards it",
                  textToolUndoEmptied > 0 && undoEmptied >= textToolUndoEmptied && textToolDiscarded == textToolUndoEmptied,
                  $"{textToolDiscarded} of {textToolUndoEmptied} discarded");
            Check("L3 the premise the first attempt missed: a box whose first words are in before it is reached has a reach baseline that is NOT empty, so 'empty when first reached' never holds for the Text tool's box",
                  baselineEmpty == 0, $"{baselineEmpty} of {firsts.Length * 4 * 3} baselines were empty");

            // L4: boxes that were already on the page when it was loaded
            int n2 = 0, bad2 = 0, wrongDiscard = 0; string first2 = "";
            string red = Box("alpha notes").Replace(@"{\colortbl ;\red40\green40\blue40;}", @"{\colortbl ;\red40\green40\blue40;\red200\green30\blue30;}")
                                         .Replace(@"\cf1\f0\fs24 alpha notes", @"\cf1\f0\fs24 alpha \cf2 notes\cf1 ");
            var seeds = new (string Name, string Rtf)[]
            {
                ("a note 'alpha notes'", Box("alpha notes")),
                ("a note with a red run", red),
                ("a note of 48 empty lines after 'alpha notes' (seed box A)", Lines(false, new[] { ("alpha notes", false) }.Concat(Enumerable.Repeat(("", false), 48)).ToArray())),
            };
            foreach (var (sname, srtf) in seeds)
            foreach (string way in new[] { "select all + Delete", "a paste, then Undo (back to its words)", "left as it is", "a paste, select all + Delete" })
            {
                var b = new Sim(srtf, 0);
                Reach(b);
                if (way.StartsWith("a paste", StringComparison.Ordinal)) Paste(b.D, b.Ole, new Clip("words", new(false, true, false), "pasted words"));
                if (way == "a paste, then Undo (back to its words)") b.D.Undo();
                if (way.EndsWith("select all + Delete", StringComparison.Ordinal)) { b.D.Selection.SetRange(0, Story(b.D).Length); b.D.Selection.SetText(TextSetOptions.None, ""); }
                Flush(b, false);
                bool discards = ReleaseDiscards(b, false, false);       // NOT made this visit: it was on the page when it was loaded
                n2++;
                string err = "";
                if (discards) { wrongDiscard++; err = $"a box that was on the page when it was loaded was discarded (it shows {Esc(Shown(b))})"; }
                else
                {
                    Flush(b, true);
                    if (Saved(b) != Shown(b)) err = $"the box shows {Esc(Shown(b))} but the model holds {Esc(Saved(b))}";
                }
                if (err.Length > 0 && bad2++ == 0) first2 = $"{sname}, {way}: {err}";
            }
            Check($"L4 a PRE-EXISTING box (on the page when it was loaded) is never discarded by a release, emptied by the user or not ({n2} scenarios: 3 notes x 4 ways), and what is saved is what it shows, empty included (59.49): the user emptying what was there is theirs to finish, by leaving the box",
                  bad2 == 0 && wrongDiscard == 0, bad2 == 0 ? "" : $"{bad2} wrong; first {first2}");

            // L5: the decision as a function, by hand
            bool table = true; int rows = 0;
            foreach (bool isCell in new[] { false, true })
            foreach (bool made in new[] { false, true })
            foreach (string? live in new string?[] { null, "", "\r", " \r", "\r\r", "word", "w\r", "\rw" })
            {
                bool want = !isCell && made && live != null && live.All(char.IsWhiteSpace);
                rows++;
                table &= PasteRoute.DiscardEmptyOnRelease(isCell, made, live) == want;
            }
            Check($"L5 DiscardEmptyOnRelease as a function ({rows} rows): a table cell is never discarded; a box not made this visit is never discarded; a box whose text could not be read is never discarded; an empty or whitespace-only story is, as LostFocus reads it; any word keeps it",
                  table);
        }

        // ---- Part M: round 10 (59.68), the owner's ruling of 2026-10-19 ------------------------
        // the completely empty free text boxes the old bug left in saved libraries are what the
        // one-time SWEEP removes (round 11, 59.72: once per library, never on a page load;
        // Models/LeftoverBoxes.cs; tools/Round10Proof runs the whole decision on the models).
        // What only the ENGINE can say is what a box that was emptied (or never filled) is SAVED as,
        // and that the saved RTF of a box holding anything - a space, a tab, a blank line, one word -
        // is told from it. RtfPlainText.HoldsNothing is the shipped test; the RTF is whatever the
        // shipped flush (TextTrim.FlushBox, as part J/L run it) leaves in the model.
        // THE TRUTH it is held to: the engine's story is empty or the one final paragraph mark.
        Console.WriteLine("Part M: which saved boxes the one-time sweep removes, on the engine's own RTF (round 10, 59.68; round 11, 59.72)");
        {
#if NEGATIVE_HOLDSWS
            bool Holds(string rtf) => RtfPlainText.Extract(rtf).Length == 0;    // blanks and blank lines count as empty
#else
            bool Holds(string rtf) => RtfPlainText.HoldsNothing(rtf);
#endif
            var scenarios = new (string Name, Func<Sim> Make, Action<Sim> Edit)[]
            {
                ("a new box nothing was typed in", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; }, b => { }),
                ("the Text tool's 'k' taken back by one Undo", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; },
                    b => { b.D.Selection.TypeText("k"); Reach(b); Flush(b, false); b.D.Undo(); }),
                ("'k' typed and deleted with select all", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; },
                    b => { b.D.Selection.TypeText("k"); Reach(b); Flush(b, false); b.D.Selection.SetRange(0, Story(b.D).Length); b.D.Selection.SetText(TextSetOptions.None, ""); }),
                ("one space typed", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; }, b => { b.D.Selection.TypeText(" "); }),
                ("one tab typed", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; }, b => { b.D.Selection.SetText(TextSetOptions.None, "\t"); }),
                ("Enter pressed in an empty box (a blank line)", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; }, b => { b.D.Selection.SetText(TextSetOptions.None, "\r"); }),
                ("one letter typed", () => { var b = new Sim(Lines(true, ("", false)), 0); b.Model = ""; b.Original = ""; return b; }, b => { b.D.Selection.TypeText("x"); }),
                ("a note 'alpha notes', select all + Delete (a pre-existing box emptied by hand)", () => new Sim(Box("alpha notes"), 0),
                    b => { Reach(b); b.D.Selection.SetRange(0, Story(b.D).Length); b.D.Selection.SetText(TextSetOptions.None, ""); }),
                ("a note 'alpha notes' left as it is", () => new Sim(Box("alpha notes"), 0), b => { Reach(b); }),
                ("seed box A (48 empty lines after 'alpha notes'), select all + Delete",
                    () => new Sim(Lines(false, new[] { ("alpha notes", false) }.Concat(Enumerable.Repeat(("", false), 48)).ToArray()), 0),
                    b => { Reach(b); b.D.Selection.SetRange(0, Story(b.D).Length); b.D.Selection.SetText(TextSetOptions.None, ""); }),
                ("seed box A with its words deleted but its 48 lines left",
                    () => new Sim(Lines(false, new[] { ("alpha notes", false) }.Concat(Enumerable.Repeat(("", false), 48)).ToArray()), 0),
                    b => { Reach(b); b.D.Selection.SetRange(0, 11); b.D.Selection.SetText(TextSetOptions.None, ""); }),
            };
            int n = 0, bad = 0, removed = 0, kept = 0; string first = "";
            foreach (var (name, make, edit) in scenarios)
            {
                var b = make();
                edit(b);
                Flush(b, false);
                Flush(b, true);                                         // the close with the box still focused
                string story = Story(b.D);
                bool truth = story.Length == 0 || story == "\r";
                bool got = Holds(b.Model);
                n++; if (got) removed++; else kept++;
                if (got != truth && bad++ == 0)
                    first = $"{name}: the story is {Esc(story.Length > 40 ? story[..40] : story)}, the saved RTF {(got ? "holds nothing" : "holds something")}, the engine says {(truth ? "nothing" : "something")}";
            }
            Check($"M1 the RTF the shipped flush stores for {n} states the engine leaves a box in: it is told to hold NOTHING exactly when the engine's story is empty or the one final paragraph mark ({removed} such, {kept} not) - a space, a tab, a blank line, one letter and a note with words are NOT leftovers",
                  bad == 0 && removed >= 4 && kept >= 5, bad == 0 ? "" : $"{bad} wrong; first {first}");
        }

        Console.WriteLine();
        Console.WriteLine($"{_checks} checks, {_fails} failed");
        return _fails == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------------
    // Reading the engine back
    // ---------------------------------------------------------------------
    record Para(string Text, MarkerType List, float Size, bool Bold, float LineSpacing);

    static void Info(string s) => Console.WriteLine("  info " + s);

    // ---------------------------------------------------------------------
    // Part J: one box's flush state, as InkSurface carries it
    // ---------------------------------------------------------------------
    sealed class Sim
    {
        public RichEditTextDocument D;
        public IntPtr Ole;
        public string Original, Model;
        public string? Baseline, Refused, Before;
        public Sim(string rtf, int caret) { (D, Ole) = Doc(rtf, caret); Original = rtf; Model = rtf; }
    }

    static string Rtf(RichEditTextDocument d) { d.GetText(TextGetOptions.FormatRtf, out string r); return r; }

    // GotFocus -> NoteTextReached: the document as it stands when the box is reached.
    static void Reach(Sim b) => b.Baseline = Rtf(b.D);

    // InkSurface.FlushTexts' per-box step: reached, not touched; the caller stores toStore.
    static TextTrim.FlushOutcome Flush(Sim b, bool releasing)
    {
#if NEGATIVE_STALESAVE
        var o = TextTrim.FlushBox(b.D, b.Model, true, false, b.Baseline, releasing, ref b.Refused, out _, out string? ts);
#elif NEGATIVE_EMPTYSAVE
        // Round 6 (1019021): the model's text from before the first write is remembered
        // (an empty one too) and put back whenever the live document is the baseline -
        // whatever the box shows. TextFlushPolicy.StoredToRestore's round 6 body, restated.
        var o = TextTrim.FlushBox(b.D, b.Model, true, false, b.Baseline, releasing, ref b.Refused, out string? lv, out string? ts);
        if (o == TextTrim.FlushOutcome.Written || o == TextTrim.FlushOutcome.Trimmed)
            b.Before ??= b.Model ?? string.Empty;
        else if (o == TextTrim.FlushOutcome.NotWritten && lv != null && b.Before != null && b.Baseline != null
                 && string.Equals(b.Baseline, lv, StringComparison.Ordinal) && !string.Equals(b.Model, b.Before, StringComparison.Ordinal))
        {
            ts = b.Before; b.Before = null; o = TextTrim.FlushOutcome.Restored;
        }
#else
        var o = TextTrim.FlushBox(b.D, b.Model, true, false, b.Baseline, releasing, ref b.Refused, ref b.Before, out _, out string? ts);
#endif
        if (ts != null) b.Model = ts;
        return o;
    }

    static string Shown(Sim b) => Story(b.D).TrimEnd('\r');
    static string Saved(Sim b) => Story(Doc(b.Model, 0).Doc).TrimEnd('\r');

    static List<Para> Paras(RichEditTextDocument d)
    {
        var list = new List<Para>();
        var st = d.GetRange(0, 0);
        st.Expand(TextRangeUnit.Story);
        int end = st.EndPosition;
        int at = 0;
        for (int guard = 0; guard < 200 && at < end; guard++)
        {
            var p = d.GetRange(at, at);
            p.Expand(TextRangeUnit.Paragraph);
            p.GetText(TextGetOptions.None, out string t);
            var first = d.GetRange(p.StartPosition, p.StartPosition + 1);
            list.Add(new Para(t.TrimEnd('\r'), p.ParagraphFormat.ListType, first.CharacterFormat.Size,
                              first.CharacterFormat.Bold == FormatEffect.On, p.ParagraphFormat.LineSpacing));
            if (p.EndPosition <= at) break;
            at = p.EndPosition;
        }
        return list;
    }

    static string Show(List<Para> p) => string.Join(" ", p.Take(8).Select(x =>
        $"[{Esc(x.Text)} {x.List}{(x.Size != 12 ? $" {x.Size}pt" : "")}{(x.Bold ? " bold" : "")}]"));
    static string Show(string s) => s.Replace("\r", "\\r").Replace("\n", "\\n").Replace("\t", "\\t");

    static string Story(RichEditTextDocument d)
    {
        var st = d.GetRange(0, 0);
        st.Expand(TextRangeUnit.Story);
        st.GetText(TextGetOptions.None, out string p);
        return p;
    }

    static int Caret(RichEditTextDocument d) => d.Selection.StartPosition == d.Selection.EndPosition ? d.Selection.StartPosition : -1;

    static bool HasPicture(RichEditTextDocument d)
    {
        d.GetText(TextGetOptions.FormatRtf, out string r);
        return r.Contains(@"\pict", StringComparison.Ordinal) || r.Contains(@"\object", StringComparison.Ordinal) || Story(d).Contains('\uFFFC');
    }

    static string Fmt(RichEditTextDocument d, int at)
    {
        var r = d.GetRange(at, at + 1);
        r.GetText(TextGetOptions.None, out string ch);
        var f = r.CharacterFormat;
        var c = f.ForegroundColor;
        return $"{Esc(ch)} {f.Size}pt {(f.Bold == FormatEffect.On ? "bold" : "regular")} #{c.R:X2}{c.G:X2}{c.B:X2} {f.Name}";
    }

    static bool Bold(RichEditTextDocument d, int at) => d.GetRange(at, at + 1).CharacterFormat.Bold == FormatEffect.On;

    // The box's body format: run 26/27's box A (12 pt, #282828, not bold).
    static bool IsBody(RichEditTextDocument d, int at)
    {
        var f = d.GetRange(at, at + 1).CharacterFormat;
        var c = f.ForegroundColor;
        return f.Size == 12 && f.Bold != FormatEffect.On && c.R == 0x28 && c.G == 0x28 && c.B == 0x28;
    }

    // What the user types next: at the caret, in the caret's format.
    static void TypedIsBody(RichEditTextDocument d, string label)
    {
        int at = Caret(d);
        d.Selection.TypeText("q");
        Check($"{label}t the next typed character has the box's body format", at >= 0 && IsBody(d, at), at >= 0 ? Fmt(d, at) : "no caret");
    }

    static string? TryUndo(RichEditTextDocument d)
    {
        try { d.Undo(); return Story(d); } catch { return null; }
    }

    static string Box0Story(string body)
    {
        var (d, _) = Doc(Box(body), 0);
        return Story(d);
    }

    static int Count(string s, string what)
    {
        int n = 0;
        for (int i = s.IndexOf(what, StringComparison.Ordinal); i >= 0; i = s.IndexOf(what, i + what.Length, StringComparison.Ordinal)) n++;
        return n;
    }

    static string Esc(string s) => "\"" + string.Concat(s.Select(c => c switch
    {
        '\r' => "\\r", '\n' => "\\n", '\t' => "\\t",
        _ when c < 32 || c > 126 => $"\\u{(int)c:X4}",
        _ => c.ToString(),
    })) + "\"";

    // ---------------------------------------------------------------------
    // Documents and data objects
    // ---------------------------------------------------------------------
    // Run 26 / 27's box A shape: #282828 body, Segoe UI 12 pt, Quill's spacing.
    static string Box(string body) =>
        @"{\rtf1\fbidis\ansi\ansicpg1252\deff0\nouicompat\deflang2057{\fonttbl{\f0\fnil Segoe UI;}}" + Nl +
        @"{\colortbl ;\red40\green40\blue40;}" + Nl +
        @"{\*\generator Riched20 3.1.0008}\viewkind4\uc1 " + Nl +
        @"\pard\sl300\slmult1\cf1\f0\fs24 " + body + @"\par" + Nl +
        @"\pard\sl300\slmult1\par" + Nl + "}" + Nl;

    // A user's bullet line, as RichEdit writes one.
    static string BulletBox(string body) =>
        @"{\rtf1\fbidis\ansi\ansicpg1252\deff0\nouicompat\deflang2057{\fonttbl{\f0\fnil Segoe UI;}{\f1\fnil\fcharset2 Symbol;}}" + Nl +
        @"{\colortbl ;\red40\green40\blue40;}" + Nl +
        @"{\*\generator Riched20 3.1.0008}\viewkind4\uc1 " + Nl +
        @"\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720\sl300\slmult1\cf1\f0\fs24 " + body + @"\par" + Nl +
        @"\pard\sl300\slmult1\par" + Nl + "}" + Nl;

    // Part G's boxes: each line plain or a user's bullet, as RichEdit writes
    // them; lastIsFinal leaves the last line without \par, so it is the
    // story's final paragraph (a new box is only that paragraph).
    static string Lines(bool lastIsFinal, params (string Text, bool Bullet)[] lines)
    {
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\fbidis\ansi\ansicpg1252\deff0\nouicompat\deflang2057{\fonttbl{\f0\fnil Segoe UI;}{\f1\fnil\fcharset2 Symbol;}}").Append(Nl);
        sb.Append(@"{\colortbl ;\red40\green40\blue40;}").Append(Nl);
        sb.Append(@"{\*\generator Riched20 3.1.0008}\viewkind4\uc1 ").Append(Nl);
        for (int i = 0; i < lines.Length; i++)
        {
            sb.Append(lines[i].Bullet ? @"\pard{\pntext\f1\'B7\tab}{\*\pn\pnlvlblt\pnf1\pnindent0{\pntxtb\'B7}}\fi-360\li720\sl300\slmult1\cf1\f0\fs24 "
                                      : @"\pard\sl300\slmult1\cf1\f0\fs24 ").Append(lines[i].Text);
            if (!(lastIsFinal && i == lines.Length - 1)) sb.Append(@"\par");
            sb.Append(Nl);
        }
        return sb.Append('}').Append(Nl).ToString();
    }

    // Everything Undo must give back: the story, every paragraph's format and
    // every character's format (run-length).
    static string Snap(RichEditTextDocument d)
    {
        var sb = new StringBuilder();
        string s = Story(d);
        sb.Append(Esc(s)).Append(" || ");
        for (int at = 0, guard = 0; at < s.Length && guard < 400; guard++)
        {
            var p = d.GetRange(at, at);
            p.Expand(TextRangeUnit.Paragraph);
            var f = p.ParagraphFormat;
            sb.Append($"[{f.ListType} {f.ListStyle} li{f.LeftIndent} fi{f.FirstLineIndent} ri{f.RightIndent} ls{f.LineSpacing}/{f.LineSpacingRule} sb{f.SpaceBefore} sa{f.SpaceAfter} {f.Alignment}]");
            if (p.EndPosition <= at) break;
            at = p.EndPosition;
        }
        sb.Append(" || ");
        string prev = "";
        for (int i = 0; i < s.Length; i++)
        {
            var c = d.GetRange(i, i + 1).CharacterFormat;
            var col = c.ForegroundColor;
            string k = $"{c.Size}/{(c.Bold == FormatEffect.On ? "b" : "")}{(c.Italic == FormatEffect.On ? "i" : "")}/{c.Name}/{col.R:X2}{col.G:X2}{col.B:X2}";
            if (k != prev) { sb.Append($"@{i}:{k} "); prev = k; }
        }
        return sb.ToString();
    }

    static string Short(string snap) => snap.Length > 300 ? snap[..300] + "..." : snap;

    static (RichEditTextDocument Doc, IntPtr Ole) Doc(string rtf, int caret)
    {
        var (d, ole) = Engine.NewDoc();
        d.SetText(TextSetOptions.FormatRtf, rtf);
        d.Selection.SetRange(caret, caret);
        return (d, ole);
    }

    static void Import(IntPtr ole, Clip c, ushort format)
    {
        var o = new WinForms.DataObject();
        if (c.Rtf != null) o.SetData(WinForms.DataFormats.Rtf, c.Rtf);
        if (c.Html != null) o.SetData(WinForms.DataFormats.Html, c.Html);
        if (c.Text != null) o.SetText(c.Text);
        if (c.Dib) o.SetData(WinForms.DataFormats.Dib, false, new MemoryStream(Dib4x4()));
        IntPtr p = Marshal.GetComInterfaceForObject(o, typeof(System.Runtime.InteropServices.ComTypes.IDataObject));
        try { Marshal.ThrowExceptionForHR(Engine.ImportDataObject(ole, p, format)); }
        finally { Marshal.Release(p); }
    }

    static byte[] Dib4x4()
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(40); w.Write(4); w.Write(4); w.Write((short)1); w.Write((short)32); w.Write(0); w.Write(64);
        w.Write(2835); w.Write(2835); w.Write(0); w.Write(0);
        for (int i = 0; i < 16; i++) w.Write(unchecked((int)0xFF2080C0));
        w.Flush();
        return ms.ToArray();
    }

    static string CfHtml(string fragment)
    {
        string pre = "<html><body><!--StartFragment-->", post = "<!--EndFragment--></body></html>";
        string head = "Version:0.9\r\nStartHTML:0000000000\r\nEndHTML:0000000000\r\nStartFragment:0000000000\r\nEndFragment:0000000000\r\n";
        int sh = Encoding.UTF8.GetByteCount(head);
        int sf = sh + Encoding.UTF8.GetByteCount(pre);
        int ef = sf + Encoding.UTF8.GetByteCount(fragment);
        int eh = ef + Encoding.UTF8.GetByteCount(post);
        head = $"Version:0.9\r\nStartHTML:{sh:D10}\r\nEndHTML:{eh:D10}\r\nStartFragment:{sf:D10}\r\nEndFragment:{ef:D10}\r\n";
        return head + pre + fragment + post;
    }

    static string Sha(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
            if (File.Exists(Path.Combine(dir.FullName, @"src\Quill\Quill.csproj"))) return dir.FullName;
        throw new DirectoryNotFoundException("no src\\Quill\\Quill.csproj above " + AppContext.BaseDirectory);
    }

#if NEGATIVE_LASTLINE
    // MarkdownRtf.Convert as round 2 shipped it (3829eaf): lines SEPARATED by
    // \par, so the last line takes the format of whatever it lands in.
    static string Round2Convert(string md, string font, double defaultFontSize)
    {
        int bodyHalfPts = Math.Max(2, (int)(defaultFontSize * 2));
        var sb = new StringBuilder();
        sb.Append(@"{\rtf1\ansi\ansicpg1252\deff0\deflang1033{\fonttbl{\f0\fnil\fcharset0 ").Append(font)
          .Append(@";}{\f1\fnil\fcharset0 Courier New;}}");
        sb.Append(@"{\colortbl ;\red26\green26\blue26;}");
        sb.Append(@"\viewkind4\uc1\f0\fs").Append(bodyHalfPts).Append(' ');
        var lines = md.Split('\n');
        bool inList = false;
        for (int n = 0; n < lines.Length; n++)
        {
            if (n > 0) sb.Append(@"\par ");
            var line = lines[n].TrimEnd('\r');
            if (string.IsNullOrWhiteSpace(line)) continue;
            bool isList = line.StartsWith("- ", StringComparison.Ordinal) || line.StartsWith("* ", StringComparison.Ordinal);
            if (inList && !isList) sb.Append(@"\pard\sl300\slmult1 ");
            inList = isList;
            if (line.StartsWith("# ", StringComparison.Ordinal)) { sb.Append(@"\fs40\b ").Append(MarkdownRtf.Escape(line[2..])).Append(@"\b0\fs").Append(bodyHalfPts).Append(' '); continue; }
            if (line.StartsWith("## ", StringComparison.Ordinal)) { sb.Append(@"\fs32\b ").Append(MarkdownRtf.Escape(line[3..])).Append(@"\b0\fs").Append(bodyHalfPts).Append(' '); continue; }
            string content = line;
            if (isList)
            {
                content = line[2..];
                sb.Append(@"{\pntext\f0\'B7\tab}{\*\pn\pnlvlblt\pnf0\pnindent0{\pntxtb\'B7}}\fi-360\li360 ");
            }
            sb.Append(MarkdownRtf.FormatInline(content));
        }
        return sb.Append('}').ToString();
    }
#endif
}

// The engine, hosted by a message-only window: tools/TrimEngineProof's
// pattern, plus IRichEditOle for the comparisons with RichEdit's own paste.
static class Engine
{
    static IntPtr _inst;
    public static void Init(string dll)
    {
        IntPtr mod = LoadLibraryW(dll);
        if (mod == IntPtr.Zero) throw new InvalidOperationException($"LoadLibrary {dll}: {Marshal.GetLastWin32Error()}");
        var wc = new WNDCLASSEXW
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEXW>(),
            lpfnWndProc = GetProcAddress(mod, "RichEditWndProc"),
            cbWndExtra = IntPtr.Size,
            hInstance = _inst = GetModuleHandleW(null),
            lpszClassName = "QuillPasteEngineProof",
        };
        if (wc.lpfnWndProc == IntPtr.Zero || RegisterClassExW(ref wc) == 0)
            throw new InvalidOperationException("RichEditWndProc not registered");
    }

    public static (RichEditTextDocument Doc, IntPtr Ole) NewDoc()
    {
        const uint ES_MULTILINE = 0x4, ES_WANTRETURN = 0x1000, EM_GETOLEINTERFACE = 0x0400 + 60;
        IntPtr hwnd = CreateWindowExW(0, "QuillPasteEngineProof", "", ES_MULTILINE | ES_WANTRETURN,
                                      0, 0, 400, 400, new IntPtr(-3) /* HWND_MESSAGE */, IntPtr.Zero, _inst, IntPtr.Zero);
        if (hwnd == IntPtr.Zero) throw new InvalidOperationException("CreateWindowEx failed");
        SendMessageW(hwnd, EM_GETOLEINTERFACE, IntPtr.Zero, out IntPtr ole);
        if (ole == IntPtr.Zero) throw new InvalidOperationException("EM_GETOLEINTERFACE returned nothing");
        Guid iid = typeof(RichEditTextDocument).Assembly.GetType("Microsoft.UI.Text.ITextDocument")!.GUID;
        Marshal.ThrowExceptionForHR(Marshal.QueryInterface(ole, ref iid, out IntPtr pDoc));
        return (RichEditTextDocument.FromAbi(pDoc), ole);
    }

    // IRichEditOle::ImportDataObject is vtable slot 18 (IUnknown's 3 + 15 before it).
    public static unsafe int ImportDataObject(IntPtr reOle, IntPtr dataObject, ushort cf)
    {
        IntPtr* vtbl = *(IntPtr**)reOle;
        var fn = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, ushort, IntPtr, int>)vtbl[18];
        return fn(reOle, dataObject, cf, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WNDCLASSEXW
    {
        public uint cbSize; public uint style; public IntPtr lpfnWndProc; public int cbClsExtra; public int cbWndExtra;
        public IntPtr hInstance; public IntPtr hIcon; public IntPtr hCursor; public IntPtr hbrBackground;
        public string? lpszMenuName; public string lpszClassName; public IntPtr hIconSm;
    }
    [DllImport("kernel32", SetLastError = true, CharSet = CharSet.Unicode)] static extern IntPtr LoadLibraryW(string p);
    [DllImport("kernel32", CharSet = CharSet.Ansi)] static extern IntPtr GetProcAddress(IntPtr m, string n);
    [DllImport("kernel32", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandleW(string? n);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)] static extern ushort RegisterClassExW(ref WNDCLASSEXW wc);
    [DllImport("user32", SetLastError = true, CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(uint ex, string cls, string name, uint style, int x, int y, int w, int h,
                                         IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32", CharSet = CharSet.Unicode)] static extern IntPtr SendMessageW(IntPtr h, uint m, IntPtr w, out IntPtr l);
}
