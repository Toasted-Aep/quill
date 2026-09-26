"""Stage 1: rename clashing locals in tools/PanelProof/Program.cs sections 12-13 only.
Operates on bytes so CRLF endings are preserved exactly."""
import sys
p = sys.argv[1]
data = open(p, "rb").read()
marker = b"// ---- 12. \xc2\xa759.1"
i = data.find(marker)
assert i > 0, "section 12 marker not found"
head, tail = data[:i], data[i:]
tail = tail.replace(b"var shells = new (string Name, Color? Shell)[]", b"var themeSources = new (string Name, Color? Shell)[]")
tail = tail.replace(b"foreach (var (sname, shell) in shells)", b"foreach (var (sname, shell) in themeSources)")
tail = tail.replace(b"var (g2, _, a2, h2) = StatusColours(pg);", b"var (g2, _, actB, h2) = StatusColours(pg);")
tail = tail.replace(b"double r = Math.Min(Ratio(a2, g2), Ratio(a2, h2));", b"double r = Math.Min(Ratio(actB, g2), Ratio(actB, h2));")
tail = tail.replace(b"// App.xaml's InkBrush per theme dictionary", b"#if NEGATIVE_STATUS\r\n// App.xaml's InkBrush per theme dictionary")
tail = tail.replace(b"                          Convert.ToByte(hex.Substring(4, 2), 16));\r\n}\r\n", b"                          Convert.ToByte(hex.Substring(4, 2), 16));\r\n}\r\n#endif\r\n", 1)
open(p, "wb").write(head + tail)
print("ok", tail.count(b"themeSources"), tail.count(b"actB"), tail.count(b"#if NEGATIVE_STATUS"))
