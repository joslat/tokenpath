"""The content checks CI runs, in one command (also handy before a commit):

    python tools/ci/check_content.py

1. Every lab generator reproduces the committed content/labs/labN.json exactly (edit the generator, not the JSON).
2. chipcheck: every chip of every command has an explanation, and no AIPerf command renames its exports.
3. guidecheck: every pointer, need and question in content/guide.json names a step or value that exists, and every [[term]] link a glossary entry.
4. Community results: every file in community/results is valid and community/README.md's table is up to date.
5. Every step that starts vLLM sizes its memory safely; 6. every report's share block names steps the lab has.

Exits 1 on any problem, printing what failed.
"""
import json
import subprocess
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
LABS = ROOT / "content" / "labs"
LABGEN = ROOT / "tools" / "labgen"


def run(args: list[str]) -> subprocess.CompletedProcess:
    return subprocess.run([sys.executable, *args], cwd=ROOT, capture_output=True, text=True, encoding="utf-8")


def main() -> int:
    problems: list[str] = []

    # 1. Generators reproduce the committed JSON. Lab 1 is written by hand; Lab 2's generator takes its output path.
    for gen in sorted(LABGEN.glob("make_lab*.py")):
        lab = gen.stem.removeprefix("make_")
        target = LABS / f"{lab}.json"
        before = target.read_bytes()
        try:
            r = run([str(gen), str(target)] if lab == "lab2" else [str(gen)])
            if r.returncode != 0:
                problems.append(f"{gen.name} failed:\n{r.stderr.strip()[-800:]}")
                continue
            after = target.read_bytes()
            # Compare parsed JSON: the bytes may differ only in line endings on Windows.
            if json.loads(after) != json.loads(before):
                problems.append(f"{gen.name} doesn't reproduce {target.name}: edit the generator, then run it.")
        finally:
            target.write_bytes(before)

    # 2. chipcheck on every lab.
    for lab in sorted(LABS.glob("lab*.json")):
        r = run([str(LABGEN / "chipcheck.py"), str(lab), str(ROOT / "content" / "glossary.json")])
        out = r.stdout.strip()
        if r.returncode != 0 or out:
            problems.append(f"chipcheck {lab.name}:\n{out or r.stderr.strip()}")

    # 3. guidecheck.
    r = run([str(LABGEN / "guidecheck.py")])
    if r.returncode != 0:
        problems.append(f"guidecheck:\n{(r.stdout + r.stderr).strip()[-1500:]}")

    # 4. Community results: every file is valid and the table in community/README.md is up to date.
    r = run([str(ROOT / "tools" / "community" / "make_table.py"), "--check"])
    if r.returncode != 0:
        problems.append(f"community results:\n{(r.stdout + r.stderr).strip()[-1500:]}")

    # 5. Every step that starts vLLM sizes its memory from the smaller of nvidia-smi's and CUDA's free memory (vLLM's
    #    own check reads CUDA's; under WSL nvidia-smi can report hundreds of MiB more), and explains both readings.
    for lab in sorted(LABS.glob("lab*.json")):
        for sec in json.loads(lab.read_text(encoding="utf-8")).get("sections", []):
            for st in sec.get("steps", []):
                cmd = st.get("command", "")
                if "vllm serve" not in cmd or "--gpu-memory-utilization $UTIL" not in cmd:
                    continue
                missing = [what for what, ok in (
                    ("CUDA's reading (torch.cuda.mem_get_info)", "torch.cuda.mem_get_info" in cmd),
                    ("|| true after CUDA's reading (the steps run with set -e)", "2>/dev/null || true)\necho \"free memory:" in cmd),
                    ("the smaller of the two readings", "FREE=$(awk -v s=$FREE" in cmd and cmd.index("FREE=$(awk -v s=$FREE") < cmd.index("UTIL=$(awk")),
                    ("the bubble on the two readings", any("says nvidia-smi" in b.get("pattern", "") for b in st.get("bubbles", []))),
                ) if not ok]
                if missing:
                    problems.append(f"{lab.name} {st.get('id')}: starts vLLM without " + ", ".join(missing))
                pats = [b.get("pattern") for b in st.get("bubbles", [])]
                if len(pats) != len(set(pats)):
                    problems.append(f"{lab.name} {st.get('id')}: the same bubble twice")

    # 6. A share block's steps exist: a typo would make its server check skip silently. Served maps a measured step to
    #    a service step; rivals are service steps; the engine step and the model step exist.
    for lab in sorted(LABS.glob("lab*.json")):
        j = json.loads(lab.read_text(encoding="utf-8"))
        kinds = {st.get("id"): st.get("kind") for sec in j.get("sections", []) for st in sec.get("steps", [])}
        for block in j.get("report", []):
            sh = block.get("share")
            if block.get("type") != "share" or not sh:
                continue
            bad = [f"engineStep {sh.get('engineStep', 'check')}"] if sh.get("engineStep", "check") not in kinds else []
            if sh.get("server") and kinds.get(sh["server"]) != "service":
                bad.append(f"server {sh['server']} (not a service step)")
            for step, server in sh.get("served", {}).items():
                if step not in kinds:
                    bad.append(f"served step {step}")
                if kinds.get(server) != "service":
                    bad.append(f"served server {server} (not a service step)")
            bad += [f"rival {r} (not a service step)" for r in sh.get("rivals", []) if kinds.get(r) != "service"]
            if bad:
                problems.append(f"{lab.name} share block names steps the lab doesn't have: " + ", ".join(bad))

    for p in problems:
        print("✕", p, end="\n\n")
    print("content checks:", "FAILED" if problems else "all passed")
    return 1 if problems else 0


if __name__ == "__main__":
    sys.exit(main())
