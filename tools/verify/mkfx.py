"""Build an app notebook for a lab's harness runs, as the app would have recorded them.
Usage: python mkfx.py lab.json runs_lab_dir harness_out
Records: a local step with its exit code; a service only if it became ready (exit 0), as StepView does."""
import json
import os
import re
import sys

lab = json.load(open(sys.argv[1], encoding="utf-8"))
root = sys.argv[2]
out = open(sys.argv[3], encoding="utf-8", errors="replace").read().splitlines()
kinds = {st["id"]: st.get("kind", "local") for sec in lab["sections"] for st in sec["steps"]}
requests = {st["id"]: st.get("requests", 0) for sec in lab["sections"] for st in sec["steps"]}

result = {}
cur = None
for line in out:
    m = re.match(r"^== (\S+)( \(service\))?$", line)
    if m:
        cur = m.group(1)
        continue
    if cur and kinds.get(cur) == "service" and line == "ready":
        result[cur] = 0
    m = re.match(r"^exit (\d+)$", line)
    if m and cur and kinds.get(cur) != "service":
        result[cur] = int(m.group(1))

runs = []
for sid, code in result.items():
    d = os.path.join(root, sid)
    if not os.path.isdir(d):
        continue
    ts = sorted(os.listdir(d))[-1]
    runs.append({"StepId": sid, "RunDir": os.path.join(d, ts), "StartedUtc": "2026-12-26T18:00:00Z", "Seconds": 60,
                 "ExitCode": code, "Requests": requests.get(sid, 0) or 0, "Kind": kinds[sid], "Model": ""})
nb = {"Predictions": {}, "Gaps": {}, "Params": {}, "Commands": {}, "Runs": runs}
json.dump(nb, open(os.path.join(root, "notebook.json"), "w", encoding="utf-8"), indent=2)
print(f"{lab['id']}: {len(runs)} runs, failed: {[r['StepId'] for r in runs if r['ExitCode']]}")
