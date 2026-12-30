"""Writes content/labs/lab2.json. Kept as a script so the commands' quoting stays readable."""
import json, sys
from common import UTIL, CUDA_ANN, FREE_BUBBLES   # the memory budget, shared with every lab that starts vLLM

OUT = sys.argv[1]

AWK_UTIL = "'BEGIN { printf \"%.2f\", (f - h) / t }')"
TRAP = "'kill $SRV 2>/dev/null; wait $SRV 2>/dev/null || true'"
AWK_BW = "'BEGIN { printf \"memory bandwidth: %.0f GB/s (%d MHz x 2 transfers per clock x %d-bit bus / 8)\\n\", mhz * 2 * bits / 8 / 1000, mhz, bits }'"
AWK_GB = "'BEGIN { printf \"%s: %.2f GB of weights (%.2f GiB)\\n\", m, b / 1e9, b / 2^30 }'"
PY_CHECK = "\"import torch, vllm; print('vllm', vllm.__version__, '| torch', torch.__version__, '| CUDA', torch.version.cuda, '| GPU visible:', torch.cuda.is_available())\""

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
    "--max-model-len": "Longest request (prompt + answer) vLLM accepts.",
    AWK_UTIL: "(free − headroom) ÷ total, to two decimals: the fraction of the whole card vLLM may use.",
    "HF_HUB_OFFLINE=1": "Load the weights from the local cache without asking huggingface.co. Step 1 downloaded them; WSL's connection to the Hub sometimes hangs, which would stall the start.",
    "VLLM_NO_USAGE_STATS=1": "vLLM reports anonymous usage statistics by default. This turns that off.",
    "DO_NOT_TRACK=1": "The common opt-out, which vLLM also honours.",
    "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry either.",
    "~/.venvs/vllm/bin/vllm": "The vllm command from its own venv.",
    "serve": "Start the OpenAI-compatible HTTP server: /v1/chat/completions, plus /health and /metrics.",
    "--gpu-memory-utilization $UTIL": "The fraction of the whole card's memory vLLM may use, for everything. vLLM refuses to start if that much isn't free.",
    "{{run_dir}}/server.log": "The server's log, saved with this run: the report reads the weights and KV-cache numbers back from it.",
    "--disable-uvicorn-access-log": "Don't log every HTTP request. AIPerf polls /metrics every second during a benchmark, and each poll would add a line, burying the useful ones.",
}

# Steps that start their own server append with >> instead of tee -a.
UTIL_SELF = {k: v for k, v in UTIL_ANN.items() if not k.startswith("-a ")}
UTIL_SELF[">>"] = "Append the server's output to the log, after the budget line."

NOSTATS = "export HF_HUB_OFFLINE=1 VLLM_NO_USAGE_STATS=1 DO_NOT_TRACK=1 HF_HUB_DISABLE_TELEMETRY=1\n"


def serve(model, max_len, extra=""):
    return (UTIL + NOSTATS +
            f"~/.venvs/vllm/bin/vllm serve {model} --port {{{{port}}}} --max-model-len {max_len} --gpu-memory-utilization $UTIL --disable-uvicorn-access-log{extra} 2>&1 | tee -a {{{{run_dir}}}}/server.log")


def self_serve(model, max_len, extra=""):
    """Start a server in the background, wait for it, benchmark, stop it: one step, nothing left running."""
    return (UTIL + NOSTATS +
            f"~/.venvs/vllm/bin/vllm serve {model} --port {{{{port}}}} --max-model-len {max_len} --gpu-memory-utilization $UTIL --disable-uvicorn-access-log{extra} >> {{{{run_dir}}}}/server.log 2>&1 & SRV=$!\n"
            "trap " + TRAP + " EXIT\n"
            "echo \"starting vLLM in the background (its log: {{run_dir}}/server.log)\"\n"
            "until curl -sf http://127.0.0.1:{{port}}/health > /dev/null; do\n"
            "  kill -0 $SRV 2>/dev/null || { tail -25 {{run_dir}}/server.log; exit 1; }\n"
            "  sleep 2\n"
            "done\n"
            "grep -E 'Model loading took|GPU KV cache size|Maximum concurrency|Graph capturing finished|Enforce eager set|Using awq_marlin kernel|Using [A-Za-z0-9]*Marlin[A-Za-z0-9]*Kernel' {{run_dir}}/server.log | cut -c1-160 || true\n")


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


def bench_c1(model):
    return (f"HF_HUB_OFFLINE=1 aiperf profile --model {model} --url http://127.0.0.1:{{{{port}}}} --endpoint-type chat --streaming "
            f"--tokenizer {model} --isl 128 --osl 256 --extra-inputs ignore_eos:true --concurrency 1 --request-count 16 "
            "--warmup-request-count 2 --gpu-telemetry pynvml --ui simple --artifact-dir {{run_dir}}")


SERVER_BUBBLES = [
    {"pattern": "free at start: (\\d+) MiB of (\\d+) MiB -> --gpu-memory-utilization ([\\d.]+)", "kind": "info",
     "title": "Budget: {3} of the GPU", "text": "{1} MiB were free (the smaller reading), minus the headroom you left for Windows. vLLM will use at most {3} × {2} MiB, for weights, working memory and KV cache together."},
    {"pattern": "pin_memory=False.*WSL", "kind": "info", "title": "WSL detected", "text": "vLLM turns off pinned host memory under WSL. It only slows copies between CPU and GPU, which decode doesn't do."},
    {"pattern": "Model loading took ([\\d.]+) GiB(?: memory)? and ([\\d.]+)", "kind": "insight", "title": "Weights: {1} GiB", "text": "This is what every decode step has to read. Divide by your bandwidth for the floor: {1} GiB × 1.074 GB/GiB ÷ {{bandwidth}} GB/s."},
    {"pattern": "torch\\.compile (?:takes|took) ([\\d.]+) ?s in total", "kind": "info", "title": "Compiled in {1} s", "text": "torch.compile fuses the model's small operations into fewer kernels. It's cached, so the next start is faster."},
    {"pattern": "Available KV cache memory: ([\\d.]+) GiB", "kind": "insight", "title": "{1} GiB left for the KV cache", "text": "Budget − weights − the activation peak measured by a dummy forward pass. Every byte that's left becomes KV cache."},
    {"pattern": "GPU KV cache size: ([\\d,]+) tokens", "kind": "success", "title": "KV cache: {1} tokens", "text": "Compare with your prediction. This is the total context that fits across all requests at once, at this model's KV bytes per token."},
    {"pattern": "Maximum concurrency for ([\\d,]+) tokens per request: ([\\d.]+)x", "kind": "insight", "title": "{2} requests of {1} tokens fit at once", "text": "Shorter requests fit more. The sweep uses 768 tokens per request (512 in + 256 out)."},
    {"pattern": "Graph capturing finished in ([\\d.]+) secs?, took ([\\d.]+) GiB", "kind": "info", "title": "CUDA graphs captured ({2} GiB)", "text": "vLLM records each batch size's sequence of kernel launches once, then replays it with one call. That removes most per-token launch overhead."},
    {"pattern": "Application startup complete", "kind": "success", "title": "Serving", "text": "OpenAI-compatible API on 127.0.0.1. Leave it running for the next steps."},
    {"pattern": "less than desired GPU memory utilization", "kind": "error", "title": "Not enough free GPU memory", "text": "Something took GPU memory between the check and the start. Close GPU-hungry apps, or raise the headroom parameter, then start again."},
    {"pattern": "(?i)CUDA out of memory|OutOfMemoryError", "kind": "error", "title": "Out of GPU memory", "text": "The budget was too small for weights plus working memory. Lower the max model length, raise free memory by closing apps, then start again."},
    {"pattern": "(?i)(larger than the available KV cache memory|No available memory for the cache blocks)", "kind": "error", "title": "No room for even one full request", "text": "The KV cache can't hold one request of the max model length. Lower the max model length parameter, or free GPU memory."},
    {"pattern": "Address already in use", "kind": "error", "title": "Port taken", "text": "Another server is still running on this port: stop it (a running service step, or another lab's), then start again."},
    *FREE_BUBBLES,   # last, so the positions other labs pick by stay the same
]

lab = {
    "id": "lab2",
    "number": 2,
    "status": "ready",
    "title": "Decode floor and the throughput–latency curve",
    "tags": ["Free", "About 1 hour", "Your RTX 3070, in WSL"],
    "why": (
        "Serve a model on your own GPU with [[vLLM]] and measure the two numbers sizing is built on. "
        "First the [[decode floor]]: at one user, every token needs one pass over all the weights, so [[ITL]] can't beat "
        "weight bytes ÷ [[memory bandwidth]]. Then the [[throughput–latency curve]]: add users until something runs out, "
        "and find how many users one instance serves inside your [[SLO]].\n\n"
        "This lab was first written for a rented H100 and Llama 3.1 8B. Here it runs on an 8 GB consumer GPU, and it was tested on an RTX 3070 (448 GB/s), with "
        "Qwen3 0.6B and 1.7B: smaller numbers, same physics, and nothing between you and the GPU. "
        "Two models of different sizes let you split ITL into **bandwidth** and **fixed overhead** with a straight line, "
        "the way Lab 1 split TTFT into prefill and network."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "vllm_spec", "label": "vLLM version", "default": "vllm==0.19.1",
         "help": "0.19.1 is the newest vLLM built on CUDA 12, which your driver 560.94 (CUDA 12.6) runs. vLLM 0.20 and newer need CUDA 13, so a Windows driver 580 or newer; after updating the driver you can write plain vllm here."},
        {"id": "model_small", "label": "Small model", "default": "Qwen/Qwen3-0.6B",
         "help": "{{model_small.params}} parameters, {{model_small.weights_gb}} GB of weights. Public on Hugging Face. Small enough to leave most of your budget for KV cache, so the sweep runs on it."},
        {"id": "model_big", "label": "Bigger model", "default": "Qwen/Qwen3-1.7B",
         "help": "{{model_big.params}} parameters, {{model_big.weights_gb}} GB of weights against the {{model_small.name}}'s {{model_small.weights_gb}}: more bytes to read per token. On an 8 GB card the 1.7B fits only because the lab keeps its context short. The text quotes the model you set here; for one content/models.json doesn't list, it shows ? where it would quote a size."},
        {"id": "model_q4", "label": "4-bit model (optional step)", "default": "Qwen/Qwen3-4B-AWQ",
         "help": "{{model_q4.params}} parameters stored in {{model_q4.bits}} bits, {{model_q4.weights_gb}} GB of weights, against the bigger model's {{model_big.params}} parameters in {{model_big.weights_gb}} GB."},
        {"id": "port", "label": "Server port", "default": "8000", "help": "Where vLLM listens inside WSL. AIPerf talks to http://127.0.0.1:<port>."},
        {"id": "headroom", "label": "Headroom for Windows (MiB)", "default": "512",
         "help": "GPU memory left free when vLLM starts. Windows draws your desktop on the same GPU and grows its share when apps open windows; too little headroom and vLLM can run out mid-run."},
        {"id": "max_len", "label": "Max model length, small model", "default": "2048", "help": "Longest request (prompt + answer) vLLM accepts. The sweep's requests are 768 tokens."},
        {"id": "max_len_big", "label": "Max model length, bigger model", "default": "1024",
         "help": "Kept short so the {{model_big.name}}'s KV cache can hold at least one full request in what's left after its weights. The one-user run needs 384 tokens."},
        {"id": "bus_bits", "label": "Memory bus width (bits)", "default": "256", "gpu": "busBits",
         "help": "Your card's memory bus. nvidia-smi doesn't report it, so it comes from the card Setup recognised. For a card Setup doesn't know, look up its spec sheet, or TechPowerUp's GPU database (\"Memory Bus\"). RTX 3070: 256. RTX 4060: 128. RTX 4090: 384. Step 1 multiplies it by your memory clock to get the bandwidth."},
        {"id": "bandwidth", "label": "Peak memory bandwidth (GB/s)", "default": "448", "gpu": "bandwidthGbs",
         "help": "From the card Setup recognised, or the spec sheet's \"Memory Bandwidth\". Step 1 prints it too. RTX 3070: 14 Gbit/s per pin × 256-bit bus ÷ 8 = 448 GB/s. The report divides weight bytes by this for the floor."},
        {"id": "itl_slo", "label": "ITL target (ms)", "default": "25", "help": "Per-token latency your users accept: 25 ms is 40 tokens a second, faster than anyone reads."},
        {"id": "ttft_slo", "label": "TTFT target (ms)", "default": "500", "help": "How long a user waits for the first token."},
    ],
    "sections": [
        {
            "title": "Get your GPU ready",
            "intro": "Everything runs on your PC: [[vLLM]] serves the model in [[WSL]] on your RTX 3070, and Lab 1's [[AIPerf]] is the client. No network in the path and no other tenants, except one: Windows, which draws your desktop on the same GPU and keeps part of its memory.",
            "steps": [
                {
                    "id": "gpu",
                    "title": "Look at your GPU from WSL",
                    "kind": "setup",
                    "explain": "WSL uses the Windows NVIDIA driver, so there's nothing to install in Ubuntu. Three numbers matter: how much memory is free (your budget), the memory clock (which gives the [[memory bandwidth]]), and the CUDA version the driver supports (which decides the vLLM version).",
                    "watch": "Free memory, the computed bandwidth, and the CUDA version line.",
                    "after": "Close GPU-hungry apps (browsers with many tabs, games, video calls) before you start a server: every MiB they free becomes KV cache.",
                    "command": (
                        "nvidia-smi --query-gpu=name,memory.total,memory.used,memory.free,clocks.max.memory,driver_version --format=csv | tee {{run_dir}}/gpu.csv\n"
                        "nvidia-smi | grep 'CUDA Version'\n"
                        "MHZ=$(nvidia-smi --query-gpu=clocks.max.memory --format=csv,noheader,nounits)\n"
                        "awk -v mhz=$MHZ -v bits={{bus_bits}} " + AWK_BW + "\n"
                        "FREE=$(nvidia-smi --query-gpu=memory.free --format=csv,noheader,nounits)\n"
                        "echo \"vLLM can have about $((FREE - {{headroom}})) MiB after {{headroom}} MiB of headroom\""
                    ),
                    "annotations": {
                        "--query-gpu": "Ask for exactly these fields, one line per GPU: name, memory (total, used, free), the memory clock and the driver.",
                        "--format csv": "Comma-separated with a header line: easy for the report to read back from gpu.csv.",
                        "'CUDA Version'": "The header line also names the newest CUDA the driver can run. That decides which vLLM build works.",
                        "-v": "awk: set a variable before its program runs.",
                        "bits={{bus_bits}}": "The memory bus width in bits, from the parameter above (256 on an RTX 3070). nvidia-smi doesn't report it: it's on the spec sheet.",
                        "mhz=$MHZ": "The memory clock nvidia-smi just reported, in MHz.",
                        "MHZ=$(nvidia-smi": "Capture the maximum memory clock (MHz) in a variable.",
                        "FREE=$(nvidia-smi": "Capture the free memory (MiB) in a variable.",
                        AWK_BW: "Memory clock × 2 (nvidia-smi reports half the data rate) × bus width ÷ 8 bits per byte. On an RTX 3070: GDDR6 at 7,001 MHz is 14 Gbit/s per pin, × 256 pins ÷ 8 = 448 GB/s. Put the result in the bandwidth parameter if it differs from 448.",
                        "tee": "Show the output here and also save it with the run.",
                    },
                    "bubbles": [
                        {"pattern": "NVIDIA GeForce (RTX \\d+\\w*), (\\d+) MiB, (\\d+) MiB, (\\d+) MiB", "kind": "info", "title": "{1}: {4} MiB free of {2}", "text": "Windows and your apps hold {3} MiB right now. vLLM can only use what's free when it starts."},
                        {"pattern": "CUDA Version: 12\\.(\\d+)", "kind": "insight", "title": "Driver supports CUDA 12.{1}", "text": "vLLM 0.20+ is built for CUDA 13 and won't start on this driver, so the lab pins vLLM 0.19.1, the last CUDA 12 build. Its CUDA 12.8 libraries run on your driver through CUDA's minor-version compatibility."},
                        {"pattern": "CUDA Version: 1[3-9]", "kind": "success", "title": "Driver supports CUDA 13", "text": "You can set the vLLM version parameter to plain vllm for the latest release."},
                        {"pattern": "memory bandwidth: (\\d+) GB/s", "kind": "insight", "title": "{1} GB/s: your speed limit", "text": "At one user, every token needs one read of all the weights, so no model can decode faster than its bytes ÷ {1} GB/s."},
                        {"pattern": "vLLM can have about (-?\\d+) MiB", "kind": "info", "title": "Budget: about {1} MiB", "text": "Weights + working memory + KV cache must fit in this. The {{model_big.name}}'s weights alone take {{model_big.weights_gib}} GiB of it."},
                    ],
                },
                {
                    "id": "vllm",
                    "title": "Install vLLM in its own venv",
                    "kind": "setup",
                    "explain": "vLLM pins its own versions of PyTorch and transformers, so it gets a [[venv]] of its own, apart from AIPerf's. It's built on uv's own Python rather than Ubuntu's, because vLLM compiles a little C at start-up and needs Python's headers. Expect about 11 GB: PyTorch and NVIDIA's CUDA libraries come as Python packages, so nothing CUDA-related is installed system-wide. The commands below call ~/.venvs/vllm/bin/... by path, because the app activates AIPerf's venv for every step.",
                    "watch": "uv resolving around 170 packages, then downloading (a few minutes the first time), then the last line: the vLLM, PyTorch and CUDA versions, and whether PyTorch can see the GPU.",
                    "command": (
                        "uv venv ~/.venvs/vllm --python 3.12 --managed-python --allow-existing\n"
                        "uv pip install --python ~/.venvs/vllm/bin/python \"{{vllm_spec}}\"\n"
                        "~/.venvs/vllm/bin/python -c " + PY_CHECK
                    ),
                    "annotations": {
                        "~/.venvs/vllm": "vLLM's own venv, next to AIPerf's ~/.venvs/inferencelabs.",
                        "--managed-python": "Use uv's own build of Python 3.12, not Ubuntu's. It includes the C headers (Python.h) that Triton needs to compile a small helper the first time vLLM runs. With Ubuntu's Python, vLLM dies at start-up with 'Python.h: No such file or directory' unless you sudo apt install python3.12-dev.",
                        "--allow-existing": "Rerunning the step keeps the venv instead of failing because it exists.",
                        "~/.venvs/vllm/bin/python": "The venv's Python: uv's 3.12 build, with vLLM installed.",
                        "\"{{vllm_spec}}\"": "The version to install, from the parameters: a pinned release that matches your driver.",
                        "-c " + PY_CHECK: "Import both and print their versions, the CUDA version PyTorch was built for, and whether it can see the GPU (through WSL's driver bridge in /usr/lib/wsl/lib).",
                    },
                    "bubbles": [
                        {"pattern": "Resolved (\\d+) packages", "kind": "info", "title": "{1} packages", "text": "vLLM's tree: PyTorch, the CUDA libraries as wheels (cuBLAS, cuDNN, NCCL), triton for compiled kernels, transformers, the OpenAI-compatible server (FastAPI, uvicorn) and xgrammar for structured output."},
                        {"pattern": "Installed (\\d+) packages in (\\S+)", "kind": "success", "title": "{1} packages in {2}", "text": "uv's cache keeps the wheels, so a reinstall takes seconds."},
                        {"pattern": "GPU visible: True", "kind": "success", "title": "PyTorch sees the GPU", "text": "The CUDA 12.8 build runs on your driver. Next: the model weights."},
                        {"pattern": "GPU visible: False", "kind": "error", "title": "PyTorch can't see the GPU", "text": "Check that nvidia-smi works in step 1, and that the driver supports this CUDA version."},
                        {"pattern": "vllm (\\S+) \\| torch (\\S+) \\| CUDA (\\S+)", "kind": "info", "title": "vLLM {1}, PyTorch {2}, CUDA {3}", "text": "Write these down with your results: ITL depends on the software as much as the GPU."},
                    ],
                },
                {
                    "id": "weights",
                    "title": "Download the weights and weigh them",
                    "kind": "setup",
                    "explain": "Downloads both models into the Hugging Face cache in your Linux home, then adds up their [[safetensors]] files. Predict it first: parameters × 2 bytes in [[BF16]]. For Qwen3 up to 4B the files hold more than the GPU will read: they store the output matrix separately, but it is the same tensor as the input embedding (tied weights), so vLLM loads it once. The 8B and bigger have their own output matrix, which the GPU reads too. Step 4's 'Model loading took' line is the number the floor uses.",
                    "watch": "The two sizes at the end, against the {{model_small.weights_gb}} GB and {{model_big.weights_gb}} GB that vLLM will load (the parameters, {{model_small.params}} and {{model_big.params}}, × 2 bytes): a bit more for a model whose files store its tied output matrix again, as Qwen3 up to 4B does.",
                    "command": (
                        "export HF_HUB_DISABLE_TELEMETRY=1\n"
                        "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model_small}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model_small}} --quiet\n"
                        "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model_big}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model_big}} --quiet\n"
                        "for m in {{model_small}} {{model_big}}; do\n"
                        "  d=~/.cache/huggingface/hub/models--${m/\\//--}\n"
                        "  b=$(du -cbL \"$d\"/snapshots/*/*.safetensors | tail -1 | cut -f1)\n"
                        "  awk -v m=$m -v b=$b " + AWK_GB + "\n"
                        "done"
                    ),
                    "annotations": {
                        "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry.",
                        "~/.venvs/vllm/bin/hf": "Hugging Face's CLI, installed with vLLM.",
                        "m": "The loop variable: each model id in turn.",
                        "b=$(du": "Capture the total size in bytes of the model's weight files.",
                        "-1": "tail -1: keep only the last line, du's grand total.",
                        "-f1)": "cut -f1: keep the first tab-separated field, the number of bytes.",
                        "-v": "awk: set a variable before its program runs.",
                        "m=$m": "awk's m: the model id.",
                        "b=$b": "awk's b: the bytes.",
                        "download": "Fetch every file of the repo into ~/.cache/huggingface/hub, where vLLM looks first. Already there? It only checks.",
                        "--quiet": "Print only the folder it downloaded to, not a progress bar per file.",
                        "d=~/.cache/huggingface/hub/models--${m/\\//--}": "${m/\\//--} replaces the slash: Qwen/Qwen3-0.6B becomes the cache folder models--Qwen--Qwen3-0.6B.",
                        "-cbL": "du: disk usage in bytes (-b), following the cache's symlinks (-L), with a grand total (-c).",
                        AWK_GB: "Print the total in decimal GB (the unit of bandwidth, GB/s) and in binary GiB (the unit of vLLM's log). 1 GiB = 1.074 GB.",
                    },
                    "bubbles": [
                        {"pattern": "(Qwen\\S+?): ([\\d.]+) GB of weights", "kind": "insight", "title": "{1}: {2} GB", "text": "On disk. vLLM will load less, because the output matrix is tied to the embedding; the floor comes from its 'Model loading took' line in step 4."},
                    ],
                },
            ],
        },
        {
            "title": "One user: the decode floor",
            "intro": "At one user, each new token needs one pass over all the weights, and a GPU can't read memory faster than its bandwidth. So **ITL ≥ weight bytes ÷ bandwidth**: the [[decode floor]]. Whatever you measure above it is overhead: launching kernels, the scheduler, sampling, streaming the token out. Start the small model's server, then time it.",
            "steps": [
                {
                    "id": "serve-small",
                    "title": "Start vLLM with the small model",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "The first lines size the budget: free memory minus your headroom, as a fraction of the card ([[gpu-memory-utilization]]). Then vLLM loads the weights, runs a dummy batch to measure its working memory ([[profiling run]]), compiles the model and records [[CUDA graphs]], and gives everything left to the [[KV cache]]. The {{model_small.name}} stores 2 (K and V) × {{model_small.layers}} layers × {{model_small.kv_heads}} heads × {{model_small.head_dim}} numbers × 2 bytes = {{model_small.kv_kib}} KiB per token. Predict how many tokens fit. The first start takes a minute or two; later starts reuse the compile cache.",
                    "watch": "Bubbles for each number as vLLM prints it: budget, weights, KV memory, KV tokens, maximum concurrency, then 'Application startup complete'.",
                    "after": "Leave it running for steps 5 and 6. The log is saved with the run; the report reads the KV numbers from it.",
                    "command": serve("{{model_small}}", "{{max_len}}"),
                    "annotations": {**UTIL_ANN,
                        "--max-model-len {{max_len}}": "Longest request vLLM accepts. Lower values need less KV cache per request and a smaller profiling batch.",
                    },
                    "bubbles": SERVER_BUBBLES,
                },
                {
                    "id": "floor-small",
                    "title": "One user, small model: measure ITL",
                    "kind": "local",
                    "target": "serve-small",
                    "aiperf": True,
                    "explain": "One request at a time, 128 tokens in and exactly 256 out ([[ignore_eos]]). A short prompt keeps the KV cache tiny, so each decode step reads little more than the weights. Predict the floor from step 3's size (GB ÷ {{bandwidth}} GB/s), then guess how much overhead vLLM adds on top.",
                    "watch": "ITL p50 against your floor. For a model this small, expect it well above the floor, perhaps 1.5 to 2 times: real reads reach only part of the peak bandwidth, and fixed costs per step (kernel launches, the scheduler, sampling) are a large share of a step this short.",
                    "after": "Measured ÷ floor tells you how bandwidth-bound you are. Close to 1 means the memory is the limit; several times means overhead is. Steps 7 and 8 separate the two.",
                    "command": bench_c1("{{model_small}}"),
                    "annotations": {
                        "--url http://127.0.0.1:{{port}}": "The vLLM server in WSL: no network between client and GPU.",
                        "--isl 128": "A short prompt: TTFT is mostly fixed cost, and the KV cache stays small.",
                        "--osl 256": "256 tokens per answer: 255 decode steps per request to average over.",
                        "--request-count 16": "Sixteen requests one after another: about 4,000 decode steps.",
                        "--warmup-request-count 2": "Two unmeasured requests first, so the first real one doesn't pay for cold caches.",
                    },
                },
            ],
        },
        {
            "title": "Many users: the throughput–latency curve",
            "intro": "Batching is why serving is affordable. One pass over the weights now produces a token for every request in the batch, so total [[throughput]] climbs steeply with users while ITL rises much more slowly: each step reads the weights once whatever the batch, and only the KV reads, the maths and a little per-request bookkeeping grow with it. That lasts until something runs out: compute, or KV cache. When the KV cache is full, new requests wait for a free slot, and [[TTFT]] climbs steeply. The same small-model server keeps running.",
            "steps": [
                {
                    "id": "sweep",
                    "title": "Sweep: 1 to 64 users",
                    "kind": "local",
                    "target": "serve-small",
                    "aiperf": True,
                    "explain": "One AIPerf command runs five benchmarks, at 1, 4, 16, 32 and 64 users, each for 20 seconds. Each request is 768 tokens (512 in, 256 out). Before you run: how many such requests fit in the KV cache that step 4 reported? That's where the curve should bend. AIPerf also counts [[goodput]]: requests per second that met both targets (TTFT and ITL).",
                    "watch": "Each level's table as it finishes. Total throughput should keep climbing up to the KV limit; past it, TTFT should jump while ITL barely moves.",
                    "after": "The Report tab draws the curve. Your number is the highest load that still meets the targets: that's the per-instance capacity you'd divide a customer's peak load by.",
                    "command": ("HF_HUB_OFFLINE=1 aiperf profile --model {{model_small}} --url http://127.0.0.1:{{port}} --endpoint-type chat --streaming --tokenizer {{model_small}} "
                                "--isl 512 --osl 256 --extra-inputs ignore_eos:true --concurrency 1,4,16,32,64 --benchmark-duration 20 --benchmark-grace-period 60 "
                                "--warmup-request-count 32 --warmup-concurrency 16 --goodput \"time_to_first_token:{{ttft_slo}} inter_token_latency:{{itl_slo}}\" --gpu-telemetry pynvml --ui simple --artifact-dir {{run_dir}}"),
                    "annotations": {
                        "--concurrency 1,4,16,32,64": "A list makes AIPerf run one benchmark per value, each in its own folder (concurrency_1, concurrency_4, ...).",
                        "--benchmark-duration 20": "Each level sends requests for 20 seconds rather than a fixed count, so 1 user and 64 users get equal time.",
                        "--benchmark-grace-period 60": "Then waits up to 60 s for requests still in flight, and counts them.",
                        "--isl 512": "512 prompt tokens: prefill is a real share of the work, as in chat.",
                        "--osl 256": "256 output tokens: 768 tokens of KV cache per request when it finishes.",
                        "--warmup-request-count 32": "32 unmeasured requests before each level.",
                        "--warmup-concurrency 16": "Send the warm-up 16 at a time. The first time vLLM batches several requests it compiles and allocates for the new shapes, which took 9 seconds on this PC; a one-at-a-time warm-up never triggers that, so the first measured burst paid for it. Tested on this PC at 16 users: with a one-at-a-time warm-up, the first burst waited 9 s for its first token and the level measured 767 tok/s; warmed up 16 at a time, p95 TTFT was 0.57 s and throughput 1,570 tok/s.",
                        "--goodput \"time_to_first_token:{{ttft_slo}} inter_token_latency:{{itl_slo}}\"": "Count a request as good only if it met both targets from the parameters. Goodput is good requests per second.",
                    },
                    "bubbles": [
                        {"pattern": "Starting multi-run benchmark.*x (\\d+) variations", "kind": "info", "title": "{1} levels to run", "text": "One AIPerf command, one benchmark per number of users. Each level warms up, then measures for the same time."},
                        {"pattern": "metrics export enabled: .*/concurrency_(\\d+)/", "kind": "info", "title": "Now: {1} users", "text": "AIPerf started this level. Its table appears when it finishes."},
                        {"pattern": "Effective Decode Concurrency \\(requests\\) │\\s+([\\d.]+)", "kind": "insight", "title": "On average {1} requests were decoding", "text": "The rest of the time slots went to prefill or waiting in the queue. When this falls well below the number of users, prefill or the KV cache is the limit, not decode."},
                        {"pattern": "JSON Export: .*/concurrency_(\\d+)/profile_export_aiperf.json", "kind": "success", "title": "{1} users done", "text": "Saved. The step's table below fills in level by level."},
                    ],
                },
            ],
        },
        {
            "title": "A bigger model: where does the floor move?",
            "intro": "Change one thing: the model. The {{model_big.name}} has {{model_big.weights_gb}} GB of weights to the {{model_small.name}}'s {{model_small.weights_gb}}, so if bytes set the floor, it rises by the same factor, while the overhead should stay about the same. Two points give a line: its slope is how fast your GPU really reads (effective bandwidth), its intercept is the overhead per token. **Stop the small model's server first** (step 4): only one model fits in your GPU at a time.",
            "steps": [
                {
                    "id": "serve-big",
                    "title": "Start vLLM with the bigger model",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "Same command, bigger model, shorter maximum length. The {{model_big.name}} stores {{model_big.kv_kib}} KiB of KV per token ({{model_big.layers}} layers, {{model_big.kv_heads}} KV heads, {{model_big.head_dim}} dimensions), and its weights take about {{model_big.weights_gib}} GiB of your budget, so fewer tokens fit. Predict the KV cache size again.",
                    "watch": "Weights (GiB) and KV cache tokens. If vLLM says the KV cache can't hold one request, lower 'Max model length, bigger model' and start again.",
                    "after": "Leave it running for step 8.",
                    "command": serve("{{model_big}}", "{{max_len_big}}"),
                    "annotations": {**UTIL_ANN,
                        "--max-model-len {{max_len_big}}": "Short on purpose: vLLM must fit at least one request of this length in the KV cache, in what's left after {{model_big.weights_gib}} GiB of weights.",
                    },
                    "bubbles": SERVER_BUBBLES,
                },
                {
                    "id": "floor-big",
                    "title": "One user, bigger model: measure ITL",
                    "kind": "local",
                    "target": "serve-big",
                    "aiperf": True,
                    "explain": "Exactly step 5's run, on the bigger model. Predict it two ways: the floor (GB ÷ {{bandwidth}} GB/s), and the floor plus the overhead you measured on the small model.",
                    "watch": "ITL p50 against both predictions.",
                    "after": "Open the Report: the line through both models gives your effective bandwidth (compare it with {{bandwidth}} GB/s) and your fixed overhead per token.",
                    "command": bench_c1("{{model_big}}"),
                },
                {
                    "id": "eager",
                    "title": "Optional: the small model without CUDA graphs or torch.compile",
                    "kind": "local",
                    "group": "gpu",
                    "optional": True,
                    "aiperf": True,
                    "explain": "[[enforce-eager]] turns off CUDA graphs and torch.compile together: every decode step launches its few hundred kernels one by one from Python, and the fusions torch.compile would make give way to vLLM's own hand-written kernels. The weights and the floor don't change, only the overhead. This step starts its own server, measures, and stops it, so stop any running server first.",
                    "watch": "ITL p50 against step 5's. The difference is what CUDA graphs and torch.compile save together on every token: this step doesn't tell them apart. The log says so: 'Enforce eager set, disabling torch.compile and CUDAGraphs'.",
                    "after": "Small models are overhead-bound: the GPU waits on the CPU. That's why serving engines spend so much effort on graphs, fused kernels and asynchronous scheduling.",
                    "command": self_serve("{{model_small}}", "{{max_len}}", " --enforce-eager") + bench_c1("{{model_small}}"),
                    "annotations": {**UTIL_SELF, **SELF_ANN,
                        "--enforce-eager": "Run the model op by op (PyTorch eager mode): no torch.compile, no CUDA graphs.",
                    },
                    "bubbles": [SERVER_BUBBLES[i] for i in (0, 2, 5, 6, 9, 10, 11, 12)] + FREE_BUBBLES,
                },
                {
                    "id": "q4",
                    "title": "Optional: a 4-bit model",
                    "kind": "local",
                    "group": "gpu",
                    "optional": True,
                    "aiperf": True,
                    "explain": "{{model_q4.params}} parameters in {{model_q4.bits}} bits (the default is an [[AWQ]] build): {{model_q4.weights_gb}} GB of weights, against the bigger model's {{model_big.params}} parameters in {{model_big.weights_gb}} GB. If bytes, not parameters, set the floor, its ITL should land on your line at {{model_q4.weights_gb}} GB. The first run downloads it. Like step 9, this step starts and stops its own server.",
                    "watch": "Weights (GiB) in the log, then ITL p50. Above your line means the 4-bit kernels cost extra: they must unpack the weights before multiplying.",
                    "after": "In the test run on an RTX 3070, bytes, not parameters, set most of the decode time: the 4-bit 4B in 2.5 GiB ran faster than the 1.7B in 3.2 GiB, 8.9 ms against 10.0. It still landed above the line, 8.9 ms where the line said 8.0, because unpacking 4-bit weights costs work and the 4B has 36 layers to the 1.7B's 28, each with its own launches. That's the case for quantisation at low batch, with its fine print.",
                    "command": ("HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model_q4}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model_q4}} --quiet\n"
                                + self_serve("{{model_q4}}", "{{max_len_big}}") + bench_c1("{{model_q4}}")),
                    "annotations": {**UTIL_SELF, **SELF_ANN,
                        "{{model_q4}}": "Qwen's own AWQ build: 4-bit weights in groups of 128, each group with its own scale, unpacked by vLLM's Marlin kernels.",
                        "~/.venvs/vllm/bin/hf": "Hugging Face's CLI, installed with vLLM.",
                        "download": "Fetch the model into the cache first: from the cache if it's already there, otherwise from huggingface.co. The server below then starts offline.",
                        "--quiet": "Print only the folder, not a progress bar per file.",
                        "2>/dev/null": "Hide error messages: the offline attempt's when the model isn't cached yet (the online download after || then fetches it), and PyTorch's warnings when it reads CUDA's free memory.",
                        "||": "Run what follows only if the command before it failed.",
                    },
                    "bubbles": [SERVER_BUBBLES[i] for i in (0, 2, 5, 6, 9, 10, 11, 12)] + FREE_BUBBLES + [
                        {"pattern": "(?i)(awq_marlin|marlin)", "kind": "insight", "title": "Marlin kernels", "text": "vLLM's 4-bit GEMM kernels for Ampere and newer: they stream 4-bit weights and unpack them to FP16 in registers."},
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "kv_small", "step": "serve-small", "label": "KV cache (tokens)", "metric": "log:kv_tokens", "unit": "tok",
         "hint": "(budget − {{model_small.weights_gib}} GiB weights − ~0.6 GiB working memory) ÷ {{model_small.kv_kib}} KiB"},
        {"id": "itl_small", "step": "floor-small", "label": "ITL p50 (ms)", "metric": "inter_token_latency.p50", "unit": "ms",
         "hint": "floor {{model_small.weights_gb}} GB ÷ {{bandwidth}} GB/s = {{model_small.floor_ms}} ms, plus overhead"},
        {"id": "sweep_users", "step": "sweep", "label": "768-token requests that fit in the KV cache", "metric": "log:kv_tokens@serve-small/768", "unit": "",
         "hint": "step 4's KV tokens ÷ 768"},
        {"id": "sweep_tput", "step": "sweep", "label": "Peak total throughput (tok/s)", "metric": "sweep:max:output_token_throughput.avg", "unit": "tok/s",
         "hint": "users in the batch × 1000 ÷ ITL"},
        {"id": "sweep_cap", "step": "sweep", "label": "Most users with p95 ITL within target", "metric": "sweep:last_under:inter_token_latency.p95:itl_slo", "unit": "users",
         "hint": "1, 4, 16, 32 or 64"},
        {"id": "kv_big", "step": "serve-big", "label": "KV cache (tokens)", "metric": "log:kv_tokens", "unit": "tok",
         "hint": "{{model_big.kv_kib}} KiB per token, in what's left after {{model_big.weights_gib}} GiB of weights"},
        {"id": "itl_big", "step": "floor-big", "label": "ITL p50 (ms)", "metric": "inter_token_latency.p50", "unit": "ms",
         "hint": "{{model_big.weights_gb}} GB ÷ {{bandwidth}} GB/s = {{model_big.floor_ms}} ms, plus step 5's overhead"},
        {"id": "itl_eager", "step": "eager", "label": "ITL p50 without CUDA graphs or torch.compile (ms)", "metric": "inter_token_latency.p50", "unit": "ms",
         "hint": "same floor, more overhead"},
        {"id": "itl_q4", "step": "q4", "label": "ITL p50, {{model_q4.name}} (ms)", "metric": "inter_token_latency.p50", "unit": "ms",
         "hint": "≈ {{model_q4.weights_gb}} GB on your line"},
    ],
    "cannotConclude": [
        "What an H100 would do: it reads 3,350 GB/s to your card's {{bandwidth}} GB/s, with different overheads. Your method transfers; your numbers don't.",
        "Anything about a model too big for your card: in BF16 an 8B's weights alone take 16.4 GB, more than a 16 GB card has. Measure it where it fits.",
        "Compute-bound limits: these models are too small to keep the GPU's math units busy, so the curve bends at KV capacity, not compute.",
        "Production capacity: Windows shares the GPU, its memory use moves between runs, and 20 seconds per level is a short sample.",
    ],
}

json.dump(lab, open(OUT, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
print("wrote", OUT, "steps:", sum(len(s["steps"]) for s in lab["sections"]))
