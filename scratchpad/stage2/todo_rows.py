"""Stage 2: rewrite TODO rows 8.20, 8.22 and 8.23 to their true status.
Keeps the 3-column table (4 pipes per row), CRLF, no BOM; measured before and after."""
import os

WT = r"C:\Users\irony\Downloads\Quill Gem - Fable\Quill\.claude\worktrees\screen-defects-26"
P = os.path.join(WT, "docs", "TODO.md")

ROWS = {
"8.20": r"| 8.20 | **One Ctrl+V into a focused text box pastes twice** — **FIXED IN CODE, NEEDS SCREEN** (CONCEPTS-REF §59.4, branch `screen-defects-26` stage 2, 2026-09-27; the owner confirmed the double with a real keyboard). Cause: the RichEditBox pasted on its own AND the window's Ctrl+V accelerator pasted into the same box again (`HandleTextPasteAsync`: a second `Selection.Paste(0)`, or for markdown-looking text `SetText(FormatRtf, MarkdownToRtf(...))`, which ended every line with `\par` and left the insert selected); `args.Handled = true` never stopped the box. Now a focused box owns its paste: the accelerator does nothing for it, and the box's own `Paste` event decides through the pure `PasteRoute` - an image becomes a canvas object, text goes in once through `PasteTextIntoBoxAsync` (markdown via `MarkdownRtf`, lines separated not ended by `\par`, caret after the insert). `tools/PasteProof` runs 384 scenarios in both handler orders, all one insert; negative control `-p:Negative=PASTE` exits 1 with 96 double inserts (run 26's `!!` and `##` among them). Quill not launched: whether `RichEditBox.Paste` fires for Ctrl+V as documented, and what Ctrl+Shift+V does, need the screen. | one Ctrl+V inserts the clipboard exactly once |",
"8.22": r"| 8.22 | **A gallery card can show a text box's raw RTF** — **FIXED IN CODE, NEEDS SCREEN** (CONCEPTS-REF §59.5, branch `screen-defects-26` stage 2, 2026-09-27). Not the missing `\fcharset`: the card's walker (`InkSurface.StripRtf`) kept every character that was not a brace or a control word, so ANY font table, colour table and `{\*\generator}` leaked; `MainWindow.RtfToText` (search, Markdown export, AI context) was a copy, and the cell merge wrote the leak into the merged cell. All now read through the pure `RtfPlainText` (destinations skipped, `\uN`/`\ucN`, `\'hh` in the font's code page, `\binN`), and cards with text move to a new cache key once so the leaked PNGs are not served for ever. `tools/PasteProof` part C checks run 26's four boxes byte for byte and the shapes Quill writes; negative control `-p:Negative=CARD` reproduces the card's text and exits 1. Quill not launched. Evidence: `vp26/p2t-thumb-crop.png`. | a card shows a box's words, never its RTF |",
"8.23": r"| 8.23 | **`main` logs a COMException at launch and draws an image late** — **FIXED IN CODE, NEEDS SCREEN; CAUSE OF THE E_FAIL NOT ESTABLISHED** (CONCEPTS-REF §59.6, branch `screen-defects-26` stage 2, 2026-09-27). `InkSurface.RequestBitmap` (an `async void`) called `_canvas.Invalidate()` outside its `try` after the load; when it threw, the exception went to `App.UnhandledException` (the crash.log entry) and the repaint that would have drawn the stored bitmap was lost - hence drawn late. Why Invalidate threw is not known (§47.4's no-device class, or §27.1's re-entry, both unproven). The pure `BitmapLoadGate` now owes the repaint until the control is ready and Invalidate goes through (dispatcher-queued, retried, paid by the next device or Loaded), does not cache a load that straddled a device change, and a new device drops the dead device's bitmaps. `tools/BitmapGateProof` plays run 26's launch on a simulated clock (image at 316 ms, nothing escapes); negative control `-p:Negative=LAUNCH` exits 1 (image at 5 s, one exception escapes). Win2D is modelled there, not run. §47.4's paint-tile upload is the same class and is still open. | no crash.log at launch, and an image draws with the page |",
}

b = open(P, "rb").read()
assert not b.startswith(b"\xef\xbb\xbf")
crlf = b.count(b"\r\n"); lf = b.count(b"\n") - crlf
print("before crlf", crlf, "lf", lf)
assert lf == 0
lines = b.decode("utf-8").split("\r\n")
for key, row in ROWS.items():
    assert row.count("|") == 4, (key, row.count("|"))
    idx = [i for i, l in enumerate(lines) if l.startswith(f"| {key} |")]
    assert len(idx) == 1, (key, idx)
    lines[idx[0]] = row
for i, l in enumerate(lines):
    if l.startswith("| 8.19 |") or l.startswith("| 8.2"):
        print(l[:12], "pipes", l.count("|"))
out = "\r\n".join(lines).encode("utf-8")
open(P, "wb").write(out)
crlf = out.count(b"\r\n"); lf = out.count(b"\n") - crlf
print("after crlf", crlf, "lf", lf, "bom", out.startswith(b"\xef\xbb\xbf"))
