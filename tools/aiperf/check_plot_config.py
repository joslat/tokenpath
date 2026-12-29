"""Check Tokenpath's AIPerf plot config against real runs: does every chart a lab shows get data?

Run it in WSL with AIPerf's venv (it uses AIPerf's own config and data loaders):

    python3 tools/aiperf/check_plot_config.py --lab lab1 runs/lab1/baseline/<stamp> runs/lab1/cal-4000/<stamp>

It composes the config the way the app does (content/aiperf/plot_config.yaml with the lab's lists from
content/aiperf/plots.json, the per-GPU charts left out when no run has GPU readings), then, for each chart, counts the
runs that have both of its metrics. A chart with no data in any run is reported; the exit code is 1 if one of the
lab's first charts gets nothing.
"""
import argparse
import json
import sys
import tempfile
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
CONTENT = ROOT / "content" / "aiperf"
MULTI_MARK = "# tokenpath:multi_run_defaults"
SINGLE_MARK = "# tokenpath:single_run_defaults"


def has_gpu(run: Path) -> bool:
    files = list(run.glob("gpu_telemetry_export.jsonl")) + list(run.glob("*/gpu_telemetry_export.jsonl"))
    return any(f.stat().st_size > 0 for f in files)


def compose(lab: str, gpu: bool) -> tuple[str, list[str], list[str]]:
    """The same rule as AiperfDashboard.ComposeConfig in the app."""
    plots = json.loads((CONTENT / "plots.json").read_text(encoding="utf-8"))
    pick = plots["labs"].get(lab, plots["default"])
    keep = lambda names: [n for n in names if gpu or n not in plots["gpu"]]
    multi, single = keep(pick["multi"]), keep(pick["single"])
    out = []
    for line in (CONTENT / "plot_config.yaml").read_text(encoding="utf-8").splitlines():
        if line.strip() == MULTI_MARK:
            out += [f"    - {n}" for n in multi]
        elif line.strip() == SINGLE_MARK:
            out += [f"    - {n}" for n in single]
        else:
            out.append(line)
    return "\n".join(out) + "\n", multi, single


def main() -> int:
    ap = argparse.ArgumentParser()
    ap.add_argument("--lab", default="default")
    ap.add_argument("runs", nargs="+", type=Path)
    a = ap.parse_args()

    from aiperf.plot.config import PlotConfig
    from aiperf.plot.core.data_loader import DataLoader
    from aiperf.plot.dashboard.utils import extract_metric_value

    gpu = any(has_gpu(r) for r in a.runs)
    text, multi, single = compose(a.lab, gpu)
    with tempfile.NamedTemporaryFile("w", suffix=".yaml", delete=False, encoding="utf-8") as f:
        f.write(text)
    cfg = PlotConfig(Path(f.name))
    specs = {s.name: s for s in cfg.get_multi_run_plot_specs()}
    print(f"lab {a.lab}: GPU readings {'yes' if gpu else 'no'}; first charts: {multi} / {single}")

    # A sweep folder holds one run per concurrency level, each in its own concurrency_N folder.
    paths = []
    for r in a.runs:
        subs = sorted(p for p in r.glob("concurrency_*") if (p / "profile_export_aiperf.json").exists())
        paths += subs or [r]
    runs = DataLoader().load_multiple_runs(paths)
    print(f"{len(runs)} runs loaded: {[r.metadata.run_name for r in runs]}")

    bad = 0
    for name in multi:
        spec = specs.get(name)
        if spec is None:
            print(f"  {name}: NOT DEFINED"); bad += 1; continue
        x, y = spec.metrics[0], spec.metrics[1]
        n = sum(1 for r in runs
                if extract_metric_value(r, x.name, x.stat or "avg") is not None
                and extract_metric_value(r, y.name, y.stat or "avg") is not None)
        print(f"  {name}: {n} of {len(runs)} runs have {x.name} and {y.name}")
        if n == 0:
            bad += 1
    single_specs = {s.name for s in cfg.get_single_run_plot_specs()}
    for name in single:
        if name not in single_specs:
            print(f"  {name}: NOT DEFINED (single run)"); bad += 1
    return 1 if bad else 0


if __name__ == "__main__":
    sys.exit(main())
