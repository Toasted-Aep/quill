"""Stage 1: every TODO row 8.19-8.24 must still have exactly the table's column
count (unescaped | outside backticks), and the file must stay pure CRLF."""
import re
import sys

data = open(sys.argv[1], "rb").read()
print("CRLF pure:", data.count(b"\n") == data.count(b"\r\n"))
text = data.decode("utf-8")
header = next(l for l in text.splitlines() if l.startswith("| # |"))


def cols(line):
    stripped = re.sub(r"`[^`]*`", "", line)
    return stripped.count("|")


want = cols(header)
for l in text.splitlines():
    m = re.match(r"\| (8\.(19|2[0-4])) \|", l)
    if m:
        print(m.group(1), "pipes", cols(l), "expected", want, "OK" if cols(l) == want else "BAD")
