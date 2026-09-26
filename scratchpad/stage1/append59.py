"""Stage 1: append section 59 (scratchpad/stage1/sec59.md, LF) to CONCEPTS-REF
(CRLF), refusing if a section 59 already exists. Bytes in, bytes out; CRLF kept."""
import re
import sys

ref, sec = sys.argv[1], sys.argv[2]
data = open(ref, "rb").read()
assert data.count(b"\n") == data.count(b"\r\n"), "CONCEPTS-REF is not pure CRLF"
if re.search(rb"^## 59\b", data, re.M):
    sys.exit("section 59 already present - not appending twice")
body = open(sec, "rb").read()
assert b"\r" not in body, "section text is expected LF"
if not data.endswith(b"\r\n"):
    data += b"\r\n"
data += body.replace(b"\n", b"\r\n")
open(ref, "wb").write(data)
print("appended", body.count(b"\n"), "lines")
