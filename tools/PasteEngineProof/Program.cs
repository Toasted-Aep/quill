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
        BoxPaste.Insert(d, how, c.Text, c.Shape.HasRtf ? c.Rtf : null, Font, Size);
    }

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

        Console.WriteLine();
        Console.WriteLine($"{_checks} checks, {_fails} failed");
        return _fails == 0 ? 0 : 1;
    }

    // ---------------------------------------------------------------------
    // Reading the engine back
    // ---------------------------------------------------------------------
    record Para(string Text, MarkerType List, float Size, bool Bold, float LineSpacing);

    static void Info(string s) => Console.WriteLine("  info " + s);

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
