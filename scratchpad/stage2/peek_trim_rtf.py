"""Stage 2 (8.22): print the RTF of every text box in the run-26 TRIM/LIST seed
and after-state, so the card extractor can be tested on the real shapes."""
import json, sys

VP = r"C:\Users\irony\AppData\Local\Temp\claude\C--Users-irony\d1e9afe8-2908-4332-9c84-a9c3dec3acef\scratchpad\vp26"
for name in ["p2-trim1-after-TRIM.json", "p2-trim1-after-LIST.json", "p2-trim1-seedpages.json"]:
    path = VP + "\\" + name
    try:
        data = json.load(open(path, encoding="utf-8-sig"))
    except Exception as ex:
        print(name, "ERR", ex)
        continue
    print("=====", name, type(data).__name__)

    def walk(o, depth=0):
        if isinstance(o, dict):
            if "Rtf" in o and isinstance(o["Rtf"], str):
                r = o["Rtf"]
                print("--- Rtf len", len(r))
                print(r[:700].encode("unicode_escape").decode("ascii"))
            for v in o.values():
                walk(v, depth + 1)
        elif isinstance(o, list):
            for v in o:
                walk(v, depth + 1)
    walk(data)
