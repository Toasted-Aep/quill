"""Stage 2: shell scripts must stay LF (sh reads a CR as part of the command)."""
import sys, os
WT = r"C:\Users\irony\Downloads\Quill Gem - Fable\Quill\.claude\worktrees\screen-defects-26"
for rel in sys.argv[1:]:
    p = os.path.join(WT, rel)
    b = open(p, "rb").read().replace(b"\r\n", b"\n")
    open(p, "wb").write(b)
    print(rel, "crlf", b.count(b"\r\n"), "lf", b.count(b"\n"))
