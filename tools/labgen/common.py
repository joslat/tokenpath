"""Shared pieces for the lab generators (make_lab3.py ...): the vLLM start-up snippet, its chip explanations and bubbles.

Each make_labN.py writes content/labs/labN.json. Run from the repo root:  python tools/labgen/make_lab3.py
Then check every chip is explained:  python tools/labgen/chipcheck.py content/labs/lab3.json content/glossary.json
"""
import json
import os

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), "..", ".."))


def write(lab):
    # Shared annotation dicts cover several commands: keep, per step, only the keys its command contains.
    for sec in lab["sections"]:
        for st in sec["steps"]:
            cmd = st.get("command", "")
            # "--flag value" keys also stand for "--flag=value" in the command (the tokenizer splits at the =).
            st["annotations"] = {k: v for k, v in st.get("annotations", {}).items()
                                 if k in cmd or (k.startswith("--") and k.replace(" ", "=", 1) in cmd)}
    out = os.path.join(ROOT, "content", "labs", f"{lab['id']}.json")
    with open(out, "w", encoding="utf-8") as f:
        json.dump(lab, f, ensure_ascii=False, indent=2)
    print("wrote", out, "steps:", sum(len(s["steps"]) for s in lab["sections"]))


AWK_UTIL = "'BEGIN { printf \"%.2f\", (f - h) / t }')"
TRAP = "'kill $SRV 2>/dev/null; wait $SRV 2>/dev/null || true'"

# CUDA's own reading of free memory, through PyTorch in vLLM's venv: the number vLLM's start-up check compares with.
# It is lower than nvidia-smi's, partly because asking opens a CUDA context (about 150 MiB while it's open, as vLLM's
# own check does from inside its context), and in WSL by a few hundred MiB more (seen while Windows' display was
# asleep: 7,737 MiB against 7,096). A budget sized from nvidia-smi alone then makes vLLM refuse to start, so the budget
# takes the smaller. If CUDA can't be read at all, the step goes on with nvidia-smi's (|| true: the steps run with
# set -e) and vLLM's own start says what is wrong.
PY_FREE = "'import torch; print(torch.cuda.mem_get_info()[0] >> 20)'"
AWK_MIN = "'BEGIN { print (c ~ /^[0-9]+$/ && c + 0 > 0 && c + 0 < s + 0) ? c : s }')"
FREE_MSG = "\"free memory: $FREE MiB says nvidia-smi, ${CUDA:-unknown} MiB says CUDA\""
UTIL = (
    "FREE=$(nvidia-smi --query-gpu=memory.free --format=csv,noheader,nounits)\n"
    "TOTAL=$(nvidia-smi --query-gpu=memory.total --format=csv,noheader,nounits)\n"
    f"CUDA=$(~/.venvs/vllm/bin/python -c {PY_FREE} 2>/dev/null || true)\n"
    "echo " + FREE_MSG + "\n"
    "FREE=$(awk -v s=$FREE -v c=\"${CUDA:-0}\" " + AWK_MIN + "\n"
    "UTIL=$(awk -v f=$FREE -v t=$TOTAL -v h={{headroom}} " + AWK_UTIL + "\n"
    "echo \"free at start: $FREE MiB of $TOTAL MiB -> --gpu-memory-utilization $UTIL\" | tee {{run_dir}}/server.log\n"
)
# Offline: Lab 2 (or the check step) already downloaded the weights, so vLLM needn't ask Hugging Face at start-up.
# A stalled request to the Hub can otherwise hang the start for minutes.
ENV = "export HF_HUB_OFFLINE=1 VLLM_NO_USAGE_STATS=1 DO_NOT_TRACK=1 HF_HUB_DISABLE_TELEMETRY=1\n"

CUDA_ANN = {
    "CUDA=$(~/.venvs/vllm/bin/python": "Ask CUDA itself how much memory is free, through PyTorch in vLLM's venv: the number vLLM's start-up check uses. It comes out lower than nvidia-smi's, partly because asking opens a CUDA context (about 150 MiB, as vLLM's check does too), and in WSL by a few hundred MiB more, for example while Windows' display is asleep. Takes a few seconds: PyTorch loads and opens the GPU.",
    f"-c {PY_FREE}": "python -c runs this one line: mem_get_info() returns (free, total) in bytes, and >> 20 divides by 2²⁰ to get MiB.",
    "true)": "After 2>/dev/null hides PyTorch's warnings: if PyTorch or CUDA can't start, || true keeps the step going (it runs with set -e, which stops at a failed command). CUDA stays empty, nvidia-smi's number is used, and vLLM's own start says what is wrong.",
    FREE_MSG: "Show both readings, so you see when they differ.",
    "FREE=$(awk": "Keep the smaller reading: ask vLLM for more than CUDA sees and it refuses to start.",
    "s=$FREE": "awk's s: nvidia-smi's free memory.",
    'c="${CUDA:-0}"': "awk's c: CUDA's free memory. ${CUDA:-0} is 0 when CUDA couldn't be read.",
    AWK_MIN: "c when CUDA's reading is a whole number (~ /^[0-9]+$/), above 0 and smaller than s; otherwise s. + 0 makes awk compare numbers, not text.",
}

UTIL_ANN = {
    **CUDA_ANN,
    "--query-gpu": "Ask nvidia-smi for specific fields: free memory, then total memory.",
    "--format": "csv,noheader,nounits: just the number in MiB, no header and no unit.",
    "FREE=$(nvidia-smi": "$( ) runs a command and captures its output: FREE becomes the free memory in MiB.",
    "TOTAL=$(nvidia-smi": "The card's total memory in MiB.",
    "UTIL=$(awk": "Bash can't do decimals, so awk computes the fraction.",
    "-v": "awk: set a variable before its program runs.",
    "f=$FREE": "awk's f: the free memory, the smaller of the two readings.",
    "t=$TOTAL": "awk's t: the total memory.",
    "h={{headroom}}": "awk's h: the headroom parameter, in MiB.",
    '"free at start: $FREE MiB of $TOTAL MiB -> --gpu-memory-utilization $UTIL"': "Print the budget, so you see it, and start the server log with it: the report reads it back from there.",
    "-a {{run_dir}}/server.log": "tee -a appends: the server's output goes after the budget line instead of replacing it.",
    AWK_UTIL: "(free − headroom) ÷ total, to two decimals: the fraction of the whole card vLLM may use.",
    "HF_HUB_OFFLINE=1": "Don't contact Hugging Face: the weights are already in your cache (by Lab 2, or by this lab's check step). Without it vLLM checks the Hub at every start, and one stalled request can hang the start for minutes.",
    "VLLM_NO_USAGE_STATS=1": "vLLM reports anonymous usage statistics by default. This turns that off.",
    "DO_NOT_TRACK=1": "The common opt-out, which vLLM also honours.",
    "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry either.",
    "~/.venvs/vllm/bin/vllm": "The vllm command from Lab 2's venv.",
    "serve": "Start the OpenAI-compatible HTTP server: /v1/chat/completions, plus /health and /metrics.",
    "--gpu-memory-utilization $UTIL": "The fraction of the whole card's memory vLLM may use, for everything. vLLM refuses to start if that much isn't free.",
    "{{run_dir}}/server.log": "The server's log, saved with this run: the report reads numbers back from it.",
    "--disable-uvicorn-access-log": "Don't log every HTTP request. AIPerf polls /metrics during a benchmark, and each poll would add a line.",
    "--port {{port}}": "Where the server listens inside WSL.",
}
UTIL_SELF = {k: v for k, v in UTIL_ANN.items() if not k.startswith("-a ")}
UTIL_SELF[">>"] = "Append the server's output to the log, after the budget line."

SELF_ANN = {
    "SRV=$!": "$! is the process id of the server just started in the background; keep it to stop the server later.",
    TRAP: "When the step ends, however it ends, stop the server and wait until it has exited, so its GPU memory is free again.",
    "EXIT": "Run the trap when the script exits.",
    "trap": "Run a command when the script exits, even on failure: here it stops the server this step started.",
    "kill": "Send a signal to a process. With -0 it sends none: it only checks that the server is still running.",
    "sleep": "Wait before going on: here, between checks that the server is up.",
    "until": "Repeat the loop body until the condition (here: the health check) succeeds.",
    "-sf http://127.0.0.1:{{port}}/health": "vLLM answers /health with 200 once it's serving. -s is silent, -f turns any other answer into a failure.",
    "-0 $SRV": "kill -0 sends no signal, it only checks the process still exists. If the server died, show the end of its log and stop.",
    "-25": "tail -25: the last 25 lines of the log, where the error is.",
    "-E": "grep -E: extended regular expressions, so | means 'or'.",
    "-c1-160": "cut -c1-160: the first 160 characters of each line.",
    "1": "exit 1: end the step as failed.",
    "2": "sleep 2: wait two seconds between health checks.",
}


def serve(model, max_len, extra=""):
    """A service step: runs until you stop it."""
    return (UTIL + ENV +
            f"~/.venvs/vllm/bin/vllm serve {model} --port {{{{port}}}} --max-model-len {max_len} --gpu-memory-utilization $UTIL --disable-uvicorn-access-log{extra} 2>&1 | tee -a {{{{run_dir}}}}/server.log")


def self_serve(model, max_len, extra="", grep="Model loading took|Available KV cache memory|GPU KV cache size|Maximum concurrency"):
    """Start a server in the background, wait for it, then the step's own commands; the trap stops it at the end."""
    return (UTIL + ENV +
            f"~/.venvs/vllm/bin/vllm serve {model} --port {{{{port}}}} --max-model-len {max_len} --gpu-memory-utilization $UTIL --disable-uvicorn-access-log{extra} >> {{{{run_dir}}}}/server.log 2>&1 & SRV=$!\n"
            "trap " + TRAP + " EXIT\n"
            "echo \"starting vLLM in the background (its log: {{run_dir}}/server.log)\"\n"
            "until curl -sf http://127.0.0.1:{{port}}/health > /dev/null; do\n"
            "  kill -0 $SRV 2>/dev/null || { tail -25 {{run_dir}}/server.log; exit 1; }\n"
            "  sleep 2\n"
            "done\n"
            f"grep -E '{grep}' {{{{run_dir}}}}/server.log | cut -c1-160 || true\n")


# Shown when the two readings of free memory come out; Lab 2 imports it too.
FREE_BUBBLE = {"pattern": "free memory: (\\d+) MiB says nvidia-smi, (\\d+) MiB says CUDA", "kind": "info",
               "title": "Free memory: {1} MiB, or {2}", "text": "Two readings of the same card. CUDA's is lower partly because asking opens a CUDA context (about 150 MiB), as vLLM's own check does; under WSL it can be a few hundred MiB lower still while Windows' display sleeps. vLLM's start-up check reads CUDA's, so the budget below takes the smaller."}
# Shown instead when CUDA couldn't be read: the budget then rests on nvidia-smi alone.
CUDA_UNKNOWN_BUBBLE = {"pattern": "free memory: (\\d+) MiB says nvidia-smi, unknown MiB says CUDA", "kind": "warn",
                       "title": "CUDA couldn't be read", "text": "PyTorch couldn't read the GPU (vLLM's venv missing, or CUDA not starting), so the budget uses nvidia-smi's {1} MiB. If vLLM then stops, its own message below says why; Setup's GPU checks are the place to start."}
FREE_BUBBLES = [FREE_BUBBLE, CUDA_UNKNOWN_BUBBLE]

SERVER_BUBBLES = [
    {"pattern": "free at start: (\\d+) MiB of (\\d+) MiB -> --gpu-memory-utilization ([\\d.]+)", "kind": "info",
     "title": "Budget: {3} of the GPU", "text": "{1} MiB were free (the smaller of the two readings, or nvidia-smi's alone), minus the headroom you left for Windows. vLLM will use at most {3} × {2} MiB, for weights, working memory and KV cache together."},
    {"pattern": "Model loading took ([\\d.]+) GiB(?: memory)? and ([\\d.]+)", "kind": "insight", "title": "Weights: {1} GiB", "text": "Loaded in {2} s. Everything left in the budget after the weights and working memory becomes KV cache."},
    {"pattern": "GPU KV cache size: ([\\d,]+) tokens", "kind": "success", "title": "KV cache: {1} tokens", "text": "The total context that fits across all requests at once."},
    {"pattern": "Maximum concurrency for ([\\d,]+) tokens per request: ([\\d.]+)x", "kind": "insight", "title": "{2} requests of {1} tokens fit at once", "text": "Shorter requests fit more."},
    {"pattern": "Application startup complete", "kind": "success", "title": "Serving", "text": "OpenAI-compatible API on 127.0.0.1. Leave it running for the next steps."},
    {"pattern": "less than desired GPU memory utilization", "kind": "error", "title": "Not enough free GPU memory", "text": "Something took GPU memory between the check and the start. Close GPU-hungry apps, or raise the headroom parameter, then start again."},
    {"pattern": "(?i)CUDA out of memory|OutOfMemoryError", "kind": "error", "title": "Out of GPU memory", "text": "The budget was too small. Lower the max model length, raise free memory by closing apps, then start again."},
    {"pattern": "(?i)(larger than the available KV cache memory|No available memory for the cache blocks)", "kind": "error", "title": "No room for even one full request", "text": "The KV cache can't hold one request of the max model length. Lower the max model length parameter, or free GPU memory."},
    {"pattern": "(?i)IncompleteSnapshotError|We couldn't connect to|OfflineModeIsEnabled|Cannot find an appropriate cached snapshot", "kind": "error", "title": "Weights not in the cache", "text": "This step runs offline. Run this lab's check step first: it downloads anything missing. Then start again."},
    {"pattern": "Address already in use", "kind": "error", "title": "Port taken", "text": "Another server is still running on this port: stop it (a running service step, or another lab's), then start again."},
    *FREE_BUBBLES,   # last, so the positions other labs pick by stay the same
]

# vLLM's periodic stats line, every 10 s while it's busy.
STATS_BUBBLE = {"pattern": "Running: (\\d+) reqs, Waiting: (\\d+) reqs, GPU KV cache usage: ([\\d.]+)%, Prefix cache hit rate: ([\\d.]+)%",
                "kind": "info", "once": False, "title": "{1} running · {2} waiting · KV {3}% · hits {4}%",
                "text": "vLLM's own 10-second summary. The hit rate counts every prompt token since the server started."}

CHECK_VLLM = (
    "test -x ~/.venvs/vllm/bin/vllm || { echo 'No vLLM venv yet: run Lab 2 steps 2 and 3 first.'; exit 1; }\n"
    "~/.venvs/vllm/bin/python -c \"import vllm; print('vLLM', vllm.__version__)\"\n"
)
CHECK_ANN = {
    "-x ~/.venvs/vllm/bin/vllm": "test -x: is there an executable vllm in Lab 2's venv?",
    "||": "Run what follows only if the command before it failed.",
    "HF_HUB_OFFLINE=1": "First look only in your cache, without the network: if everything is there, the step ends in a second. In testing, Ubuntu's connection to huggingface.co sometimes hung for minutes.",
    "2>/dev/null": "Hide the error the cache-only attempt prints when something is missing; the download after || follows.",
    "'No vLLM venv yet: run Lab 2 steps 2 and 3 first.'": "The message you see if Lab 2's install hasn't run.",
    "1": "exit 1: stop the step as failed.",
    "test": "test checks a condition and fails if it's false.",
    "~/.venvs/vllm/bin/python": "Lab 2's venv: uv's Python 3.12 with vLLM installed.",
    "-c \"import vllm; print('vLLM', vllm.__version__)\"": "Import vLLM and print its version.",
    "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry.",
    "~/.venvs/vllm/bin/hf": "Hugging Face's CLI, installed with vLLM.",
    "download": "Fetch every file of the repo into ~/.cache/huggingface/hub. Already there? It only checks, in a second or two.",
    "--quiet": "Print only the folder, not a progress bar per file.",
}


def bench(model, rest, gpu=True):
    """An AIPerf benchmark against the server on {{port}}. gpu=False for a server that runs without your GPU (a
    mock): recording your idle GPU there would price simulated runs from your desktop's idle power."""
    telemetry = "--gpu-telemetry pynvml" if gpu else "--no-gpu-telemetry"
    return (f"HF_HUB_OFFLINE=1 aiperf profile --model {model} --url http://127.0.0.1:{{{{port}}}} --endpoint-type chat --streaming --tokenizer {model} "
            + rest + f" {telemetry} --ui simple --artifact-dir {{{{run_dir}}}}")


NO_GPU_ANN = "Record no GPU readings: this server is simulated and doesn't use your GPU, so your GPU's power says nothing about it."



BENCH_ANN = {
    "HF_HUB_OFFLINE=1": "For this command only: load the tokenizer from your Hugging Face cache without asking the Hub. This lab's first step downloaded it. In testing, Ubuntu's connection to huggingface.co sometimes hung, and AIPerf gave up after 5 minutes of waiting for it.",
    "--url http://127.0.0.1:{{port}}": "The server in WSL: no network between AIPerf and the GPU.",
    "--extra-inputs ignore_eos:true": "Every answer runs to exactly the requested length, so runs compare fairly.",
    "--gpu-telemetry pynvml": "Read your GPU's utilisation, memory, power and energy through NVIDIA's driver library while the run goes. AIPerf saves them beside the results, and its dashboard charts them (per-GPU throughput, tokens per joule).",
    "--ui simple": "Plain progress lines instead of a full-screen dashboard, so the output reads well here.",
    "--artifact-dir {{run_dir}}": "Write AIPerf's results into this run's folder, where the report finds them.",
}
