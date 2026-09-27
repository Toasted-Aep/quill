"""Stage 2: append 59.4-59.9 to CONCEPTS-REF (CRLF, no BOM) and extend 59's intro.
Measures before and after; refuses to run twice."""
import os, hashlib

WT = r"C:\Users\irony\Downloads\Quill Gem - Fable\Quill\.claude\worktrees\screen-defects-26"
DOC = os.path.join(WT, "docs", "CONCEPTS-REF-2026-08-07.md")
SEC = os.path.join(WT, "scratchpad", "stage2", "sec59_stage2.md")

b = open(DOC, "rb").read()
assert not b.startswith(b"\xef\xbb\xbf")
crlf = b.count(b"\r\n"); lf = b.count(b"\n") - crlf
print("before", "crlf", crlf, "lf", lf, "bytes", len(b))
assert lf == 0
s = b.decode("utf-8")
assert "### 59.4 " not in s, "already appended"

old_intro = ("the source, what was changed, what the harnesses prove, and what only the\r\n"
             "screen can confirm. **Quill was not launched for any of it.**")
new_intro = ("the source, what was changed, what the harnesses prove, and what only the\r\n"
             "screen can confirm. Stage 2 (2026-09-27, 59.4 to 59.9) took the run's other\r\n"
             "three findings - 8.20, 8.22 and 8.23 - and two corrections to section 58.\r\n"
             "**Quill was not launched for any of it.**")
assert s.count(old_intro) == 1
s = s.replace(old_intro, new_intro)

add = open(SEC, "rb").read().decode("utf-8").replace("\r\n", "\n").replace("\n", "\r\n")
if not s.endswith("\r\n"):
    s += "\r\n"
s += add.lstrip("\r\n") if s.endswith("\r\n\r\n") else "\r\n" + add.lstrip("\r\n")
out = s.encode("utf-8")
open(DOC, "wb").write(out)
crlf = out.count(b"\r\n"); lf = out.count(b"\n") - crlf
print("after", "crlf", crlf, "lf", lf, "bytes", len(out), "sha", hashlib.sha256(out).hexdigest()[:12])
