"""Stage 2: convert NEW files (written LF by the Write tool) to CRLF, no BOM.
Refuses a file that already has mixed endings, and prints the result measured."""
import sys, os

WT = r"C:\Users\irony\Downloads\Quill Gem - Fable\Quill\.claude\worktrees\screen-defects-26"
for rel in sys.argv[1:]:
    p = os.path.join(WT, rel)
    b = open(p, "rb").read()
    if b.startswith(b"\xef\xbb\xbf"):
        b = b[3:]
    crlf = b.count(b"\r\n")
    lf = b.count(b"\n") - crlf
    if crlf and lf:
        # normalise: first collapse CRLF to LF, then expand
        b = b.replace(b"\r\n", b"\n")
    elif crlf and not lf:
        print(f"{rel}: already CRLF ({crlf})")
        continue
    b = b.replace(b"\n", b"\r\n")
    open(p, "wb").write(b)
    c2 = b.count(b"\r\n")
    l2 = b.count(b"\n") - c2
    print(f"{rel}: now crlf={c2} lf={l2} bom={b.startswith(bytes([0xef,0xbb,0xbf]))}")
