"""Stage 1: measure line endings (and BOM) of every file named on the command line.

Prints: path  CRLF=n  LF-only=n  CR-only=n  BOM=yes/no  -> verdict
Verdict is CRLF, LF or MIXED. Run before and after every write.
"""
import sys

for path in sys.argv[1:]:
    try:
        data = open(path, "rb").read()
    except OSError as e:
        print(f"{path}: cannot read ({e})")
        continue
    crlf = data.count(b"\r\n")
    lf_only = data.count(b"\n") - crlf
    cr_only = data.count(b"\r") - crlf
    bom = data.startswith(b"\xef\xbb\xbf")
    if crlf and not lf_only and not cr_only:
        verdict = "CRLF"
    elif lf_only and not crlf and not cr_only:
        verdict = "LF"
    elif not crlf and not lf_only:
        verdict = "NO-NEWLINES"
    else:
        verdict = "MIXED"
    print(f"{path}: CRLF={crlf} LF-only={lf_only} CR-only={cr_only} BOM={'yes' if bom else 'no'} -> {verdict}")
