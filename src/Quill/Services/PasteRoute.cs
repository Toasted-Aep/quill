namespace Quill.Services;

/// <summary>What one paste request does. Exactly one of these inserts per key
/// press.</summary>
public enum PasteAction
{
    /// <summary>Not a paste this handler owns: <c>Handled</c> stays false and
    /// nothing is done.</summary>
    NotMine,
    /// <summary>A text box has the keyboard. The window's Ctrl+V accelerator
    /// does NOTHING; the box's own <c>Paste</c> event is the one owner of the
    /// paste (<see cref="PasteRoute.ForBoxPasteEvent"/>).</summary>
    LeaveToBox,
    /// <summary>The clipboard's image becomes a resizable canvas object.</summary>
    CanvasImage,
    /// <summary>The clipboard's text goes into a text box, once, through
    /// <c>MainWindow.PasteTextIntoBoxAsync</c>; <see cref="PasteRoute.ForText"/>
    /// says how.</summary>
    TextIntoBox,
    /// <summary>The canvas clipboard (copied or cut writing and shapes).</summary>
    CanvasClipboard,
    /// <summary>Inside the box's <c>Paste</c> event: let the box's own default
    /// paste run (<c>Handled</c> stays false).</summary>
    BoxDefault,
    /// <summary>This key press has already pasted (<see cref="PasteOnce"/>):
    /// <c>Handled = true</c> and nothing else, so neither this handler nor the
    /// box's own default paste inserts a second time.</summary>
    Swallow,
}

/// <summary>How a text lands in a box.</summary>
public enum TextInsert
{
    /// <summary><see cref="MarkdownRtf.Convert"/>, then the caret after it with
    /// the caret's own character formatting put back.</summary>
    Markdown,
    /// <summary>The box's clipboard paste, formatting and all (RTF from Word or
    /// a browser keeps its formatting this way).</summary>
    ClipboardPaste,
    /// <summary>Paste as plain text: the words only, typed at the caret in the
    /// caret's formatting.</summary>
    PlainText,
}

/// <summary>What the clipboard holds, read synchronously. <paramref name="HasRtf"/>
/// and <paramref name="HasHtml"/> are the rich formats a Word document or a
/// browser puts beside the plain text.</summary>
public readonly record struct ClipboardShape(bool HasBitmap, bool HasText, bool HasCanvasClipboard,
                                             bool HasRtf = false, bool HasHtml = false)
{
    /// <summary>The clipboard carries real formatting of its own.</summary>
    public bool HasRich => HasRtf || HasHtml;
}

/// <summary>
/// §59.4 / §59.10 (TODO 8.20): ONE KEY PRESS, ONE PASTE.
///
/// <para><b>What was wrong.</b> Two handlers answered one Ctrl+V into a focused
/// text box: the RichEditBox pasted on its own, and the window's Ctrl+V
/// accelerator pasted into the same box again. Round 1 (§59.4) made the box's
/// own <c>Paste</c> event the one owner of Ctrl+V; screen run 27 confirmed that
/// on screen, and found the same double on Ctrl+Shift+V (paste as plain text):
/// its accelerator typed the text in itself, and the box pasted as well.</para>
///
/// <para><b>The rule now.</b> A focused box owns every paste into it. The box's
/// <c>Paste</c> event decides; for Ctrl+Shift+V it reads whether the plain-paste
/// chord is held. Because it is NOT known whether the box raises its event for
/// Ctrl+Shift+V (the second insert on screen could have been the box's event
/// or the accelerator running twice), the plain-paste accelerator may also
/// paste - and both go through <see cref="PasteOnce"/>, which lets exactly one
/// claim per key press through whichever runs first. The other is swallowed.
/// Whatever order the handlers run in, and whether one of them runs twice,
/// one key press inserts once.</para>
///
/// <para><b>What wins.</b> With a box focused, TEXT wins: a clipboard holding
/// both text and a bitmap (an Excel range does this) puts the text in the box
/// and adds no image. With no box focused an image becomes a canvas object, as
/// before. Rich formatting on the clipboard (RTF or HTML) wins over markdown:
/// the text is converted from markdown only when the clipboard has neither.</para>
///
/// <para><b>Pure on purpose.</b> No WinUI: <c>tools/PasteProof</c> links this
/// file and runs every key x clipboard shape x focus through a model of the
/// handlers, in every order.</para>
/// </summary>
public static class PasteRoute
{
    /// <summary>The window's Ctrl+V accelerator.</summary>
    /// <param name="boxFocused">A text box has the keyboard (<c>MainWindow.TextBoxFocused</c>).</param>
    /// <param name="pendingCaret">A Text-tool caret is blinking with no box yet.</param>
    public static PasteAction ForAccelerator(bool boxFocused, bool pendingCaret, ClipboardShape clip)
    {
        // The box gets the key too, and its own Paste event is the only place
        // that can stop the box's own paste. So it owns the whole decision.
        if (boxFocused) return PasteAction.LeaveToBox;
        // No box: images become canvas objects (unchanged).
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        // A blinking caret is not a focused box, so no box pastes on its own:
        // the caret is materialised and the text goes in once (#5).
        if (pendingCaret && clip.HasText) return PasteAction.TextIntoBox;
        if (clip.HasCanvasClipboard) return PasteAction.CanvasClipboard;
        return PasteAction.NotMine;
    }

    /// <summary>The window's paste-as-plain-text accelerator (Ctrl+Shift+V by
    /// default). Only a focused box takes plain text.</summary>
    /// <param name="fresh">This handler won <see cref="PasteOnce.TryClaim"/>
    /// for the current key press.</param>
    public static PasteAction ForPlainAccelerator(bool boxFocused, ClipboardShape clip, bool fresh)
    {
        if (!boxFocused) return PasteAction.NotMine;
        if (!fresh) return PasteAction.Swallow;          // the box's event already pasted
        return clip.HasText ? PasteAction.TextIntoBox : PasteAction.Swallow;
    }

    /// <summary>The focused box's own <c>Paste</c> event: Ctrl+V, Shift+Insert,
    /// the box's context menu, and whatever else the box treats as a paste.</summary>
    /// <param name="selfPaste">True while Quill's own <c>Selection.Paste(0)</c>
    /// is running. If that call raises this event, the paste in progress IS the
    /// one paste, so it is let through untouched.</param>
    /// <param name="fresh">This event won <see cref="PasteOnce.TryClaim"/> for
    /// the current key press (not asked while <paramref name="selfPaste"/>).</param>
    /// <param name="plain">The paste-as-plain-text chord is held: text goes in
    /// as plain text, and an image alone is not pasted at all - exactly what
    /// the plain accelerator does, so the answer does not depend on which of
    /// the two ran first.</param>
    public static PasteAction ForBoxPasteEvent(ClipboardShape clip, bool selfPaste, bool fresh = true, bool plain = false)
    {
        if (selfPaste) return PasteAction.BoxDefault;
        if (!fresh) return PasteAction.Swallow;           // this key press already pasted
        // A box has the keyboard: the text is what the user is pasting INTO
        // it. An Excel range carries a bitmap beside its text; the image is
        // not also added to the page.
        if (clip.HasText) return PasteAction.TextIntoBox;
        if (plain) return PasteAction.Swallow;            // plain paste of no text: nothing
        // An image alone becomes a canvas object - the same rule as with no
        // box - and the box does not also take it inline.
        if (clip.HasBitmap) return PasteAction.CanvasImage;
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

    /// <summary>The canvas right-click menu's "Paste as plain text" (offered
    /// only while a box is focused).</summary>
    public static PasteAction ForContextMenuPlain(bool boxFocused, ClipboardShape clip)
        => boxFocused && clip.HasText ? PasteAction.TextIntoBox : PasteAction.NotMine;

    /// <summary>How clipboard text lands in a box. Plain wins over everything;
    /// then the clipboard's own formatting (RTF or HTML) wins over markdown;
    /// only bare text that <see cref="LooksLikeMarkdown"/> is converted.</summary>
    public static TextInsert ForText(string? text, ClipboardShape clip = default, bool plain = false)
    {
        if (plain) return TextInsert.PlainText;
        if (clip.HasRich) return TextInsert.ClipboardPaste;
        return text != null && LooksLikeMarkdown(text) ? TextInsert.Markdown : TextInsert.ClipboardPaste;
    }

    /// <summary>Whether a key binding's chord is held right now: its key is
    /// down and the held modifiers are exactly the binding's.</summary>
    public static bool ChordHeld(bool bindingKeyDown, int bindingModifiers, int heldModifiers)
        => bindingKeyDown && bindingModifiers == heldModifiers;

    /// <summary>Plain text for <c>Selection.TypeText</c>: every line break
    /// (CRLF, LF or CR) becomes the one paragraph mark RichEdit stores, CR.
    /// Nothing else changes and nothing is dropped.</summary>
    public static string ForTyping(string text)
        => text.Replace("\r\n", "\r", StringComparison.Ordinal).Replace('\n', '\r');

    /// <summary>
    /// §59.10 (TODO 8.20): does bare clipboard text have a real markdown SHAPE?
    /// Ordinal and culture-invariant throughout (character tests are Unicode
    /// categories, never the current culture). A line (its trailing CR
    /// ignored) counts when it is
    /// <list type="bullet">
    /// <item>an ATX heading MarkdownRtf converts: one to three <c>#</c>, a
    /// space, then text (<c>#</c> alone, <c>#tag</c> and <c>####</c> do not
    /// count);</item>
    /// <item>a list item: <c>- </c> or <c>* </c> followed by text;</item>
    /// </list>
    /// or when the text holds a CLOSED pair of <c>**</c> or <c>~~</c> around
    /// non-empty content that does not start or end with a space (the pairing
    /// <see cref="MarkdownRtf.Pairs"/> converts with), or a closed pair of
    /// backticks around non-empty content. A lone mark never counts.
    /// </summary>
    public static bool LooksLikeMarkdown(string text)
    {
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.TrimEnd('\r');
            if (MarkdownRtf.HeadingLevel(line) > 0 || MarkdownRtf.IsListItem(line)) return true;
            if (MarkdownRtf.Pairs(line, "**").Count > 0 || MarkdownRtf.Pairs(line, "~~").Count > 0 ||
                MarkdownRtf.Pairs(line, "`").Count > 0) return true;
        }
        return false;
    }
}

/// <summary>
/// §59.10 (TODO 8.20): ONE CLAIM PER KEY PRESS. The box's <c>Paste</c> event
/// and the plain-paste accelerator both ask; the first ask of a key press wins
/// and every other ask inside <see cref="WindowMs"/> of it is refused. Both
/// handlers of one key press run inside the same input dispatch, microseconds
/// apart; two presses by a person are further apart than the window. The cost:
/// a held key's auto-repeat (every ~33 ms at the fastest setting) pastes about
/// every <see cref="WindowMs"/> rather than on every repeat.
/// </summary>
public sealed class PasteOnce
{
    public const long WindowMs = 150;
    private long _claimedAt = long.MinValue / 2;

    /// <summary>True for the first ask of a key press; false for any ask within
    /// <see cref="WindowMs"/> of the last successful one.</summary>
    public bool TryClaim(long nowMs)
    {
        if (nowMs - _claimedAt < WindowMs && nowMs >= _claimedAt) return false;
        _claimedAt = nowMs;
        return true;
    }
}
