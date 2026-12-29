"""Python copy of CommandTokenizer: lists annotation keys that match no chip in their step's command."""
import json, re, sys
OPS = {"&&", "||", "|", ";", "&", ">", ">>"}
VALUELESS = {"--streaming", "--network-latency-automatic", "--no-server-metrics", "--no-gpu-telemetry", "--show-trace-timing",
             "--version", "--help", "-sS", "-LsSf", "-s", "-S", "-L", "-f", "-v", "--no-enable-prefix-caching", "--apply-chat-template", "--quiet"}
def split_words(line):
    words, sb, q = [], "", ""
    def flush():
        nonlocal sb
        if not sb: return
        w = sb; sb = ""
        if len(w) > 1 and w.endswith(";") and not w.endswith("\\;"): words.extend([w[:-1], ";"])
        else: words.append(w)
    for i, c in enumerate(line):
        if q:
            sb += c
            if c == q and (q == "'" or line[i-1] != "\\"): q = ""
            continue
        if c in "'\"": q = c; sb += c; continue
        if c.isspace(): flush(); continue
        sb += c
    flush(); return words
def is_assign(w): return re.match(r"^[A-Za-z_][A-Za-z0-9_]*=", w) is not None
def chips(cmd):
    out = []
    text = re.sub(r"\\\n\s*", " ", cmd)
    for line in text.split("\n"):
        if not line.strip(): continue
        ws = split_words(line); exp = True; i = 0
        while i < len(ws):
            w = ws[i]
            if w in OPS: out.append(("op", w, None)); exp = True; i += 1; continue
            if exp and not w.startswith("-") and not is_assign(w): out.append(("cmd", w, None)); exp = False; i += 1; continue
            if is_assign(w) and exp: out.append(("word", w, None)); i += 1; continue
            exp = False
            if w.startswith("-") and len(w) > 1 and w not in VALUELESS:
                eq = w.find("=")
                if w.startswith("--") and eq > 2: out.append(("flag", w[:eq], w[eq+1:])); i += 1; continue
                if i + 1 < len(ws) and not ws[i+1].startswith("-") and ws[i+1] not in OPS:
                    out.append(("flag", w, ws[i+1])); i += 2; continue
            out.append(("flag" if w.startswith("-") else "word", w, None)); i += 1
    return out
lab = json.load(open(sys.argv[1], encoding="utf-8"))
glossary = json.load(open(sys.argv[2], encoding="utf-8"))
for sec in lab["sections"]:
    for st in sec["steps"]:
        cs = chips(st.get("command", ""))
        keys = set()
        for k, raw, val in cs:
            keys.add(raw)
            if val is not None: keys.add(f"{raw} {val}")
        bad = [a for a in st.get("annotations", {}) if a not in keys]
        unexplained = sorted({raw for k, raw, val in cs if k in ("cmd", "word") and raw not in st.get("annotations", {}) and raw not in glossary["words"] and "{{" not in raw and raw not in glossary["flags"]})
        uflags = sorted({raw for k, raw, val in cs if k == "flag" and raw not in glossary["flags"] and raw not in st.get("annotations", {}) and not (val and f"{raw} {val}" in st.get("annotations", {}))})
        # aiperf plot (the report's "AIPerf's dashboard" button) only finds runs saved under AIPerf's default names.
        renamed = [f for f in ("--profile-export-prefix", "--profile-export-file") if f in st.get("command", "")]
        if renamed:
            print(f"[{st['id']}]")
            print("   AIPerf's dashboard can't find runs saved with:", renamed)
        if bad or unexplained or uflags:
            print(f"[{st['id']}]")
            if bad: print("   keys matching no chip:", bad)
            if uflags: print("   flags with no explanation:", uflags)
            if unexplained: print("   words with no explanation:", unexplained)
