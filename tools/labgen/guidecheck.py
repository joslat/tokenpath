"""Checks content/guide.json (the learning route) against its schema, the labs, the glossary and the Setup checks.

Usage, from the repo root:  python tools/labgen/guidecheck.py [guide.json]
(The optional path checks another copy of the guide against the same labs, glossary and Setup checks.)
Prints one line per problem and exits 1; prints nothing and exits 0 when the guide is clean.

The schema is src/InferenceLabs/Model/Guide.cs. Keys are matched case-insensitively, as the app's JSON reader does,
but comments and trailing commas (which the app tolerates) are reported as a parse error here.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "content"
GUIDE = Path(sys.argv[1]).resolve() if len(sys.argv) > 1 else CONTENT / "guide.json"
READINESS = ROOT / "src" / "InferenceLabs" / "Services" / "Readiness.cs"

STAGE_IDS = ["measure", "engine", "stack", "scale"]
LAYER_IDS = {"client", "api", "router", "nim", "engine", "container", "wsl", "driver", "gpu", "fleet"}
METHOD_TITLES = ["Predict", "Measure", "Explain"]
REALNESS = {"hosted", "measured", "predicted", "simulated", "mixed"}
TOOL_PAGES = {"observe", "calculator"}
WHEN = {"while", "after"}
POINTER_TO = {"observe", "calculator"}
RECALL_IDS = ["r1", "r2", "r3"]

# Fields per object: name -> (type, required). Names are the camelCase JSON keys.
STR, INT, LIST, DICT = str, int, list, dict
SCHEMA = {
    "guide": {"intro": (STR, True), "method": (LIST, True), "layers": (LIST, True), "stages": (LIST, True),
              "labs": (DICT, True), "tools": (LIST, True)},
    "method": {"title": (STR, True), "text": (STR, True)},
    "layer": {"id": (STR, True), "name": (STR, True), "desc": (STR, True)},
    "stage": {"id": (STR, True), "title": (STR, True), "summary": (STR, True), "labs": (LIST, True)},
    "tool": {"page": (STR, True), "title": (STR, True), "text": (STR, True)},
    "lab": {"minutes": (INT, True), "realness": (STR, True), "where": (STR, True), "layers": (LIST, True),
            "teaches": (STR, True), "outcome": (STR, True), "needs": (LIST, False), "pointers": (LIST, False),
            "recall": (LIST, True)},
    "need": {"kind": (STR, True), "check": (STR, False), "lab": (STR, False), "step": (STR, False),
             "label": (STR, True), "why": (STR, True)},
    "pointer": {"step": (STR, True), "when": (STR, True), "to": (STR, True), "text": (STR, True), "value": (STR, False)},
    "recall": {"id": (STR, True), "question": (STR, True), "answer": (STR, True), "value": (STR, False), "unit": (STR, False)},
}

TERM_RX = re.compile(r"\[\[([^\]|]+)(?:\|([^\]]+))?\]\]")   # the same pattern as Views/RichText.cs
MARKUP_RX = re.compile(r"\[\[|\]\]|\*\*|`")
SETUP_ID_RX = re.compile(r"\b(?:new|KeyRow)\(\s*\"([a-z][a-z0-9-]*)\"\s*,")
LABEL_STEP_RX = re.compile(r"Lab (\d+), step (\d+)")

problems = []


def problem(where, msg):
    problems.append(f"{where}: {msg}")


def rel(path):
    try:
        return path.relative_to(ROOT).as_posix()
    except ValueError:
        return str(path)


def load(path, what):
    """Parses a JSON file, flagging object keys that repeat (case-insensitively)."""
    def pairs(items):
        seen = {}
        for k, _ in items:
            low = k.lower() if isinstance(k, str) else k
            if low in seen:
                problem(rel(path), f"key '{k}' appears twice in one object (as '{seen[low]}' and '{k}')")
            seen[low] = k
        return dict(items)
    try:
        return json.loads(path.read_text(encoding="utf-8"), object_pairs_hook=pairs)
    except FileNotFoundError:
        problem(what, f"{rel(path)} not found")
    except (json.JSONDecodeError, UnicodeDecodeError) as e:
        problem(what, f"{rel(path)} doesn't parse: {e}")
    return None


def fields(obj, kind, where):
    """Checks one object against SCHEMA[kind]; returns it keyed by the schema's names (or None if it isn't an object)."""
    if not isinstance(obj, dict):
        problem(where, f"expected an object, found {type(obj).__name__}")
        return None
    spec = SCHEMA[kind]
    by_lower = {k.lower(): k for k in spec}
    out = {}
    for k, v in obj.items():
        name = by_lower.get(k.lower())
        if name is None:
            problem(where, f"unknown key '{k}' (allowed: {', '.join(spec)})")
            continue
        typ, _ = spec[name]
        ok = isinstance(v, typ) and not (typ is int and isinstance(v, bool))
        # An optional text may be null; a list or an object may not (the app would meet a null where it expects one).
        if not ok and not (v is None and not spec[name][1] and typ is str):
            problem(where, f"'{k}' should be {'a string' if typ is str else 'a whole number' if typ is int else 'a list' if typ is list else 'an object'}")
            continue
        out[name] = v
    for name, (typ, required) in spec.items():
        if required and name not in out:
            problem(where, f"missing required key '{name}'")
    return out


def nonempty(obj, key, where):
    v = obj.get(key)
    if isinstance(v, str) and not v.strip():
        problem(where, f"'{key}' is empty")


def strings(obj, where):
    """Every (location, string) inside a parsed guide value."""
    if isinstance(obj, str):
        yield where, obj
    elif isinstance(obj, dict):
        for k, v in obj.items():
            yield from strings(v, f"{where}.{k}")
    elif isinstance(obj, list):
        for i, v in enumerate(obj):
            yield from strings(v, f"{where}[{i}]")


def lab_steps(lab):
    return [st for sec in lab.get("sections", []) for st in sec.get("steps", [])]


def step_port(lab, step):
    """The host port a server step listens on: {{port}} (also as Docker's -p {{port}}:…), or a literal --port N."""
    cmd = step.get("command", "")
    params = {p.get("id"): p.get("default") for p in lab.get("params", [])}
    m = re.search(r"--(?:http-)?port\s+(\S+)|-p\s+(\S+?):\d+", cmd)
    if not m:
        return None
    raw = m.group(1) or m.group(2)
    pm = re.fullmatch(r"\{\{(\w+)\}\}", raw)
    return str(params.get(pm.group(1))) if pm else raw


def main():
    guide = load(GUIDE, "guide")
    glossary = load(CONTENT / "glossary.json", "glossary")
    catalog = load(CONTENT / "labs" / "catalog.json", "catalog")
    if guide is None or glossary is None or catalog is None:
        return

    terms = {k.lower() for k in glossary.get("terms", {})}
    cat_ids = [e.get("id") for e in catalog.get("labs", [])]
    labs = {}
    for e in catalog.get("labs", []):
        if e.get("file"):
            d = load(CONTENT / "labs" / e["file"], f"catalog.{e.get('id')}")
            if d is not None:
                labs[e.get("id")] = d
    numbers = {lid: lab.get("number") for lid, lab in labs.items()}

    try:
        setup_ids = set(SETUP_ID_RX.findall(READINESS.read_text(encoding="utf-8")))
    except FileNotFoundError:
        setup_ids = set()
    if not setup_ids:
        problem("Readiness.cs", f"found no Setup row ids in {rel(READINESS)}")

    g = fields(guide, "guide", "guide")
    if g is None:
        return
    nonempty(g, "intro", "intro")

    # method
    method = g.get("method", [])
    if isinstance(method, list):
        if len(method) != 3:
            problem("method", f"needs exactly 3 items, has {len(method)}")
        for i, m in enumerate(method):
            mm = fields(m, "method", f"method[{i}]")
            if mm is None:
                continue
            nonempty(mm, "text", f"method[{i}]")
            if i < 3 and mm.get("title") != METHOD_TITLES[i]:
                problem(f"method[{i}]", f"title should be '{METHOD_TITLES[i]}', is '{mm.get('title')}'")

    # map layers
    layer_ids = []
    for i, layer in enumerate(g.get("layers", []) if isinstance(g.get("layers"), list) else []):
        ll = fields(layer, "layer", f"layers[{i}]")
        if ll is None:
            continue
        for k in ("id", "name", "desc"):
            nonempty(ll, k, f"layers[{i}]")
        layer_ids.append(ll.get("id"))
    for d in sorted({x for x in layer_ids if layer_ids.count(x) > 1}, key=str):
        problem("layers", f"id '{d}' appears more than once")
    if set(layer_ids) != LAYER_IDS:
        missing, extra = LAYER_IDS - set(layer_ids), set(layer_ids) - LAYER_IDS
        problem("layers", "ids must be exactly " + ", ".join(sorted(LAYER_IDS))
                + (f"; missing {', '.join(sorted(missing))}" if missing else "")
                + (f"; unexpected {', '.join(sorted(map(str, extra)))}" if extra else ""))

    # stages and route order
    route = []
    stage_ids = []
    for i, s in enumerate(g.get("stages", []) if isinstance(g.get("stages"), list) else []):
        ss = fields(s, "stage", f"stages[{i}]")
        if ss is None:
            continue
        for k in ("id", "title", "summary"):
            nonempty(ss, k, f"stages[{i}]")
        stage_ids.append(ss.get("id"))
        sl = ss.get("labs", [])
        if isinstance(sl, list):
            if not sl:
                problem(f"stages[{i}]", "lists no labs")
            for lid in sl:
                if lid not in cat_ids:
                    problem(f"stages[{i}] ({ss.get('id')})", f"lab '{lid}' isn't in content/labs/catalog.json")
                route.append(lid)
    if stage_ids != STAGE_IDS:
        problem("stages", f"ids must be exactly {', '.join(STAGE_IDS)}, in that order; found {', '.join(map(str, stage_ids))}")
    for lid in cat_ids:
        n = route.count(lid)
        if n != 1:
            problem("stages", f"lab '{lid}' is in {n} stages; every catalog lab must be in exactly one")
    order = {lid: i for i, lid in enumerate(route)}

    # tools
    pages = []
    for i, t in enumerate(g.get("tools", []) if isinstance(g.get("tools"), list) else []):
        tt = fields(t, "tool", f"tools[{i}]")
        if tt is None:
            continue
        nonempty(tt, "title", f"tools[{i}]")
        nonempty(tt, "text", f"tools[{i}]")
        pages.append(tt.get("page"))
        if tt.get("page") not in TOOL_PAGES:
            problem(f"tools[{i}]", f"page must be one of {', '.join(sorted(TOOL_PAGES))}, is '{tt.get('page')}'")
    if sorted(pages, key=str) != sorted(TOOL_PAGES):
        problem("tools", f"needs one hint for each of {', '.join(sorted(TOOL_PAGES))}; found {', '.join(map(str, pages)) or 'none'}")

    # labs
    lab5 = labs.get("lab5", {})
    observe_port = str({p.get("id"): p.get("default") for p in lab5.get("params", [])}.get("port", "8000"))
    entries = g.get("labs", {}) if isinstance(g.get("labs"), dict) else {}
    for lid in cat_ids:
        if lid not in entries:
            problem("labs", f"no entry for '{lid}'")
    for lid, entry in entries.items():
        where = f"labs.{lid}"
        if lid not in cat_ids:
            problem(where, "isn't a lab in content/labs/catalog.json")
            continue
        e = fields(entry, "lab", where)
        if e is None:
            continue
        lab = labs.get(lid, {})
        steps = {st.get("id"): st for st in lab_steps(lab)}
        values = set(lab.get("values", {}))

        m = e.get("minutes")
        if isinstance(m, int) and not isinstance(m, bool):
            if m <= 0:
                problem(where, f"minutes must be above 0, is {m}")
            elif (m >= 30 and m % 15) or (m < 30 and m % 5):
                problem(where, f"minutes {m} isn't rounded (to 15, or to 5 under 30)")
        if e.get("realness") not in REALNESS:
            problem(where, f"realness must be one of {', '.join(sorted(REALNESS))}, is '{e.get('realness')}'")
        for k in ("where", "teaches", "outcome"):
            nonempty(e, k, where)
        lls = e.get("layers", [])
        if isinstance(lls, list):
            if not lls:
                problem(where, "layers is empty")
            for x in lls:
                if x not in LAYER_IDS:
                    problem(where, f"layer '{x}' isn't a map layer id")
            for d in sorted({x for x in lls if lls.count(x) > 1}, key=str):
                problem(where, f"layer '{d}' is listed twice")

        # needs
        for i, n in enumerate(e.get("needs") or []):
            nw = f"{where}.needs[{i}]"
            nn = fields(n, "need", nw)
            if nn is None:
                continue
            nonempty(nn, "label", nw)
            nonempty(nn, "why", nw)
            kind = nn.get("kind")
            if kind == "setup":
                if not nn.get("check"):
                    problem(nw, "a setup need needs 'check'")
                elif nn["check"] not in setup_ids:
                    problem(nw, f"check '{nn['check']}' isn't a Setup row id in Readiness.cs ({', '.join(sorted(setup_ids))})")
                # Optionally the earlier lab step that provides it (uv and AIPerf: Lab 1), which settles it when
                # Setup hasn't checked: both or neither.
                nl, ns = nn.get("lab"), nn.get("step")
                if bool(nl) != bool(ns):
                    problem(nw, "a setup need names both 'lab' and 'step' of the step that provides it, or neither")
                elif nl:
                    if nl not in labs:
                        problem(nw, f"lab '{nl}' doesn't exist")
                    elif ns not in {st.get("id") for st in lab_steps(labs[nl])}:
                        problem(nw, f"{nl} has no step '{ns}'")
                    elif nl in order and lid in order and order[nl] >= order[lid]:
                        problem(nw, f"its providing step is in {nl}, which isn't earlier in the route than {lid}")
            elif kind == "step":
                if nn.get("check"):
                    problem(nw, "a step need takes 'lab' and 'step', not 'check'")
                nl, ns = nn.get("lab"), nn.get("step")
                if not nl or not ns:
                    problem(nw, "a step need needs both 'lab' and 'step'")
                elif nl not in labs:
                    problem(nw, f"lab '{nl}' doesn't exist")
                elif ns not in {st.get("id") for st in lab_steps(labs[nl])}:
                    problem(nw, f"{nl} has no step '{ns}'")
                elif nl == lid:
                    problem(nw, "a lab can't need its own step (its own install steps aren't needs)")
                elif nl in order and lid in order and order[nl] > order[lid]:
                    problem(nw, f"needs {nl}, which comes later in the route than {lid}")
            else:
                problem(nw, f"kind must be 'setup' or 'step', is '{kind}'")
            # "(Lab N, step M)" in a label must name that step.
            for ln, sn in LABEL_STEP_RX.findall(nn.get("label", "")):
                target = next((x for x, num in numbers.items() if str(num) == ln), None)
                tsteps = lab_steps(labs[target]) if target else []
                k = int(sn)
                if not target or not 1 <= k <= len(tsteps):
                    problem(nw, f"label names Lab {ln}, step {sn}, which doesn't exist")
                elif nn.get("lab") == target and tsteps[k - 1].get("id") != nn.get("step"):
                    problem(nw, f"label says Lab {ln}, step {sn} ('{tsteps[k - 1].get('id')}'), but the need is step '{nn.get('step')}'")

        # pointers
        ps = e.get("pointers") or []
        if len(ps) > 3:
            problem(where, f"has {len(ps)} pointers; at most 3")
        for i, p in enumerate(ps):
            pw = f"{where}.pointers[{i}]"
            pp = fields(p, "pointer", pw)
            if pp is None:
                continue
            nonempty(pp, "text", pw)
            st = steps.get(pp.get("step"))
            if st is None:
                problem(pw, f"{lid} has no step '{pp.get('step')}'")
            if pp.get("when") not in WHEN:
                problem(pw, f"when must be 'while' or 'after', is '{pp.get('when')}'")
            to = pp.get("to")
            if to not in POINTER_TO:
                problem(pw, f"to must be 'observe' or 'calculator', is '{to}'")
            if to == "observe":
                if pp.get("value"):
                    problem(pw, "only a calculator pointer takes a value")
                if st is not None:
                    if st.get("kind") != "service":
                        problem(pw, f"an Observe pointer needs a service step; '{st.get('id')}' is '{st.get('kind')}'")
                    cmd = st.get("command", "")
                    if "vllm serve" not in cmd and "nvcr.io/nim/" not in cmd:
                        problem(pw, f"step '{st.get('id')}' doesn't run a vLLM or NIM server that Observe can read")
                    port = step_port(lab, st)
                    if port is None:
                        problem(pw, f"can't tell which port step '{st.get('id')}' serves on")
                    elif port != observe_port and f"127.0.0.1:{port}" not in pp.get("text", ""):
                        problem(pw, f"step '{st.get('id')}' serves on port {port}, not Observe's {observe_port}: say 127.0.0.1:{port} in the text")
            if to == "calculator" and pp.get("value") and pp["value"] not in values:
                problem(pw, f"value '{pp['value']}' isn't in {lid}'s values")

        # recall
        rs = e.get("recall", [])
        if isinstance(rs, list):
            ids = []
            for i, r in enumerate(rs):
                rw = f"{where}.recall[{i}]"
                rr = fields(r, "recall", rw)
                if rr is None:
                    continue
                ids.append(rr.get("id"))
                nonempty(rr, "question", rw)
                nonempty(rr, "answer", rw)
                v = rr.get("value")
                if v is not None and v not in values:
                    problem(rw, f"value '{v}' isn't in {lid}'s values" + ("" if values else " (it has none)"))
                if v is not None and rr.get("unit") is None:
                    problem(rw, "a recall item with a value needs a unit (\"\" when it has none)")
                if v is None and rr.get("unit") is not None:
                    problem(rw, "unit without a value")
            if ids != RECALL_IDS:
                problem(where, f"recall needs exactly 3 items with ids r1, r2, r3; found {', '.join(map(str, ids)) or 'none'}")

    # [[term]] links anywhere must exist; fields the app shows as plain text must carry no markup.
    plain = re.compile(r"\.(question|teaches|where|label|why|title|name|desc|summary|unit)$", re.IGNORECASE)
    for loc, text in strings(g, "guide"):
        for m in TERM_RX.finditer(text):
            if m.group(1).strip().lower() not in terms:
                problem(loc, f"[[{m.group(1)}]] isn't a term in content/glossary.json")
        if plain.search(loc) and MARKUP_RX.search(text):
            problem(loc, "markup ([[term]], ** or `) in a field shown as plain text")


if __name__ == "__main__":
    main()
    for p in problems:
        print(p)
    sys.exit(1 if problems else 0)
