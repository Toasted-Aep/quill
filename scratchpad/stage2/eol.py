"""Stage 2: measure line endings and BOM of files, in Python (grep -c on CR lies here).
Usage: python eol.py <label> <file> [<file> ...]  -- paths relative to the worktree root."""
import sys, os, hashlib

WT = r"C:\Users\irony\Downloads\Quill Gem - Fable\Quill\.claude\worktrees\screen-defects-26"
label = sys.argv[1]
for rel in sys.argv[2:]:
    p = os.path.join(WT, rel)
    if not os.path.exists(p):
        print(f"{label} {rel}: MISSING")
        continue
    b = open(p, "rb").read()
    crlf = b.count(b"\r\n")
    lf = b.count(b"\n") - crlf
    cr = b.count(b"\r") - crlf
    bom = b.startswith(b"\xef\xbb\xbf")
    kind = "CRLF" if crlf and not lf and not cr else ("LF" if lf and not crlf and not cr else "MIXED")
    print(f"{label} {rel}: {kind} crlf={crlf} lf={lf} cr={cr} bom={bom} bytes={len(b)} sha={hashlib.sha256(b).hexdigest()[:12]}")
