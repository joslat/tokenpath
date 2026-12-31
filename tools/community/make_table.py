"""Builds the results tables in community/README.md from community/results.

    python tools/community/make_table.py          # rewrite the tables
    python tools/community/make_table.py --check  # exit 1 if a table is out of date or a file is broken

Each file is one card result saved from a lab's report ("Share your card's result"):
- Lab 2's in community/results/*.json, in the table between <!-- results:start --> and <!-- results:end -->;
- any other lab's in community/results/<lab>/*.json, in the table between <!-- <lab>:start --> and <!-- <lab>:end -->.
  Which settings and numbers such a file holds, and the table's columns, come from the "share" block of the lab's
  report in content/labs/<lab>.json, the same block the app builds the result from.
Everything else in the README is left alone.
"""
import datetime
import json
import re
import sys
from decimal import ROUND_HALF_UP, Decimal
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RESULTS = ROOT / "community" / "results"
README = ROOT / "community" / "README.md"
LABS = ROOT / "content" / "labs"
START, END = "<!-- results:start -->", "<!-- results:end -->"
REQUIRED = {"schema": int, "card": str, "memoryGb": (int, float), "specBandwidthGbs": (int, float), "driver": str,
            "engine": str, "platform": str, "date": str, "fixedCostMs": (int, float),
            "effectiveBandwidthGbs": (int, float), "models": list}
OPTIONAL = {"cardId": str, "peakThroughputTokS": (int, float), "peakUsers": int, "usersWithinTargets": int,
            "itlTargetMs": (int, float), "ttftTargetMs": (int, float)}
# The same rules as the app's CardResult.Problem(): nothing that could carry a name, a path or a key.
PLAIN = re.compile(r"[A-Za-z0-9 ._()-]+")
MODEL_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*")
PINNED_ENGINE = re.compile(r"vllm==\d+\.\d+\.\d+([.+-][A-Za-z0-9.]+)?")
CARD_ID = re.compile(r"[a-z0-9-]+")
PLATFORMS = {"wsl2", "linux"}
VARIANTS = {"bf16", "bf16-eager", "awq-int4"}


def is_num(v) -> bool:
    """A JSON number the app can read as a finite double: not a bool, NaN, infinity or an integer past a double's range."""
    if not isinstance(v, (int, float)) or isinstance(v, bool):
        return False
    try:
        return abs(float(v)) <= sys.float_info.max
    except OverflowError:
        return False


def huge_numbers(o, where: str = "") -> list[str]:
    """Every number anywhere in a result that no double can hold (JSON allows a 400-digit integer, NaN and Infinity).
    Walked with a stack, so a deeply nested file can't overflow Python's recursion limit."""
    out, todo = [], [(o, where)]
    while todo:
        v, w = todo.pop()
        if isinstance(v, dict):
            todo.extend((x, f"{w}.{k}" if w else f"'{k}'") for k, x in reversed(list(v.items())))
        elif isinstance(v, list):
            todo.extend((x, f"{w}[{i}]") for i, x in reversed(list(enumerate(v))))
        elif isinstance(v, (int, float)) and not isinstance(v, bool) and not is_num(v):
            out.append(w)
    return out


def problems(name: str, r: dict) -> list[str]:
    out = [f"{name}: {where} isn't a finite number a double can hold" for where in huge_numbers(r)]
    if out:
        return out
    for k, t in REQUIRED.items():
        if k not in r or not isinstance(r[k], t) or isinstance(r[k], bool):
            out.append(f"{name}: '{k}' is missing or has the wrong type")
    for k in r:
        if k not in REQUIRED and k not in OPTIONAL:
            out.append(f"{name}: unknown key '{k}'")
    for k, t in OPTIONAL.items():
        if k in r and (not isinstance(r[k], t) or isinstance(r[k], bool)):
            out.append(f"{name}: '{k}' has the wrong type")
    if out:
        return out
    if r["schema"] != 1:
        out.append(f"{name}: schema {r['schema']} is not 1")
    if not PLAIN.fullmatch(r["card"]):
        out.append(f"{name}: the card's name is empty or has unexpected characters")
    if not PLAIN.fullmatch(r["driver"]):
        out.append(f"{name}: the driver is empty or has unexpected characters")
    if not PINNED_ENGINE.fullmatch(r["engine"]):
        out.append(f"{name}: the engine must be a pinned release such as vllm==0.19.1")
    if r["platform"] not in PLATFORMS:
        out.append(f"{name}: the platform must be one of {', '.join(sorted(PLATFORMS))}")
    if "cardId" in r and not CARD_ID.fullmatch(r["cardId"]):
        out.append(f"{name}: cardId must be a card file's id (lower case, digits and hyphens)")
    if r["memoryGb"] <= 0:
        out.append(f"{name}: memoryGb must be positive")
    if not good_date(r["date"]):
        out.append(f"{name}: date must be yyyy-MM-dd")
    if r["fixedCostMs"] <= 0 or r["effectiveBandwidthGbs"] <= 0 or r["specBandwidthGbs"] <= 0:
        out.append(f"{name}: the fit's numbers must be positive")
    for m in r["models"]:
        if not isinstance(m, dict) or set(m) != {"model", "weightsGb", "itlP50Ms", "variant"}:
            out.append(f"{name}: each model needs model, weightsGb, itlP50Ms and variant")
            return out
        if not isinstance(m["model"], str) or not MODEL_ID.fullmatch(m["model"]):
            out.append(f"{name}: models must be Hugging Face ids (org/name), not paths")
        if not is_num(m["weightsGb"]) or not is_num(m["itlP50Ms"]) or m["weightsGb"] <= 0 or m["itlP50Ms"] <= 0:
            out.append(f"{name}: a model's weightsGb and itlP50Ms must be positive numbers")
        if m["variant"] not in VARIANTS:
            out.append(f"{name}: a model's variant must be one of {', '.join(sorted(VARIANTS))}")
    if out:
        return out
    if len([m for m in r["models"] if m["variant"] == "bf16"]) < 2:
        out.append(f"{name}: needs two BF16 models")
    return out


def short(card: str) -> str:
    return re.sub(r"^(NVIDIA\s+)?(GeForce\s+)?", "", card.strip(), flags=re.I)


def num(v, fmt="{:.0f}"):
    return "–" if v is None else fmt.format(v)


def table(results: list[tuple[str, dict]]) -> str:
    head = ("| Card | Memory | Spec bandwidth | Fixed cost per token | Effective bandwidth | ITL, smallest model "
            "| Peak throughput | Driver · engine | Date |")
    rule = "|---|---|---|---|---|---|---|---|---|"
    if not results:
        return "\n".join([head, rule, "| *No results yet: be the first.* | | | | | | | | |"])
    rows = [head, rule]
    for _, r in sorted(results, key=lambda x: (short(x[1]["card"]), x[1]["date"])):
        small = min((m for m in r["models"] if m["variant"] == "bf16"), key=lambda m: m["weightsGb"])
        share = r["effectiveBandwidthGbs"] / r["specBandwidthGbs"] * 100
        peak = (f"{r['peakThroughputTokS']:,.0f} tok/s at {r['peakUsers']} users"
                if r.get("peakThroughputTokS") is not None and r.get("peakUsers") is not None else "–")
        rows.append(f"| {short(r['card'])} | {r['memoryGb']:g} GB | {r['specBandwidthGbs']:.0f} GB/s "
                    f"| {r['fixedCostMs']:.2f} ms | {r['effectiveBandwidthGbs']:.0f} GB/s ({share:.0f}%) "
                    f"| {small['itlP50Ms']:.2f} ms ({small['model'].split('/')[-1]}) | {peak} "
                    f"| {r['driver']} · {r['engine']} | {r['date']} |")
    return "\n".join(rows)


# ---------------------------------------------------------------- the other labs' results (share blocks)

LAB_REQUIRED = {"schema": int, "lab": str, "card": str, "memoryGb": (int, float), "driver": str, "engine": str,
                "platform": str, "date": str, "model": str, "settings": dict, "results": dict}
LAB_OPTIONAL = {"cardId": str}
KEY = re.compile(r"[a-z][A-Za-z0-9]*")


def shares() -> dict[str, dict]:
    """lab id -> its share block, for every lab whose report declares one (none when content/labs isn't there)."""
    out = {}
    for f in sorted(LABS.glob("lab*.json")) if LABS.is_dir() else []:
        lab = json.loads(f.read_text(encoding="utf-8"))
        for b in lab.get("report", []):
            if b.get("type") == "share" and isinstance(b.get("share"), dict):
                out[lab.get("id", f.stem)] = b["share"]
    return out


def lab_problems(name: str, lab: str, share: dict, r: dict) -> list[str]:
    out = [f"{name}: {where} isn't a finite number a double can hold" for where in huge_numbers(r)]
    if out:
        return out
    for k, t in LAB_REQUIRED.items():
        if k not in r or not isinstance(r[k], t) or isinstance(r[k], bool):
            out.append(f"{name}: '{k}' is missing or has the wrong type")
    for k in r:
        if k not in LAB_REQUIRED and k not in LAB_OPTIONAL:
            out.append(f"{name}: unknown key '{k}'")
    if "cardId" in r and (not isinstance(r["cardId"], str) or not CARD_ID.fullmatch(r["cardId"])):
        out.append(f"{name}: cardId must be a card file's id (lower case, digits and hyphens)")
    if out:
        return out
    if r["schema"] != 1:
        out.append(f"{name}: schema {r['schema']} is not 1")
    if r["lab"] != lab:
        out.append(f"{name}: it says lab '{r['lab']}' but sits in results/{lab}")
    if not PLAIN.fullmatch(r["card"]):
        out.append(f"{name}: the card's name is empty or has unexpected characters")
    if not PLAIN.fullmatch(r["driver"]):
        out.append(f"{name}: the driver is empty or has unexpected characters")
    if not PINNED_ENGINE.fullmatch(r["engine"]):
        out.append(f"{name}: the engine must be a pinned release such as vllm==0.19.1")
    if r["platform"] not in PLATFORMS:
        out.append(f"{name}: the platform must be one of {', '.join(sorted(PLATFORMS))}")
    if r["memoryGb"] <= 0:
        out.append(f"{name}: memoryGb must be positive")
    if not good_date(r["date"]):
        out.append(f"{name}: date must be yyyy-MM-dd")
    if not MODEL_ID.fullmatch(r["model"]):
        out.append(f"{name}: the model must be a Hugging Face id (org/name), not a path")
    for part, fields, required in (("settings", share.get("settings", []), lambda f: True),
                                   ("results", share.get("results", []), lambda f: not f.get("optional"))):
        known = {f["key"] for f in fields}
        for k, v in r[part].items():
            if k not in known or not KEY.fullmatch(k):
                out.append(f"{name}: unknown {part[:-1]} '{k}'")
            elif not is_num(v):                          # also NaN and infinity
                out.append(f"{name}: {part[:-1]} '{k}' must be a number")
        for f in fields:
            if required(f) and f["key"] not in r[part]:
                out.append(f"{name}: {part[:-1]} '{f['key']}' is missing")
    return out


def good_date(s: str) -> bool:
    """A real yyyy-MM-dd date in ASCII digits, as the app's DateOnly parse wants."""
    if not re.fullmatch(r"[0-9]{4}-[0-9]{2}-[0-9]{2}", s):
        return False
    try:
        datetime.date.fromisoformat(s)
        return True
    except ValueError:
        return False


def fmt(v: float, f: str) -> str:
    """The app's number formats: "#,0", "0.00", "x0.0" (a × in front), "%0" (a % after), "+%0" (a sign on gains)."""
    pre, post, times, plus = "", "", False, False
    while f and f[0] in "x%+":
        times, post, plus = times or f[0] == "x", "%" if f[0] == "%" else post, plus or f[0] == "+"
        f = f[1:]
    if not f:
        f = "#,0" if abs(v) >= 100 else "0.0" if abs(v) >= 10 else "0.00"
    d = len(f.split(".")[1]) if "." in f else 0
    # Halves away from zero, as .NET's custom formats round (Python's own format rounds them to even).
    try:
        q = Decimal(repr(v)).quantize(Decimal(1).scaleb(-d), rounding=ROUND_HALF_UP)
    except ArithmeticError:                      # a number too large to quantize: Python's own rounding then
        q = v
    s = f"{q:,.{d}f}" if "," in f else f"{q:.{d}f}"
    if s.startswith("-") and not any(c in "123456789" for c in s):
        s = s[1:]
    return ("×" if times else "") + ("+" if plus and v > 0 else "") + s + post


def setting(v: float) -> str:
    """4000 as "4,000", 0.5 as "0.5"."""
    return f"{v:,.0f}" if v == int(v) else f"{v:g}"


def lab_table(share: dict, results: list[tuple[str, dict]]) -> str:
    cols = [f for f in share.get("results", []) if f.get("column", True)]
    head = "| Card | Memory | Model | " + " | ".join(
        f["label"] + (f" ({f['unit']})" if f.get("unit") else "") for f in cols) + " | Settings | Driver · engine | Date |"
    rule = "|" + "---|" * (len(cols) + 6)
    if not results:
        return "\n".join([head, rule, "| *No results yet: be the first.* |" + " |" * (len(cols) + 5)])
    rows = [head, rule]
    for _, r in sorted(results, key=lambda x: (short(x[1]["card"]), x[1]["date"])):
        vals = ["–" if f["key"] not in r["results"] else fmt(r["results"][f["key"]], f.get("fmt", "")) for f in cols]
        settings = " · ".join(f"{f['label']} {setting(r['settings'][f['key']])}" + (f" {f['unit']}" if f.get("unit") else "")
                              for f in share.get("settings", []) if f["key"] in r["settings"])
        rows.append(f"| {short(r['card'])} | {r['memoryGb']:g} GB | {r['model'].split('/')[-1]} | " + " | ".join(vals)
                    + f" | {settings} | {r['driver']} · {r['engine']} | {r['date']} |")
    return "\n".join(rows)


def replace_between(text: str, start: str, end: str, table_text: str) -> str:
    return text[: text.index(start) + len(start)] + "\n" + table_text + "\n" + text[text.index(end):]


def main() -> int:
    check = "--check" in sys.argv[1:]
    results, errors = [], []
    for f in sorted(RESULTS.glob("*.json")):
        try:
            r = json.loads(f.read_text(encoding="utf-8"))
        except RecursionError:
            errors.append(f"{f.name}: nested too deeply to read")
            continue
        except ValueError as e:                  # JSONDecodeError, invalid UTF-8, or an integer of more than 4,300 digits
            errors.append(f"{f.name}: not valid JSON ({e})")
            continue
        if not isinstance(r, dict):
            errors.append(f"{f.name}: must be a JSON object")
            continue
        p = problems(f.name, r)
        errors += p
        if not p:
            results.append((f.name, r))
    raw = README.read_bytes().decode("utf-8")
    eol = "\r\n" if "\r\n" in raw else "\n"           # a Windows checkout keeps its line endings
    text = raw.replace("\r\n", "\n")
    if START not in text or END not in text:
        errors.append("community/README.md: the results markers are missing")
    lab_tables = {}
    for lab, share in shares().items():
        start, end = f"<!-- {lab}:start -->", f"<!-- {lab}:end -->"
        if start not in text or end not in text:
            errors.append(f"community/README.md: the {lab} markers are missing")
            continue
        found = []
        for f in sorted((RESULTS / lab).glob("*.json")):
            name = f"{lab}/{f.name}"
            try:
                r = json.loads(f.read_text(encoding="utf-8"))
            except RecursionError:
                errors.append(f"{name}: nested too deeply to read")
                continue
            except ValueError as e:              # JSONDecodeError, invalid UTF-8, or an integer of more than 4,300 digits
                errors.append(f"{name}: not valid JSON ({e})")
                continue
            if not isinstance(r, dict):
                errors.append(f"{name}: must be a JSON object")
                continue
            p = lab_problems(name, lab, share, r)
            errors += p
            if not p:
                found.append((name, r))
        lab_tables[lab] = (start, end, lab_table(share, found), len(found))
    if errors:
        print("\n".join(errors))
        return 1
    new = replace_between(text, START, END, table(results))
    for start, end, t, _ in lab_tables.values():
        new = replace_between(new, start, end, t)
    if check:
        if new != text:
            print("community/README.md: the results table is out of date: run python tools/community/make_table.py")
            return 1
        return 0
    README.write_bytes(new.replace("\n", eol).encode("utf-8"))
    print(f"{len(results)} Lab 2 result(s)" + "".join(f", {n} {lab}" for lab, (_, _, _, n) in lab_tables.items()))
    return 0


if __name__ == "__main__":
    sys.exit(main())
