"""Stage 1: convert NEW files written LF by the Write tool to CRLF, matching their
neighbours. Refuses a file that is already mixed. No BOM is added."""
import sys

for path in sys.argv[1:]:
    data = open(path, "rb").read()
    crlf = data.count(b"\r\n")
    lf = data.count(b"\n")
    if crlf == lf:
        print(f"{path}: already CRLF")
        continue
    if crlf:
        print(f"{path}: MIXED, not touched")
        continue
    open(path, "wb").write(data.replace(b"\n", b"\r\n"))
    print(f"{path}: LF -> CRLF ({lf} lines)")
