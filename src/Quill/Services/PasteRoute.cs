namespace Quill.Services;

/// <summary>What one paste request does. Exactly one of these inserts per key
/// press.</summary>
public enum PasteAction
{
    /// <summary>Not a paste this handler owns: <c>Handled</c> stays false and
    /// nothing is done - no status either. §59.37: this is also the answer
    /// while ANOTHER text control has the keyboard, so that control does its
    /// own paste.</summary>
    NotMine,
    /// <summary>A text box has the keyboard. The window's Ctrl+V accelerator
    /// does NOTHING; the box's own <c>Paste</c> event is the one owner of the
    /// paste (<see cref="PasteRoute.ForBoxPasteEvent"/>).</summary>
    LeaveToBox,
    /// <summary>The clipboard's image becomes a resizable canvas object - or,
    /// when <c>MainWindow.PasteImageAsync</c> reads Quill's own CURRENT mark
    /// (§59.35: also an answer for a mark with no picture), the canvas
    /// clipboard (<see cref="PasteRoute.ForImage"/>).</summary>
    CanvasImage,
    /// <summary>The clipboard's text goes into a text box, once, through
    /// <c>MainWindow.PasteTextIntoBoxAsync</c>; <see cref="PasteRoute.ForText"/>
    /// says how.</summary>
    TextIntoBox,
    /// <summary>§59.35 (round 4, the owner's "Stale canvas copy" ruling):
    /// TEXT on the clipboard with no box focused and no pending caret lands
    /// as a NEW text box, created the way the Text tool creates one, at the
    /// point <see cref="PasteRoute.NewBoxAt"/> picks. Text copied after a
    /// Quill canvas copy is the user's latest copy; Quill's old ink is not
    /// pasted over it.</summary>
    TextIntoNewBox,
    /// <summary>The canvas clipboard (copied or cut writing and shapes).
    /// §59.35: only <see cref="PasteRoute.ForImage"/> answers it, after the
    /// mark's token has been read; the routes never do.</summary>
    CanvasClipboard,
    /// <summary>Inside the box's <c>Paste</c> event: let the box's own default
    /// paste run (<c>Handled</c> stays false). Only answered when the
    /// clipboard holds neither text nor a bitmap.</summary>
    BoxDefault,
    /// <summary>§59.37 (round 5, an obvious fix): Ctrl+V with no box, no other
    /// text control and nothing pasteable on the clipboard (files, an emptied
    /// clipboard). The accelerator says "Nothing to paste." - the words the
    /// canvas menu's Paste already says for the same clipboard. Only
    /// <see cref="PasteRoute.ForAccelerator"/> answers it; the menu's own
    /// <see cref="NotMine"/> keeps its status as before.</summary>
    NothingToPaste,
    /// <summary>ROUND 8 (CONCEPTS-REF 59.58, screen run 30 step 6 b and c): the
    /// clipboard could not be READ - another program holds it (clipboard
    /// history opens it right after a change) - so the shape that every answer
    /// above rests on is unknown. NOT "Nothing to paste.": the whole read (the
    /// shape here, then the mark in <c>MainWindow.PasteImageAsync</c>) is tried
    /// again with the bounded backoff (<see cref="CanvasCopyMark.RetryDelayMs"/>,
    /// <see cref="ClipboardFlow.ReadWithRetryAsync"/>), and only a clipboard
    /// that is still unreadable after the last try says "Another program is
    /// holding the clipboard - try again.". Answered only by
    /// <see cref="PasteRoute.ForAccelerator"/>, and only when no box and no other
    /// text control owns the paste (they do their own). The canvas menu's Paste
    /// reads with the same retry BEFORE it routes, so it never meets this.</summary>
    RetryRead,
    /// <summary>This key press has already pasted (<see cref="PasteOnce"/>):
    /// <c>Handled = true</c> and nothing else, so neither this handler nor the
    /// box's own default paste inserts a second time.</summary>
    Swallow,
}

/// <summary>How a text lands in a box. §59.19 (round 3): Quill never calls
/// <c>Selection.Paste</c> any more - RichEdit's own best-format paste takes a
/// clipboard's bitmap over its text - so every kind is inserted by
/// <see cref="BoxPaste.Insert"/>, with the format chosen here.</summary>
public enum TextInsert
{
    /// <summary><see cref="MarkdownRtf.Convert"/>, a block on lines of its own,
    /// then the caret after it with the caret's own character formatting put
    /// back.</summary>
    Markdown,
    /// <summary>The clipboard's RTF, formatting and all (Word, Excel, a
    /// browser that writes RTF).</summary>
    Rtf,
    /// <summary>The words, in the box's own formatting at the caret
    /// (<c>SetText</c>, never typed, so overtype cannot eat what follows).</summary>
    Text,
    /// <summary>Paste as plain text: the words only, in the caret's
    /// formatting, inserted like <see cref="Text"/>.</summary>
    PlainText,
}

/// <summary>What the clipboard holds, read synchronously. <paramref name="HasRtf"/>
/// and <paramref name="HasHtml"/> are the rich formats a Word document or a
/// browser puts beside the plain text. <paramref name="HasCanvasClipboard"/>
/// is Quill's canvas clipboard IN MEMORY; <paramref name="HasCanvasMark"/> is
/// Quill's private <see cref="CanvasCopyMark.Format"/> ON THE SYSTEM
/// clipboard (§59.35). Presence only: whether that mark is the CURRENT copy
/// takes the async read in <c>MainWindow.PasteImageAsync</c>, which every
/// answer that could paste the canvas clipboard goes through.</summary>
public readonly record struct ClipboardShape(bool HasBitmap, bool HasText, bool HasCanvasClipboard,
                                             bool HasRtf = false, bool HasHtml = false, bool HasCanvasMark = false)
{
    /// <summary>The clipboard carries real formatting of its own.</summary>
    public bool HasRich => HasRtf || HasHtml;
}

/// <summary>ROUND 9 (59.64): one look through the clipboard view. <paramref name="Threw"/>
/// is true when reading it threw (another program holds the clipboard); the shape is then
/// whatever was read before the throw. <see cref="Recognised"/> is a format Quill can use
/// (a bitmap, text, RTF, HTML or its own mark) - the in-memory canvas clipboard does not count.</summary>
public readonly record struct ClipboardLook(ClipboardShape Shape, bool Threw)
{
    public bool Recognised => Shape.HasBitmap || Shape.HasText || Shape.HasRtf || Shape.HasHtml || Shape.HasCanvasMark;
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
/// <para><b>What wins.</b> With a box focused, or a Text-tool caret pending
/// (§59.19), TEXT wins: a clipboard holding both text and a bitmap (an Excel
/// range does this) puts the text in the box and adds no image. With neither,
/// an image becomes a canvas object, as before - unless the clipboard holds
/// Quill's OWN current canvas copy (<see cref="CanvasCopyMark"/>), which
/// pastes back as editable ink and shapes (<see cref="ForImage"/>). RTF on the
/// clipboard keeps its own formatting; text with a real markdown shape is
/// converted even when HTML sits beside it (VS Code copies markdown with
/// HTML); anything else goes in as words in the box's own format
/// (<see cref="ForText"/>).</para>
///
/// <para><b>Quill's old canvas copy (§59.35, the owner's ruling of
/// 2026-09-29).</b> Quill's canvas clipboard is pasted ONLY while the system
/// clipboard still holds Quill's own CURRENT copy. With no box and no pending
/// caret, text copied since is a NEW text box (<see cref="PasteAction.TextIntoNewBox"/>,
/// at <see cref="NewBoxAt"/>); files, or an emptied clipboard, paste nothing.
/// Round 3's oracle wrote the stale paste in as correct (text + canvas
/// clipboard -> old ink); round 4 corrects it. No route here answers
/// <see cref="PasteAction.CanvasClipboard"/> itself: Quill's mark is only
/// PRESENT in <see cref="ClipboardShape"/>, and the answer that can paste the
/// canvas clipboard is <see cref="PasteAction.CanvasImage"/>, whose handler
/// reads the mark's token first (<see cref="ForImage"/>).</para>
///
/// <para><b>Another text control has the keyboard (§59.37, round 5).</b> A
/// Settings field, the calculator or the chat pastes into itself. While one
/// has the keyboard, <see cref="ForAccelerator"/> answers
/// <see cref="PasteAction.NotMine"/> for EVERY clipboard shape, with or
/// without a pending caret - not an image, not Quill's own ink, not a new
/// box. (Round 4 guarded the new-box route only: a picture or Quill's ink
/// copied earlier went onto the page from inside the Settings field.) A
/// Shift+Insert reaches the window only if the user rebinds Paste to it; the
/// focused control owns it otherwise. With no box, no other control and
/// nothing pasteable, Ctrl+V says "Nothing to paste."
/// (<see cref="PasteAction.NothingToPaste"/>), as the menu does.</para>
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
    /// <param name="otherInputFocused">§59.37 (round 5; §59.35 had it on the
    /// new-box route only): a text control that is not a canvas box (a
    /// Settings field, the calculator, the chat) has the keyboard and pastes
    /// into itself. NOTHING is pasted onto the canvas then, by any route:
    /// not an image, not Quill's own ink, not a new box, not a pending
    /// caret.</param>
    /// <param name="readFailed">ROUND 8 (59.58): the clipboard could not be read
    /// (<see cref="ClipboardFlow.ReadChecked"/>), so <paramref name="clip"/> says
    /// nothing. Asked after the two guards below - a box or another control that
    /// owns the paste never needed the clipboard shape - and before every route
    /// that rests on the shape.</param>
    public static PasteAction ForAccelerator(bool boxFocused, bool pendingCaret, ClipboardShape clip, bool otherInputFocused,
                                             bool readFailed = false)
    {
        // The box gets the key too, and its own Paste event is the only place
        // that can stop the box's own paste. So it owns the whole decision.
        if (boxFocused) return PasteAction.LeaveToBox;
        // §59.37: ONE guard, ahead of every canvas route below, so the focused
        // control does its own paste and no route (including one added later)
        // can also paste onto the page. Not a status: the control pastes.
        if (otherInputFocused) return PasteAction.NotMine;
        // ROUND 8 (59.58): every route below rests on the clipboard's shape; a
        // shape that could not be read is read again, never taken for "empty".
        if (readFailed) return PasteAction.RetryRead;
        // A blinking caret is not a focused box, so no box pastes on its own:
        // the caret is materialised and the text goes in once (#5). §59.19:
        // before the bitmap, the same as a focused box - an Excel range at a
        // pending caret is its text, not a picture.
        if (pendingCaret && clip.HasText) return PasteAction.TextIntoBox;
        // No box: images become canvas objects (unchanged); Quill's own copy
        // is turned back into ink and shapes by ForImage.
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        // §59.35 (owner's ruling): TEXT from elsewhere beats Quill's old
        // canvas copy - a new box, not the old ink.
        if (clip.HasText) return PasteAction.TextIntoNewBox;
        // §59.35: the canvas clipboard is pasted ONLY while the system
        // clipboard still holds Quill's own mark; the async read of the
        // token is PasteImageAsync's (a stale or foreign mark pastes nothing).
        if (clip.HasCanvasMark && clip.HasCanvasClipboard) return PasteAction.CanvasImage;
        // §59.37: nothing pasteable (files, an emptied clipboard): say so, as
        // the canvas menu does.
        return PasteAction.NothingToPaste;
    }

    /// <summary>ROUND 10 (59.68): whether a canvas paste waits for a copy still being written.
    /// Only a paste this window owns: a focused canvas box or another text control (Settings, the
    /// calculator, the chat) pastes into itself, and the window's Ctrl+V must leave that key press
    /// alone - claiming it to wait would eat the control's own paste.</summary>
    public static bool WaitsForCopy(bool copyInFlight, bool boxFocused, bool otherInputFocused)
        => copyInFlight && !boxFocused && !otherInputFocused;

    /// <summary>§59.35: where a text pasted with no box lands. The canvas
    /// menu's Paste: the click point. Ctrl+V: the pointer's place on the page,
    /// or the view's centre when the pointer is off the page. Pure, so
    /// tools/PasteProof checks it; the call sites are pinned.</summary>
    public static System.Numerics.Vector2 NewBoxAt(System.Numerics.Vector2? click, System.Numerics.Vector2? pointer,
                                                  System.Numerics.Vector2 viewCentre)
        => click ?? pointer ?? viewCentre;

    /// <summary>§59.19 (older bug): what a <see cref="PasteAction.CanvasImage"/>
    /// answer does once the clipboard's mark has been read. Quill puts a PNG
    /// of every canvas copy on the system clipboard for other apps, so every
    /// route used to paste that PNG back as a picture. When the clipboard holds
    /// Quill's own CURRENT copy (<see cref="CanvasCopyMark.IsOurs"/>) the
    /// canvas clipboard is pasted where the image would have gone; any other
    /// picture is still a picture.</summary>
    public static PasteAction ForImage(bool clipboardIsOwnCanvasCopy, bool hasCanvasClipboard)
        => clipboardIsOwnCanvasCopy && hasCanvasClipboard ? PasteAction.CanvasClipboard : PasteAction.CanvasImage;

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
    /// the box's context menu, and whatever else the box treats as a paste.
    /// §59.19: Quill no longer calls <c>Selection.Paste</c> itself, so this
    /// event is never Quill's own paste coming back (round 2's
    /// <c>selfPaste</c> is gone).</summary>
    /// <param name="fresh">This event won <see cref="PasteOnce.TryClaim"/> for
    /// the current key press.</param>
    /// <param name="plain">The paste-as-plain-text chord is held: text goes in
    /// as plain text, and an image alone is not pasted at all - exactly what
    /// the plain accelerator does, so the answer does not depend on which of
    /// the two ran first.</param>
    public static PasteAction ForBoxPasteEvent(ClipboardShape clip, bool fresh = true, bool plain = false)
    {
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

    /// <summary>CONCEPTS-REF 59.42 (the owner's ruling of 2026-10-05, screen run 29
    /// step 16): ONE CTRL+Z AFTER TEXT PASTED AS A NEW CANVAS BOX REMOVES THE
    /// WHOLE BOX, as if the paste never happened. The box a paste made has two
    /// undo layers - its creation on Quill's page history and the text in the
    /// control's own undo group - and the control's Ctrl+Z only ever reached the
    /// second: the first press emptied the box, the second did nothing, and the
    /// empty box went only when it was left.
    ///
    /// <para>Whether the key reaches the control before or after the window's
    /// Ctrl+Z accelerator is not known (59.4: the accelerator's Handled did not
    /// stop the box's own paste), so nothing here depends on the key. The box
    /// raises <c>TextChanged</c> when its own undo has run; when the box is EMPTY
    /// again and the control still has something to REDO (so it was undone, not
    /// emptied by hand: a Delete leaves nothing to redo), and the box's creation
    /// is still the last thing on the page's history, the box is taken off
    /// through that history - <c>InkSurface.Undo</c> - so Redo brings it back
    /// with the pasted text and the save round-trips it.</para></summary>
    /// <param name="empty">The box's text is empty (the test an empty box is
    /// discarded by).</param>
    /// <param name="canRedo">The control's own redo queue holds the undone
    /// paste.</param>
    /// <param name="creationIsLastAction">Page history's top is this box's
    /// creation - nothing (a move, a stroke) was done after it.</param>
    public static bool PastedBoxUndone(bool empty, bool canRedo, bool creationIsLastAction)
        => empty && canRedo && creationIsLastAction;

    /// <summary>What <c>InkSurface.Undo</c> should do with <c>_pasteBorn</c>
    /// after the guarded flush passes and before <c>UndoManager.Undo</c> pops
    /// the top action.</summary>
    public enum PastedBoxUndoEffect
    {
        Keep,
        ClearOnly,
        RestorePastedAndClear,
    }

    /// <summary>Whether Ctrl+Z pressed while a paste-born box still has focus
    /// should run page-history Undo instead of being handed to RichEdit (which
    /// would swallow it as a no-op when <c>CanUndo()</c> is false after an
    /// earlier guarded flush failed).</summary>
    public static bool RouteFocusedPastedBoxUndo(bool empty, bool canUndo, bool canRedo, bool creationIsLastAction)
        => !canUndo && PastedBoxUndone(empty, canRedo, creationIsLastAction);

    /// <summary>Decides what direct <c>InkSurface.Undo</c> (Dial, toolbar,
    /// History panel, menu) does with <c>_pasteBorn</c> once the guarded flush
    /// has passed and before the history pop. When the box was emptied by an
    /// earlier Ctrl+Z whose flush failed, <c>RestorePastedAndClear</c> puts
    /// <c>PastedRtf</c> back before popping <c>AddTextAction</c> so Redo does
    /// not lose the pasted text and both Undo paths match.</summary>
    public static PastedBoxUndoEffect OnUndoAfterFlush(
        bool creationIsLastAction, bool isLiveBox, bool empty, bool canRedo)
    {
        if (!creationIsLastAction) return PastedBoxUndoEffect.Keep;
        if (isLiveBox && PastedBoxUndone(empty, canRedo, creationIsLastAction: true))
            return PastedBoxUndoEffect.RestorePastedAndClear;
        return PastedBoxUndoEffect.ClearOnly;
    }

    /// <summary>Whether <c>_pasteBorn</c> should be cleared once a box that was
    /// emptied holds non-empty text with nothing left to redo and that text is
    /// not the pasted content restored by Redo.</summary>
    public static bool ClearPasteBorn(bool sawEmpty, bool empty, bool canRedo, bool matchesPasted)
        => sawEmpty && !empty && !canRedo && !matchesPasted;

    /// <summary>Round 7 (the round 6 review's M8): THE SENSE OF "THE BOX IS
    /// EMPTY" that <see cref="PastedBoxUndone"/>'s first input is read in - the
    /// one the box's own LostFocus discard uses (<c>IsNullOrWhiteSpace</c> over
    /// <c>GetText(None)</c>). It is NOT <c>Length == 0</c>: a RichEdit story
    /// that has been emptied still holds its final paragraph mark, so a zero
    /// length is never what an emptied box reads, and a test for it would never
    /// remove the box. tools/PasteEngineProof part K asks it of a REAL emptied
    /// story on the engine, and pins that <c>InkSurface.RemovePastedBoxIfUndone</c>
    /// asks exactly this.</summary>
    public static bool StoryIsEmpty(string? plain) => string.IsNullOrWhiteSpace(plain);

    /// <summary>ROUND 8 (59.61, screen run 30 step 1 h2): WHICH EMPTY BOXES A
    /// RELEASE DISCARDS. A box's own <c>LostFocus</c> discards any box that is
    /// empty when it is left (<see cref="StoryIsEmpty"/>) except a table cell. A
    /// RELEASE - the window closing, a page switch - never raises that
    /// <c>LostFocus</c>, so a Text-tool box emptied by one Ctrl+Z (the engine
    /// joins the tool's first character and the typing after it into one undo
    /// group) and closed while it still had the focus was saved as an empty text
    /// element, invisible on the page and counted in it, and came back on every
    /// reopen. The release now discards the boxes <c>LostFocus</c> would, with
    /// ONE exception.
    ///
    /// <para><b>The rule the code follows, and why.</b> A release discards a
    /// box that is EMPTY NOW and that was MADE BY THIS PAGE VISIT'S Text tool or
    /// paste (<paramref name="madeThisVisit"/>: <c>InkSurface</c> records the id
    /// where <c>SpawnTextBox</c> makes the box and forgets it when a page is
    /// loaded). Whatever such a box once held, the user typed or pasted in this
    /// visit and took back themselves, and an empty box is nothing they can
    /// see - it is what <c>LostFocus</c> would have discarded the moment they
    /// clicked away. A box that was ALREADY ON THE PAGE when the page was loaded
    /// (a pre-existing note) and that the user emptied by hand is KEPT by a
    /// release: that is the user emptying something that was there, a close is
    /// not the moment to decide the box should vanish (it is what <c>LostFocus</c>
    /// does when they click away, and that is theirs to do), and the save keeps
    /// writing what the box shows (59.49). The rule is NOT "empty when first
    /// reached": a Text-tool box is reached AFTER its first character is typed
    /// (<c>SpawnTextBox</c> focuses and types in one pass, so GotFocus lands with
    /// the character already in - tools/PasteEngineProof part J), so its reach
    /// baseline is never empty and would keep the very box this exists for.
    /// Unknown (the box's text could not be read) is NOT empty. A table cell is
    /// never discarded - its element is the cell.</para></summary>
    /// <param name="tableCell">The box is a table cell's.</param>
    /// <param name="madeThisVisit">The box was made by the Text tool or a paste since this
    /// page was loaded, not read from the saved page.</param>
    /// <param name="livePlain">The box's text now (<c>GetText(None)</c>), or null if unreadable.</param>
    public static bool DiscardEmptyOnRelease(bool tableCell, bool madeThisVisit, string? livePlain)
        => !tableCell && madeThisVisit && livePlain != null && StoryIsEmpty(livePlain);

    /// <summary>The canvas right-click menu's Paste.</summary>
    /// <param name="boxFocused">§59.19 (older bug): a box was focused when the
    /// menu OPENED and is still on the page (<see cref="MenuBoxFocused"/>) -
    /// not whether it is focused now: the menu takes the focus, and the box
    /// gives up being the active box on the next tick.</param>
    public static PasteAction ForContextMenu(bool boxFocused, ClipboardShape clip)
    {
        if (boxFocused) return ForBoxPasteEvent(clip) switch
        {
            PasteAction.BoxDefault => PasteAction.NotMine,   // nothing a box can take
            var a => a,
        };
        if (clip.HasBitmap) return PasteAction.CanvasImage;
        // §59.35: as ForAccelerator - text from elsewhere is a new box at the
        // click point; the canvas clipboard only for Quill's own mark.
        if (clip.HasText) return PasteAction.TextIntoNewBox;
        if (clip.HasCanvasMark && clip.HasCanvasClipboard) return PasteAction.CanvasImage;
        return PasteAction.NotMine;
    }

    /// <summary>The canvas right-click menu's "Paste as plain text" (offered
    /// only when a box was focused as the menu opened).</summary>
    public static PasteAction ForContextMenuPlain(bool boxFocused, ClipboardShape clip)
        => boxFocused && clip.HasText ? PasteAction.TextIntoBox : PasteAction.NotMine;

    /// <summary>§59.19: the canvas menu acts on the box that was focused when
    /// it opened, as long as that box is still on the page (an empty box is
    /// removed when it loses the focus to the menu).</summary>
    public static bool MenuBoxFocused(bool focusedAtOpen, bool stillOnPage) => focusedAtOpen && stillOnPage;

    /// <summary>How clipboard text lands in a box (§59.19). Plain wins over
    /// everything. RTF keeps its own formatting. Text with a real markdown
    /// shape (<see cref="LooksLikeMarkdown"/>) is converted - with HTML beside
    /// it or not (the owner's ruling: VS Code puts HTML beside the markdown it
    /// copies). Everything else is words in the box's own format. The
    /// clipboard's bitmap never decides it.</summary>
    public static TextInsert ForText(string? text, ClipboardShape clip = default, bool plain = false)
    {
        if (plain) return TextInsert.PlainText;
        if (clip.HasRtf) return TextInsert.Rtf;
        return text != null && LooksLikeMarkdown(text) ? TextInsert.Markdown : TextInsert.Text;
    }

    /// <summary>§59.19 (round 4) and §59.38 (round 5): the clipboard's RTF is
    /// RTF as the ENGINE reads it - it starts with <c>{\rtf1</c>, ordinal.
    /// Anything else offered as RTF (an empty string, plain words, and every
    /// <c>{\rtf</c> the engine does not parse: <c>{\rtf</c> alone,
    /// <c>{\rtfx some words</c>, <c>{\rtf2 words}</c>, <c>{\rtf0 x}</c>,
    /// <c>{\rtf some code in text}</c>, <c>{\RTF1 x}</c>, a leading space,
    /// <c>{\urtf1</c>) is not inserted as RTF: <see cref="BoxPaste"/> falls
    /// back to the clipboard's plain text instead of putting the raw payload in
    /// the box. Round 4 tested <c>{\rtf</c> only, and the engine put those
    /// payloads in the box as literal text. tools/PasteEngineProof part H
    /// measures this test against the engine on a table of RTF-shaped payloads:
    /// it agrees with the engine's own verdict on every one.</summary>
    public static bool IsRtf(string? rtf) => rtf != null && rtf.StartsWith(@"{\rtf1", StringComparison.Ordinal);

    /// <summary>§59.38 (round 5): did the engine insert the RTF payload as
    /// LITERAL text - the story it put in the box is the raw payload (line
    /// breaks as the engine stores them) rather than text parsed out of it?
    /// A parsed RTF can never read back as its own source, so this is never
    /// true for real RTF. <see cref="BoxPaste"/> takes the literal text back
    /// out and falls back to the words. A second line of defence behind
    /// <see cref="IsRtf"/>: no payload that passes <see cref="IsRtf"/> has
    /// been seen to reach it.</summary>
    public static bool InsertedAsLiteral(string inserted, string rtf)
        => inserted.Length > 0 && string.Equals(inserted, ForTyping(rtf), StringComparison.Ordinal);

    /// <summary>Whether a key binding's chord is held right now: its key is
    /// down and the held modifiers are exactly the binding's.</summary>
    public static bool ChordHeld(bool bindingKeyDown, int bindingModifiers, int heldModifiers)
        => bindingKeyDown && bindingModifiers == heldModifiers;

    /// <summary>Plain text for the box: every line break (CRLF, LF or CR)
    /// becomes the one paragraph mark RichEdit stores, CR. Nothing else
    /// changes and nothing is dropped. (§59.19: inserted with <c>SetText</c>
    /// by <see cref="BoxPaste"/>, no longer typed.)</summary>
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

/// <summary>
/// §59.19 (older bug, owner's ruling 2026-09-28): QUILL KNOWS ITS OWN CANVAS
/// COPY. A canvas copy or cut puts a PNG on the system clipboard for other
/// apps, and beside it a private format, <see cref="Format"/>, carrying a
/// token made fresh for that copy (<c>InkSurface.CanvasClipboardToken</c>).
/// The clipboard holds Quill's own CURRENT copy only when the mark reads back
/// with the token of the canvas clipboard held in memory now: a copy placed
/// by another process (another Quill has other tokens), an older copy of this
/// one, or anything else is not ours WHEN IT IS READ, and its picture is pasted
/// as a picture. A mark that cannot be read at all (another program holds the
/// clipboard) is neither ours nor not ours: it is read again, and if it stays
/// held the paste says so and pastes nothing (round 8, 59.58; screen runs 29 and
/// 30). Pure, so tools/PasteProof can play every case; the clipboard itself is the
/// screen run's.
/// </summary>
public static class CanvasCopyMark
{
    /// <summary>The private clipboard format name.</summary>
    public const string Format = "Quill.CanvasCopy";

    /// <summary>What is put in the private format for a copy with this token.</summary>
    public static string Payload(string token) => "Quill canvas copy " + token;

    /// <summary>A new token for a new canvas copy.</summary>
    public static string NewToken() => Guid.NewGuid().ToString("N");

    /// <summary>Whether the mark read back from the clipboard is the copy
    /// whose token the canvas clipboard holds now. Null or empty on either
    /// side is never ours; the comparison is ordinal.</summary>
    public static bool IsOurs(string? markReadBack, string? currentToken)
        => !string.IsNullOrEmpty(currentToken) && markReadBack != null
           && markReadBack.Contains(Payload(currentToken), StringComparison.Ordinal);

    /// <summary>§59.19 (round 4, the round 3 review's N9): whether a canvas
    /// copy replaces the system clipboard. With a picture, always. With NO
    /// picture (a selection too large to render), only when the mark went in:
    /// the clipboard then holds the mark alone, so it never goes on holding
    /// an older picture that a paste would take for this copy. Neither: the
    /// clipboard is left as it was.</summary>
    public static bool ShouldPush(bool marked, bool rendered) => rendered || marked;

    // =====================================================================
    // §59.45 (round 6, screen run 29 step 16): THE MARK READ, AND WHAT A
    // FAILED READ MUST NOT BECOME. Quill's own FRESH copy pasted as a PICTURE,
    // twice in one launch and never again in five tries (a Windows battery
    // dialog had taken the foreground). Every way the read can go wrong ended
    // the same way: "not ours", and a picture - the safe answer for a foreign
    // or stale picture, the wrong one for Quill's own copy whose read merely
    // FAILED. The read is now one of four outcomes, and only a read that
    // succeeded and found another token is final.
    // =====================================================================

    /// <summary>One read of the clipboard's mark.</summary>
    public enum MarkRead
    {
        /// <summary>The mark was read and carries the current token.</summary>
        Ours,
        /// <summary>The mark was read and carries another token (an older copy,
        /// another Quill): FINAL. Never retried, never pasted as ink.</summary>
        Stale,
        /// <summary>The clipboard says it holds no mark.</summary>
        NoMark,
        /// <summary>The read threw (the clipboard was locked, the data was
        /// being rendered): it says nothing about whose copy this is.</summary>
        Busy,
    }

    /// <summary>The outcome of a read that did not throw: no mark, Quill's
    /// current token, or another token.</summary>
    public static MarkRead Judge(bool containsMark, string? markReadBack, string? currentToken)
        => !containsMark ? MarkRead.NoMark : IsOurs(markReadBack, currentToken) ? MarkRead.Ours : MarkRead.Stale;

    /// <summary>Whether a read is tried again. A read that THREW always is
    /// (bounded by <see cref="RetryDelayMs"/>). "No mark" is tried again only
    /// when the clipboard's shape, read a moment earlier at the same key press,
    /// had SEEN the mark - the two disagree, so one of them was a failure. A
    /// STALE mark is never tried again, and never becomes ink: pasting old ink
    /// for a stale mark is the one wrong answer that loses nothing visible and
    /// puts the wrong thing on the page.</summary>
    /// <param name="shapeSawMark">The synchronous shape read (the Ctrl+V that
    /// routed here) found the mark's format.</param>
    public static bool ShouldRetry(MarkRead read, bool shapeSawMark)
        => read == MarkRead.Busy || (read == MarkRead.NoMark && shapeSawMark);

    /// <summary>The wait before the next try, after <paramref name="attemptsMade"/>
    /// reads (or writes), or -1 when it is time to give up: 40, 80, 160 and 320
    /// ms - 600 ms at most, and a paste of another app's picture, which
    /// reads "no mark" and is not retried, waits for nothing.</summary>
    public static int RetryDelayMs(int attemptsMade) => attemptsMade switch
    {
        0 => 40,
        1 => 80,
        2 => 160,
        3 => 320,
        _ => -1,
    };

    /// <summary>The mark's bytes as text, whichever way the clipboard stored
    /// the string: UTF-16 (little-endian) or UTF-8, a terminating NUL
    /// dropped. Both readings are returned joined, so <see cref="IsOurs"/>
    /// finds the payload in either.</summary>
    public static string FromBytes(byte[] bytes)
    {
        string u16 = System.Text.Encoding.Unicode.GetString(bytes, 0, bytes.Length - (bytes.Length & 1)).TrimEnd('\0');
        string u8 = System.Text.Encoding.UTF8.GetString(bytes).TrimEnd('\0');
        return u16 + "\n" + u8;
    }
}

/// <summary>How a canvas copy's write to the system clipboard ended (round 8,
/// 59.58). <see cref="Landed"/> is the ONLY outcome that says this copy is on the
/// clipboard; a cut deletes only on it.</summary>
public enum PushOutcome
{
    /// <summary>This copy's own <c>SetContent</c> returned without throwing, and its
    /// token was still the current one.</summary>
    Landed,
    /// <summary>Every try threw (another program held the clipboard for the whole
    /// bounded retry), or there was nothing to put on it.</summary>
    Failed,
    /// <summary>A NEWER copy took over before this one landed: its push owns the
    /// clipboard and its status is the one to show. This copy is neither written
    /// nor failed - and it is NOT "landed": round 6 returned true here, and a cut
    /// then deleted the ink while the newer push was still failing (screen run
    /// 30 step 6 e).</summary>
    Superseded,
}

/// <summary>What a cut did (round 8, 59.58).</summary>
public enum CutResult
{
    /// <summary>The copy landed, then the selection was deleted.</summary>
    Cut,
    /// <summary>ROUND 11 (59.72): the copy landed but there was nothing left to delete - every captured
    /// element had left the page by then, or a padlock refused. It is a copy, not a cut: the status says
    /// so plainly instead of "Cut.".</summary>
    NothingRemoved,
    /// <summary>The copy did not land: NOTHING was deleted.</summary>
    NotCut,
    /// <summary>A newer copy superseded this one: nothing was deleted, nothing
    /// is said (the newer copy's own status is the one that shows).</summary>
    Superseded,
}

/// <summary>Whose copy the clipboard holds, after the bounded reads of its mark
/// (round 8, 59.58).</summary>
public enum OwnCopy
{
    /// <summary>The mark was read and carries the current token: paste the canvas clipboard.</summary>
    Ours,
    /// <summary>The mark was read and is not ours (or there is none and nothing says
    /// there should be): another app's picture, an older copy. Final.</summary>
    NotOurs,
    /// <summary>Every try failed, or kept contradicting the shape read at the same key
    /// press: the clipboard is held. NOT "not ours" - round 6 to 7 answered the
    /// picture here, and run 30 saw "Nothing to paste." where the shape read had
    /// failed first.</summary>
    Busy,
}

/// <summary>A read that was tried again until it was readable or the bounded
/// schedule ran out.</summary>
public readonly record struct RetriedRead<T>(T Value, bool Failed, int Tries, int WaitedMs);

/// <summary>
/// ROUND 8 (CONCEPTS-REF 59.58 to 59.60, screen run 30 step 6): THE CLIPBOARD'S
/// ORDERING RULES, as pure code the harness runs with a scripted clipboard.
///
/// <para><b>A cut deletes only after its copy has landed.</b> Run 30 e: Ctrl+X
/// with another program holding the clipboard for 2 s showed "Cut." at +142 ms,
/// removed the stroke, and then "Not cut: another program is holding the
/// clipboard - try again." at +699 ms. The copy had not landed and the stroke was
/// gone. Two pushes were in flight (the accelerator's handler was an
/// <c>async void</c> that set <c>Handled</c> only AFTER its first await, so the
/// key press was processed twice); the older one found a newer token and stood
/// down - returning TRUE, which the cut read as "the copy landed". The stand-down
/// is now its own outcome (<see cref="PushOutcome.Superseded"/>), the cut deletes
/// on <see cref="PushOutcome.Landed"/> only, and the handlers set <c>Handled</c>
/// before their first await.</para>
///
/// <para><b>A busy clipboard retries the whole read.</b> Run 30 b and c: Ctrl+V of
/// Quill's own fresh copy while another program held the clipboard said "Nothing
/// to paste." at +70 to 181 ms. The shape read (<c>ReadClipboardShape</c>, which
/// the mark's retry never covered) failed, was swallowed as "empty", and
/// <see cref="PasteRoute.ForAccelerator"/> answered
/// <see cref="PasteAction.NothingToPaste"/> before any retry. The shape read is
/// now told apart as failed (<see cref="ReadChecked"/>), read again by
/// <see cref="ReadWithRetryAsync"/>, and the mark read ends in
/// <see cref="OwnCopy.Busy"/>, not a picture, when it stays held.</para>
/// </summary>
public static class ClipboardFlow
{
    /// <summary>The write loop of a canvas copy, with the clipboard and the clock
    /// passed in so a harness can script a clipboard that fails. At the start of
    /// every try the token is compared (<paramref name="currentToken"/>): a newer
    /// copy ends this push as <see cref="PushOutcome.Superseded"/>. A try is
    /// <paramref name="trySet"/>; it returns false when the clipboard threw.
    /// <c>trySet</c> is synchronous and so is the check before it, so a token that
    /// was current at the check is current when <c>trySet</c> returns true.</summary>
    public static async System.Threading.Tasks.Task<PushOutcome> PushAsync(
        string? token, Func<string?> currentToken, Func<int, bool> trySet, Func<int, System.Threading.Tasks.Task> delay)
    {
        for (int attempt = 0; ; attempt++)
        {
            if (token != currentToken()) return PushOutcome.Superseded;
            if (trySet(attempt)) return PushOutcome.Landed;
            int wait = CanvasCopyMark.RetryDelayMs(attempt);
            if (wait < 0) return PushOutcome.Failed;
            await delay(wait);
        }
    }

    /// <summary>A cut: the copy first, the deletion only if it LANDED. The
    /// deletion is not even asked for when the push failed or was superseded -
    /// and a landed copy that a newer copy has since replaced
    /// (<paramref name="tokenStillCurrent"/> false: the clipboard now holds a mark
    /// that is no longer the current token) is not a cut either. ROUND 11 (59.72): <paramref name="delete"/>
    /// says whether it removed anything; when it did not (<see cref="CutResult.NothingRemoved"/>) the
    /// copy is on the clipboard and nothing was cut.</summary>
    public static async System.Threading.Tasks.Task<CutResult> CutAsync(
        Func<System.Threading.Tasks.Task<PushOutcome>> push, Func<bool> tokenStillCurrent, Func<bool> delete)
    {
        var outcome = await push();
        if (outcome == PushOutcome.Failed) return CutResult.NotCut;
        if (outcome != PushOutcome.Landed) return CutResult.Superseded;
        if (!tokenStillCurrent()) return CutResult.Superseded;
        return delete() ? CutResult.Cut : CutResult.NothingRemoved;
    }

    /// <summary>The loop over single reads of Quill's mark: one fresh read per try
    /// (<paramref name="readOnce"/>), the schedule of <see cref="CanvasCopyMark.RetryDelayMs"/>,
    /// the decision of <see cref="CanvasCopyMark.ShouldRetry"/>. Ours and a final
    /// not-ours end it at once; a read that is still busy (or that still contradicts
    /// the shape) after the last try is <see cref="OwnCopy.Busy"/>.</summary>
    public static async System.Threading.Tasks.Task<OwnCopy> ReadOwnAsync(
        bool shapeSawMark, Func<System.Threading.Tasks.Task<CanvasCopyMark.MarkRead>> readOnce, Func<int, System.Threading.Tasks.Task> delay)
    {
        for (int attempt = 0; ; attempt++)
        {
            var read = await readOnce();
            if (!CanvasCopyMark.ShouldRetry(read, shapeSawMark))
                return read == CanvasCopyMark.MarkRead.Ours ? OwnCopy.Ours : OwnCopy.NotOurs;
            int wait = CanvasCopyMark.RetryDelayMs(attempt);
            if (wait < 0) return OwnCopy.Busy;
            await delay(wait);
        }
    }

    /// <summary>What an image answer (<see cref="PasteAction.CanvasImage"/>) pastes,
    /// after the mark has been read with the retries (round 8, 59.58).</summary>
    public enum ImageAnswer
    {
        /// <summary>Quill's own current canvas copy: paste the canvas clipboard (editable ink).</summary>
        CanvasInk,
        /// <summary>Another app's picture, or an older copy: paste it as a picture.</summary>
        Picture,
        /// <summary>The mark stayed unreadable: the clipboard is held. Neither ink nor a
        /// picture - "Another program is holding the clipboard - try again."</summary>
        Busy,
    }

    /// <summary>The whole image answer: <see cref="ReadOwnAsync"/>, then
    /// <see cref="PasteRoute.ForImage"/>. A busy clipboard is never a picture of
    /// Quill's own copy (run 30 step 6 b and c).</summary>
    public static async System.Threading.Tasks.Task<ImageAnswer> ImageAnswerAsync(
        bool shapeSawMark, bool canvasClipboardInMemory,
        Func<System.Threading.Tasks.Task<CanvasCopyMark.MarkRead>> readOnce, Func<int, System.Threading.Tasks.Task> delay)
    {
        var own = await ReadOwnAsync(shapeSawMark, readOnce, delay);
        if (own == OwnCopy.Busy) return ImageAnswer.Busy;
        return PasteRoute.ForImage(own == OwnCopy.Ours, canvasClipboardInMemory) == PasteAction.CanvasClipboard
            ? ImageAnswer.CanvasInk : ImageAnswer.Picture;
    }

    /// <summary>Reads until the read is not a failure, on the same schedule. The
    /// first try runs before anything is awaited, so a clipboard that reads fine
    /// costs no wait and no thread hop. The last read's value comes back with
    /// <c>Failed</c> true when every try failed.</summary>
    public static async System.Threading.Tasks.Task<RetriedRead<T>> ReadWithRetryAsync<T>(
        Func<(T Value, bool Failed)> read, Func<int, System.Threading.Tasks.Task> delay)
    {
        int waited = 0;
        for (int attempt = 0; ; attempt++)
        {
            var (value, failed) = read();
            if (!failed) return new RetriedRead<T>(value, false, attempt + 1, waited);
            int wait = CanvasCopyMark.RetryDelayMs(attempt);
            if (wait < 0) return new RetriedRead<T>(value, true, attempt + 1, waited);
            await delay(wait);
            waited += wait;
        }
    }

    /// <summary>ROUND 9 (59.64): the clipboard's SHAPE read, with what ACTUALLY FAILED
    /// telling a clipboard another program holds from one that is empty.
    /// <list type="number">
    /// <item>Look through the view (<paramref name="look"/>). A look that THREW is a
    /// read that failed: held. A look that found a format Quill can use is the read.</item>
    /// <item>Nothing usable: ask the clipboard to open (<paramref name="opens"/>, which is
    /// <see cref="ProbeOpens"/> with QUILL'S OWN WINDOW since round 10). It will not open
    /// while another program holds it: that is held. Opening is what a holder prevents; a
    /// count of formats is not.</item>
    /// <item>It opened, so it is free now: look once more (a first look that raced a
    /// holder must not be taken for an empty clipboard). That look threw: held.
    /// Otherwise it is the read, and a clipboard that OPENED and holds no format Quill
    /// can use is EMPTY - "Nothing to paste.", at once, with no wait.</item>
    /// </list>
    /// Round 8 decided from counts instead (the system lists formats the view does not)
    /// and could not tell a held clipboard from one a .NET app emptied with
    /// <c>Clipboard.Clear()</c>, which leaves only "DataObject" and "Ole Private Data"
    /// (<c>CountClipboardFormats</c> 2, the view's list empty): screen run 31 step 2 (e)
    /// said "Another program is holding the clipboard" at +755 and +783 ms. A clipboard
    /// with only files, only private formats, or nothing at all opens, and is empty to
    /// Quill. NOT covered (corrected in round 10 - round 9's wording described a hold that
    /// cannot produce the wrong answer): the clipboard is held at the FIRST look (an empty
    /// view, no throw), free at the open probe, and held AGAIN at the second look while it
    /// holds something usable - one holder letting go and taking it again, or two holders in
    /// turn. The key press then says "Nothing to paste." while the clipboard is busy; the
    /// next press reads it whole. Low odds, and nothing is lost.</summary>
    public static (ClipboardShape Shape, bool Failed) ReadChecked(Func<ClipboardLook> look, Func<bool> opens)
    {
        var first = look();
        if (first.Threw) return (first.Shape, true);
        if (first.Recognised) return (first.Shape, false);
        if (!opens()) return (first.Shape, true);
        var second = look();
        return (second.Shape, second.Threw);
    }

    /// <summary>ROUND 10 (59.68, the round 9 recheck's finding, measured without Quill): THE
    /// OPEN PROBE USES QUILL'S OWN WINDOW, NEVER NULL. On Windows 10.0.26300 an
    /// <c>OpenClipboard(NULL)</c> is GRANTED while another process holds the clipboard with
    /// <c>OpenClipboard(NULL)</c>, and the first holder loses it (its enumeration fails with
    /// ERROR_CLIPBOARD_NOT_OPEN and its <c>CloseClipboard</c> returns false). Round 9's probe was
    /// exactly that call plus <c>CloseClipboard</c>: against a NULL holder it read FREE, and its
    /// close ended the other program's clipboard session. Every pairing that involves a window
    /// handle is exclusive (NULL holder with a window opener: ERROR_ACCESS_DENIED; window holder
    /// with a NULL or window opener: ERROR_ACCESS_DENIED), so a probe that opens with a window
    /// is refused by BOTH kinds of holder.
    ///
    /// <para>The rules, in order: no window to open with answers "opens" (a probe that cannot
    /// run must not make every empty clipboard busy, and it must NEVER fall back to NULL); a
    /// clipboard already open by this very window is not Quill's to close, so it is neither
    /// opened again nor closed; a clipboard that will not open is held; and only a session this
    /// probe opened is closed.</para></summary>
    /// <param name="ownerWindow">Quill's main window handle; zero when there is none.</param>
    /// <param name="openWindow"><c>GetOpenClipboardWindow</c>: the window that has the clipboard open.</param>
    /// <param name="open"><c>OpenClipboard(window)</c>.</param>
    /// <param name="close"><c>CloseClipboard()</c>, called only after this probe's own successful open.</param>
    public static bool ProbeOpens(IntPtr ownerWindow, Func<IntPtr> openWindow, Func<IntPtr, bool> open, Func<bool> close)
    {
        if (ownerWindow == IntPtr.Zero) return true;
        if (openWindow() == ownerWindow) return true;
        if (!open(ownerWindow)) return false;
        close();
        return true;
    }

    /// <summary>ROUND 10 (59.68, the owner's ruling of 2026-10-19): HOW LONG A PASTE WAITS FOR A
    /// COPY STILL BEING WRITTEN. A copy is written to the system clipboard by a push that can
    /// take up to about 600 ms when another program holds the clipboard
    /// (<see cref="CanvasCopyMark.RetryDelayMs"/>); a Ctrl+V pressed meanwhile read the PREVIOUS
    /// clipboard. The paste now waits for the copy, no longer than this.</summary>
    public const int CopyWaitMs = 500;

    /// <summary>Waits for <paramref name="copy"/> (the push still in flight, or null) for at most
    /// <paramref name="boundMs"/>. True when there is nothing to wait for or the copy finished in
    /// time; false when the bound ran out first (the paste then goes ahead and reads what the
    /// clipboard holds). A faulted or cancelled push counts as finished: it is not coming. With
    /// no copy in flight nothing is awaited at all, so a plain paste costs no wait and no hop.</summary>
    public static async System.Threading.Tasks.Task<bool> WaitForCopyAsync(
        System.Threading.Tasks.Task? copy, int boundMs, Func<int, System.Threading.Tasks.Task> delay)
    {
        if (copy == null || copy.IsCompleted) return true;
        var first = await System.Threading.Tasks.Task.WhenAny(copy, delay(boundMs));
        return ReferenceEquals(first, copy);
    }
}
