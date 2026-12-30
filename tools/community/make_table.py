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
# The same rules as the app's CardResult.Problem(): nothing that could carry a name, a path or a key.
PLAIN = re.compile(r"[A-Za-z0-9 ._()-]+")
MODEL_ID = re.compile(r"[A-Za-z0-9][A-Za-z0-9_.-]*/[A-Za-z0-9][A-Za-z0-9_.-]*")
PINNED_ENGINE = re.compile(r"vllm==\d+\.\d+\.\d+([.+-][A-Za-z0-9.]+)?")
CARD_ID = re.compile(r"[a-z0-9-]+")
PLATFORMS = {"wsl2", "linux"}
VARIANTS = {"bf16", "bf16-eager", "awq-int4"}


def is_num(v) -> bool:
    return isinstance(v, (int, float)) and not isinstance(v, bool)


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
    if not re.fullmatch(r"\d{4}-\d{2}-\d{2}", r["date"]):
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
    raw = README.read_bytes().decode("utf-8")
    eol = "\r\n" if "\r\n" in raw else "\n"           # a Windows checkout keeps its line endings
    text = raw.replace("\r\n", "\n")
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
    README.write_bytes(new.replace("\n", eol).encode("utf-8"))
    print(f"{len(results)} result(s) in the table")
    return 0


if __name__ == "__main__":
    sys.exit(main())
