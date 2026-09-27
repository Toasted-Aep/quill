namespace Quill.Services;

/// <summary>What one paste request does. Exactly one of these runs per Ctrl+V.</summary>
public enum PasteAction
{
    /// <summary>Not a paste this handler owns: <c>Handled</c> stays false and
    /// nothing is done.</summary>
    NotMine,
    /// <summary>A text box has the keyboard. The window's accelerator does
    /// NOTHING; the box's own <c>Paste</c> event is the one owner of the
    /// paste (<see cref="PasteRoute.ForBoxPasteEvent"/>).</summary>
    LeaveToBox,
    /// <summary>The clipboard's image becomes a resizable canvas object.</summary>
    CanvasImage,
    /// <summary>The clipboard's text goes into a text box, once, through
    /// <c>MainWindow.PasteTextIntoBoxAsync</c> - markdown-looking text as rich
    /// text (<see cref="MarkdownRtf"/>), anything else through the box's own
    /// clipboard paste.</summary>
    TextIntoBox,
    /// <summary>The canvas clipboard (copied or cut writing and shapes).</summary>
    CanvasClipboard,
    /// <summary>Inside the box's <c>Paste</c> event: let the box's own default
    /// paste run (<c>Handled</c> stays false).</summary>
    BoxDefault,
}

/// <summary>How a text lands in a box.</summary>
public enum TextInsert
{
    /// <summary><see cref="MarkdownRtf.Convert"/>, then the caret after it.</summary>
    Markdown,
    /// <summary>The box's clipboard paste, formatting and all.</summary>
    ClipboardPaste,
}

/// <summary>What the clipboard holds, read synchronously.</summary>
public readonly record struct ClipboardShape(bool HasBitmap, bool HasText, bool HasCanvasClipboard);

/// <summary>
/// §59.4 (TODO 8.20): ONE CTRL+V, ONE PASTE.
///
/// <para><b>What was wrong.</b> Two handlers answered one Ctrl+V into a focused
/// text box. The RichEditBox pasted on its own, and the window's Ctrl+V
/// accelerator (<c>PasteAccel_Invoked</c>) ALSO pasted into the same box through
/// <c>HandleTextPasteAsync</c> - a second <c>Selection.Paste(0)</c>, or, for
/// text that looked like markdown, <c>Selection.SetText(FormatRtf, ...)</c> of a
/// conversion that ended every line with <c>\par</c> and left the inserted text
/// selected. Setting <c>args.Handled = true</c> on the accelerator did not stop
/// the box: the owner confirmed the double paste with a real keyboard.</para>
///
/// <para><b>The rule now.</b> A focused box owns its paste. The accelerator
/// does nothing for it (<see cref="PasteAction.LeaveToBox"/>), and the box's
/// own <c>Paste</c> event - raised for Ctrl+V, Shift+Insert and the box's
/// context menu, before anything is inserted - decides, and marks itself
/// handled only when it does the paste itself. Whatever order the two
/// handlers run in, only one of them can insert.</para>
///
/// <para><b>Pure on purpose.</b> No WinUI: <c>tools/PasteProof</c> links this
/// file and runs every clipboard shape through a model of both dispatch
/// orders.</para>
/// </summary>
public static class PasteRoute
{
    /// <summary>The window's Ctrl+V accelerator.</summary>
    /// <param name="boxFocused">A text box has the keyboard (<c>MainWindow.TextBoxFocused</c>).</param>
    /// <param name="pendingCaret">A Text-tool caret is blinking with no box yet.</param>
    public static PasteAction ForAccelerator(bool boxFocused, bool pendingCaret, ClipboardShape clip)
    {
        // The box gets the key too, and its own Paste event is the only place
        // that can stop the box's own paste. So it owns the whole decision -
        // images included - and the accelerator stays out of it.
        if (boxFocused) return PasteAction.LeaveToBox;
        // Images always become canvas objects (unchanged).
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        // A blinking caret is not a focused box, so no box pastes on its own:
        // the caret is materialised and the text goes in once (#5).
        if (pendingCaret && clip.HasText) return PasteAction.TextIntoBox;
        if (clip.HasCanvasClipboard) return PasteAction.CanvasClipboard;
        return PasteAction.NotMine;
    }

    /// <summary>The focused box's own <c>Paste</c> event.</summary>
    /// <param name="selfPaste">True while Quill's own <c>Selection.Paste(0)</c>
    /// is running. If that call raises this event, the paste in progress IS the
    /// one paste, so it is let through untouched.</param>
    public static PasteAction ForBoxPasteEvent(ClipboardShape clip, bool selfPaste)
    {
        if (selfPaste) return PasteAction.BoxDefault;
        // The same rule the accelerator applies with no box: an image becomes a
        // canvas object, and the box does not also take it inline.
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        // Text: taken over, so markdown-looking text can become rich text and
        // everything else goes in through one Selection.Paste(0).
        if (clip.HasText) return PasteAction.TextIntoBox;
        return PasteAction.BoxDefault;
    }

    /// <summary>The canvas right-click menu's Paste.</summary>
    public static PasteAction ForContextMenu(bool boxFocused, ClipboardShape clip)
    {
        if (boxFocused) return ForBoxPasteEvent(clip, selfPaste: false) switch
        {
            PasteAction.BoxDefault => PasteAction.NotMine,   // nothing a box can take
            var a => a,
        };
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        if (clip.HasCanvasClipboard) return PasteAction.CanvasClipboard;
        return PasteAction.NotMine;
    }

    /// <summary>How clipboard text lands in a box.</summary>
    public static TextInsert ForText(string? text)
        => text != null && LooksLikeMarkdown(text) ? TextInsert.Markdown : TextInsert.ClipboardPaste;

    /// <summary>The heuristic the old <c>HandleTextPasteAsync</c> used, kept
    /// exactly: bold, strike or code marks anywhere, or any line starting with
    /// <c>#</c>, <c>- </c> or <c>* </c>. A single <c>#</c> therefore counts,
    /// as it did.</summary>
    public static bool LooksLikeMarkdown(string text)
        => text.Contains("**") || text.Contains("~~") || text.Contains('`') ||
           text.Split('\n').Any(l => l.StartsWith('#') || l.StartsWith("- ") || l.StartsWith("* "));
}
