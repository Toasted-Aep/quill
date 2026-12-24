// CONCEPTS-REF 78.10: what a text box looks like after its page is opened again, on the REAL
// RichEditBox. The other text harnesses drive the engine in a message-only window, which has
// no template, so they cannot see what a box's first Loaded does to its words.
//
// It needs a window for that. The window is 20,000 pixels off the screen, is not in the
// taskbar, is never activated and closes by itself after a few seconds. Made-up words only;
// nothing is read from or written to any Quill folder.
//
// Box() repeats InkSurface.BuildTextUi's steps that touch the document, in its order, and
// calls the shipping TextStamp and RtfRunParser; the last checks pin that BuildTextUi does so.
// -p:Negative=NORESTORE leaves out the restore, -p:Negative=OLDSTAMP sets the default format
// in a box with words again; each must fail.
using Microsoft.UI;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;
using Microsoft.UI.Xaml.Media;
using Quill.Services;
using QuillProof;
using Windows.UI;

namespace TextReopenProof;

internal sealed class App : Application, IXamlMetadataProvider
{
    private readonly Microsoft.UI.Xaml.XamlTypeInfo.XamlControlsXamlMetaDataProvider _meta = new();
    public IXamlType GetXamlType(Type type) => _meta.GetXamlType(type);
    public IXamlType GetXamlType(string fullName) => _meta.GetXamlType(fullName);
    public XmlnsDefinition[] GetXmlnsDefinitions() => _meta.GetXmlnsDefinitions();

    static int _pass, _fail;
    static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _pass++; else _fail++;
        Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {name}{(detail.Length > 0 ? "   -- " + detail : "")}");
    }

    static readonly Color Ink = Color.FromArgb(255, 0x14, 0x14, 0x13), Light = Color.FromArgb(255, 0xFA, 0xF9, 0xF5), Red = Color.FromArgb(255, 0xC8, 0x1E, 0x1E);
    static StackPanel _root = null!;

    static string Rtf(RichEditBox b) { b.Document.GetText(TextGetOptions.FormatRtf, out string r); return r; }
    /// <summary>"Title 28 b #141413 | and 12 i #141413": every run, its size in points, its style, its colour.</summary>
    static string Look(string rtf) => string.Join(" | ", RtfRunParser.Parse(rtf, 12f, "").SelectMany(l => l).Where(r => r.Text.Trim('\0', '\r', '\n', ' ').Length > 0)
        .Select(r => $"{r.Text.Trim()} {r.Size}{(r.Bold ? " b" : "")}{(r.Italic ? " i" : "")} {r.Colour ?? "-"}"));
    static string Look(RichEditBox b) => Look(Rtf(b));

    static RichEditBox Box(string? stored, double penSize, Color ink, bool ownColour = false, bool cell = false, bool header = false)
    {
        var box = new RichEditBox
        {
            MinWidth = 160, MinHeight = 40, FontSize = penSize, FontFamily = new FontFamily("Segoe UI"), TextWrapping = TextWrapping.Wrap,
            IsSpellCheckEnabled = true, Background = new SolidColorBrush(Colors.Transparent), BorderThickness = new Thickness(0)
        };
        box.Foreground = new SolidColorBrush(ink);
        var dcf = box.Document.GetDefaultCharacterFormat();
        dcf.ForegroundColor = ink;
        box.Document.SetDefaultCharacterFormat(dcf);
        var dpf = box.Document.GetDefaultParagraphFormat();
        dpf.SetLineSpacing(LineSpacingRule.Multiple, 1.25f);
        box.Document.SetDefaultParagraphFormat(dpf);
        if (stored != null)
        {
            if (cell) TextTrim.LoadCellDocument(box.Document, stored);
            else box.Document.SetText(TextSetOptions.FormatRtf, stored);
        }
        if (ownColour) Stamp(box, ink);
        box.FontWeight = header ? Microsoft.UI.Text.FontWeights.Bold : Microsoft.UI.Text.FontWeights.Normal;
#if !NEG_NORESTORE
        bool once = false;
        box.Loaded += (_, _) =>
        {
            if (once || stored == null) return;
            once = true;
            string live = Rtf(box);
            if (!RtfRunParser.RunColoursLost(stored, live) && !RtfRunParser.RunFormatLost(stored, live)) return;
            TextStamp.PutBack(box.Document, stored, cell, ownColour || !RtfRunParser.HasChosenRunColour(stored) ? ink : null, header);
        };
#endif
        return box;
    }

    static void Stamp(RichEditBox box, Color ink)
    {
#if NEG_OLDSTAMP
        var dcf = box.Document.GetDefaultCharacterFormat();
        dcf.ForegroundColor = ink;
        box.Document.SetDefaultCharacterFormat(dcf);
#endif
        TextStamp.Colour(box.Document, ink);
        box.Foreground = new SolidColorBrush(ink);
    }

    static async Task<RichEditBox> Shown(RichEditBox box)
    {
        var loaded = new TaskCompletionSource();
        box.Loaded += (_, _) => loaded.TrySetResult();
        _root.Children.Add(box);
        await loaded.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await Task.Delay(200);
        return box;
    }

    static void Type(RichEditBox box, string words, int at)
    {
        box.Document.Selection.SetRange(at, at);
        box.Document.Selection.TypeText(words);
    }

    static async Task Run()
    {
        // a note as a user makes one
        var made = await Shown(Box(null, 16, Ink));
        Type(made, "Title and body", 0);
        made.Document.GetRange(0, 5).CharacterFormat.Size = 28;
        made.Document.GetRange(0, 5).CharacterFormat.Bold = FormatEffect.On;
        made.Document.GetRange(6, 9).CharacterFormat.Italic = FormatEffect.On;
        string stored = Rtf(made), look = Look(stored);
        Check("[1] the note: a big bold title, a word in italics", look == "Title 28 b #141413 | and 12 i #141413 | body 12 #141413", look);

        var again = await Shown(Box(stored, 16, Ink));
        Check("[2] its page opened again: it looks the same", Look(again) == look, Look(again));
        again = await Shown(Box(stored, 40, Ink));
        Check("[2] ...also while new boxes are set to another size", Look(again) == look, Look(again));
        Type(again, "!", 5);
        string typed = Rtf(again);
        var third = await Shown(Box(typed, 16, Ink));
        Check("[2] ...and once it has been typed in, stored, and opened a third time", Look(third) == look.Replace("Title 28", "Title! 28"), Look(third));

        var dark = await Shown(Box(stored, 16, Light));
        Check("[3] opened on a page turned dark: the page's ink, everything else the same", Look(dark) == look.Replace("#141413", "#FAF9F5"), Look(dark));

        var red = Box(stored, 16, Red, ownColour: true);
        Check("[4] a box with a colour of its own keeps its sizes and styles while it is built", Look(red) == look.Replace("#141413", "#C81E1E"), Look(red));
        await Shown(red);
        Check("[4] ...and once it shows", Look(red) == look.Replace("#141413", "#C81E1E"), Look(red));

        var live = await Shown(Box(stored, 16, Ink));
        Stamp(live, Red); await Task.Delay(150);
        Check("[5] the box being edited, turned red: only the colour changes", Look(live) == look.Replace("#141413", "#C81E1E"), Look(live));
        Type(live, " more", 14);
        Check("[5] ...and what is typed next is red", Look(live) == look.Replace("#141413", "#C81E1E").Replace("body 12", "body more 12"), Look(live));
        var empty = await Shown(Box(null, 16, Ink));
        Stamp(empty, Red);
        Type(empty, "new", 0);
        Check("[5] an empty box turned red: what is typed is red", Look(empty) == "new 12 #C81E1E", Look(empty));

        var green = await Shown(Box(null, 16, Ink));
        Type(green, "green ink", 0);
        green.Document.GetRange(0, 5).CharacterFormat.ForegroundColor = Color.FromArgb(255, 0x2F, 0x9E, 0x44);
        green.Document.GetRange(6, 9).CharacterFormat.Size = 20;
        string g = Rtf(green);
        var g2 = await Shown(Box(g, 16, Ink));
        Check("[6] words with a colour of their own keep it, and their size", Look(g2) == Look(g) && Look(g).Contains("#2F9E44"), Look(g2));

        var head = await Shown(Box(null, 16, Ink));
        Type(head, "Head er", 0);
        head.Document.GetRange(0, 4).CharacterFormat.Size = 20;
        string h = Rtf(head);
        var h2 = await Shown(Box(h, 16, Ink, cell: true, header: true));
        Check("[7] a table's header cell is bold and keeps its sizes", Look(h2) == "Head 20 b #141413 | er 12 b #141413", Look(h2));

        string plain = @"{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\f0 no size named\par}";
        var p2 = await Shown(Box(plain, 40, Ink));
        Check("[8] a stored box that names no size takes the box's, as before", Look(p2).StartsWith("no size named 30"), Look(p2));

        string bold = @"{\rtf1\ansi\f0\fs24 a \b word\b0\par}", italic = @"{\rtf1\ansi\f0\fs24 a \i word\i0\par}", neither = @"{\rtf1\ansi\f0\fs24 a word\par\par}";
        Check("[9] bold or italics gone is a loss, bold that is new is not (a header cell)",
              RtfRunParser.RunFormatLost(bold, neither) && RtfRunParser.RunFormatLost(italic, neither) && !RtfRunParser.RunFormatLost(neither, bold) && !RtfRunParser.RunFormatLost(bold, bold));
        Check("[9] typed into before it loaded: never put back", !RtfRunParser.RunFormatLost(stored, typed) && !RtfRunParser.RunFormatLost(typed, stored));
        string ink = SourcePins.CodeOf("src", "Quill", "Controls", "InkSurface.cs");
        Check("[9] BuildTextUi puts the document back on Loaded, by these two rules",
              ink.Contains("boollost=RtfRunParser.RunColoursLost(builtFrom,live);") && ink.Contains("if(!lost&&!RtfRunParser.RunFormatLost(builtFrom,live))return;") &&
              ink.Contains("TextStamp.PutBack(box.Document,builtFrom,t.TableId!=null,ownColour||!RtfRunParser.HasChosenRunColour(builtFrom)?boxInk:null,isHeaderCell);"));
        Check("[9] and every whole-box colour goes through TextStamp", ink.Contains("TextStamp.Colour(box.Document,ink);") && System.Text.RegularExpressions.Regex.Matches(ink, @"\.SetDefaultCharacterFormat\(").Count == 1);
    }

    protected override async void OnLaunched(LaunchActivatedEventArgs args)
    {
        int code = 2;
        try
        {
            Resources.MergedDictionaries.Add(new XamlControlsResources());
            _root = new StackPanel();
            var window = new Window { Content = _root };
            window.AppWindow.IsShownInSwitchers = false;
            window.AppWindow.MoveAndResize(new Windows.Graphics.RectInt32(-20000, -20000, 500, 900));
            window.AppWindow.Show(false);
            await Run();
            code = _fail == 0 ? 0 : 1;
        }
        catch (Exception ex) { Console.WriteLine("FAIL  did not run to its end: " + ex); }
        Console.WriteLine($"\n{_pass} passed, {_fail} failed.");
        Console.Out.Flush();
        Environment.Exit(code);
    }

    [STAThread]
    static void Main()
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
        WinRT.ComWrappersSupport.InitializeComWrappers();
        Application.Start(_ =>
        {
            SynchronizationContext.SetSynchronizationContext(new Microsoft.UI.Dispatching.DispatcherQueueSynchronizationContext(Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()));
            new App();
        });
    }
}
