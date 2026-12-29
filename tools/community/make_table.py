"""Builds the results table in community/README.md from community/results/*.json.

    python tools/community/make_table.py          # rewrite the table
    python tools/community/make_table.py --check  # exit 1 if the table is out of date or a file is broken

Each file is one card result saved from Lab 2's report ("Share your card's result"). The table sits between the
<!-- results:start --> and <!-- results:end --> markers; everything else in the README is left alone.
"""
import json
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
RESULTS = ROOT / "community" / "results"
README = ROOT / "community" / "README.md"
START, END = "<!-- results:start -->", "<!-- results:end -->"
REQUIRED = {"schema": int, "card": str, "memoryGb": (int, float), "specBandwidthGbs": (int, float), "driver": str,
            "engine": str, "platform": str, "date": str, "fixedCostMs": (int, float),
            "effectiveBandwidthGbs": (int, float), "models": list}
OPTIONAL = {"cardId": str, "peakThroughputTokS": (int, float), "peakUsers": int, "usersWithinTargets": int,
            "itlTargetMs": (int, float), "ttftTargetMs": (int, float)}


def problems(name: str, r: dict) -> list[str]:
    out = []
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
    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}", r["date"]):
        out.append(f"{name}: date must be yyyy-MM-dd")
    if r["fixedCostMs"] <= 0 or r["effectiveBandwidthGbs"] <= 0 or r["specBandwidthGbs"] <= 0:
        out.append(f"{name}: the fit's numbers must be positive")
    bf16 = [m for m in r["models"] if isinstance(m, dict) and m.get("variant") == "bf16"]
    if len(bf16) < 2:
        out.append(f"{name}: needs two BF16 models")
    for m in r["models"]:
        if not isinstance(m, dict) or set(m) != {"model", "weightsGb", "itlP50Ms", "variant"}:
            out.append(f"{name}: each model needs model, weightsGb, itlP50Ms and variant")
            break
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


def main() -> int:
    check = "--check" in sys.argv[1:]
    results, errors = [], []
    for f in sorted(RESULTS.glob("*.json")):
        try:
            r = json.loads(f.read_text(encoding="utf-8"))
        except json.JSONDecodeError as e:
            errors.append(f"{f.name}: not valid JSON ({e})")
            continue
        if not isinstance(r, dict):
            errors.append(f"{f.name}: must be a JSON object")
            continue
        p = problems(f.name, r)
        errors += p
        if not p:
            results.append((f.name, r))
    text = README.read_text(encoding="utf-8")
    if START not in text or END not in text:
        errors.append("community/README.md: the results markers are missing")
    if errors:
        print("\n".join(errors))
        return 1
    new = text[: text.index(START) + len(START)] + "\n" + table(results) + "\n" + text[text.index(END):]
    if check:
        if new != text:
            print("community/README.md: the results table is out of date: run python tools/community/make_table.py")
            return 1
        return 0
    README.write_text(new, encoding="utf-8", newline="\n")
    print(f"{len(results)} result(s) in the table")
    return 0


if __name__ == "__main__":
    sys.exit(main())
