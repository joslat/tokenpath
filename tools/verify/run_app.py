"""Run a lab's steps exactly as the app wraps them (ScriptBuilder.Build: set -e -o pipefail, the same preamble,
the function run in a subshell with stdin from /dev/null, setsid bash -l -s), service steps in the background, stopped with INT, TERM, KILL as the app does.

Usage: python run_app.py lab.json out_root [--param k=v ...] [--sub old=new ...] 'serve:bench1,bench2' ':step' ...
Writes a bash script to stdout; run it inside WSL. Run dirs are absolute: out_root/<lab>/<step>/<ts>.
"""
import json
import pathlib
import sys

args = sys.argv[1:]
lab = json.load(open(args.pop(0), encoding="utf-8"))
out = args.pop(0)
params = {p["id"]: p["default"] for p in lab["params"]}
# Test environments in place of the learner's own. A --sub for the same path replaces its default, and is applied first.
DEFAULT_SUBS = [("~/.venvs/vllm", "/tmp/il-probe"), ("~/.venvs/aic", "/tmp/il-aic")]
subs = []
groups = []
pre = ""
while args:
    a = args.pop(0)
    if a == "--param":
        k, v = args.pop(0).split("=", 1); params[k] = v
    elif a == "--pre":
        pre += args.pop(0) + "\n"
    elif a == "--sub":
        k, v = args.pop(0).split("=", 1); subs.append((k, v))
    else:
        groups.append(a)
subs += [d for d in DEFAULT_SUBS if d[0] not in {k for k, _ in subs}]
steps = {st["id"]: st for sec in lab["sections"] for st in sec["steps"]}
TS = "20261226-180000"
# The repo as WSL sees it, worked out from where this file lives (tools/verify/run_app.py).
_repo = pathlib.Path(__file__).resolve().parents[2]
ROOT = "/mnt/" + _repo.drive[0].lower() + _repo.as_posix()[2:] if _repo.drive else _repo.as_posix()

PREAMBLE = (
    "set -e -o pipefail\n"
    "export PYTHONUNBUFFERED=1 PYTHONIOENCODING=utf-8 COLUMNS=150\n"
    "export PATH=\"$HOME/.local/bin:$PATH\"\n"
    "if [ -f \"$HOME/.inferencelabs.env\" ]; then . \"$HOME/.inferencelabs.env\"; fi\n"
    "for __v in NVIDIA_API_KEY HF_TOKEN; do __w=\"IL_WIN_$__v\"; if [ -n \"${!__w:-}\" ]; then export \"$__v=${!__w}\"; fi; unset \"$__w\"; done; unset __v __w\n"
    "if [ -z \"${NGC_API_KEY:-}\" ] && [ -n \"${NVIDIA_API_KEY:-}\" ]; then export NGC_API_KEY=\"$NVIDIA_API_KEY\"; fi\n"
    "if [ -f \"$HOME/.venvs/inferencelabs/bin/activate\" ]; then . \"$HOME/.venvs/inferencelabs/bin/activate\"; fi\n"
    f"cd '{ROOT}'\n"
)


def script(sid):
    rd = f"{out}/{lab['id']}/{sid}/{TS}"
    c = steps[sid]["command"]
    for k, v in {**params, "run_dir": rd}.items():
        c = c.replace("{{" + k + "}}", v)
    for a, b in subs:
        c = c.replace(a, b)
    body = "__il_main() {\nprintf '\\036IL_PGID=%s\\n' \"$$\"\n" + PREAMBLE + pre + c.replace("\r\n", "\n").rstrip() + "\n}\n( __il_main ) < /dev/null\n"
    return rd, check(body)


def stop(rd):
    return (f"PG=$(grep -ao $'\\036IL_PGID=[0-9]*' {rd}/console.log | head -1 | cut -d= -f2); "
            "if [ -n \"$PG\" ]; then for s in INT TERM KILL; do kill -$s -- -$PG 2>/dev/null || break; sleep 5; done; fi; sleep 3")


def check(body):
    for real in ("~/.venvs/vllm", "~/.venvs/aic", "$HOME/.venvs/vllm", "$HOME/.venvs/aic"):
        if real in body: raise SystemExit(f"unsubstituted {real} in a step script")
    return body


lines = ["#!/bin/bash", f"rm -rf {out}/{lab['id']}"]
for g in groups:
    srvs, benches = g.split(":")
    srvs = [x for x in srvs.split("+") if x]
    for n, srv in enumerate(srvs):
        rd, body = script(srv)
        ready = steps[srv].get("readyPattern") or "Application startup complete"
        lines += [f"mkdir -p {rd}", f"cat > {rd}/cmd.sh <<'XEOF'\n{body}XEOF",
                  f"setsid bash -l -s < {rd}/cmd.sh > {rd}/console.log 2>&1 & SV{n}=$!",
                  f"echo '== {srv} (service)'",
                  f"for i in $(seq 1 300); do grep -qE '{ready}' {rd}/console.log && {{ echo ready; break; }}; kill -0 $SV{n} 2>/dev/null || {{ echo '{srv} ended'; wait $SV{n}; echo \"exit $?\"; tail -6 {rd}/console.log; break; }}; sleep 2; done; sleep 3",
                  f"grep -aE 'GPU KV cache size|Model loading took' {rd}/console.log | sed 's/^.*\\] //' | cut -c1-120 || true"]
    for b in filter(None, benches.split(",")):
        rd, body = script(b)
        lines += [f"mkdir -p {rd}", f"echo '== {b}'", f"cat > {rd}/cmd.sh <<'XEOF'\n{body}XEOF",
                  f"setsid -w bash -l -s < {rd}/cmd.sh > {rd}/console.log 2>&1; echo \"exit $?\"",
                  f"tail -3 {rd}/console.log | cut -c1-200"]
    for n, srv in reversed(list(enumerate(srvs))):
        lines += [stop(f"{out}/{lab['id']}/{srv}/{TS}"), f"kill -0 $SV{n} 2>/dev/null && echo '{srv} still running!' || echo '{srv} stopped'"]
lines.append("echo done")
sys.stdout.buffer.write(("\n".join(lines) + "\n").encode("utf-8"))
