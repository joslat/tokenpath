"""Writes content/labs/lab8.json: TP2 or two replicas? On paper with AIConfigurator, then measured against Dynamo's mocker
running AISimulate's H100 timings, since there's no second GPU here."""
from common import *

AIC = "~/.venvs/aic/bin/aiconfigurator"
PY = "~/.venvs/dynamo/bin/python"
TRAP_MK = "'kill $MK 2>/dev/null; wait $MK 2>/dev/null || true'"
SNAP = "MD={{model}}\nM=$(ls -d ~/.cache/huggingface/hub/models--${MD/\\//--}/snapshots/*/ | head -1)\n"


def estimate(tp):
    return (f"timeout 300 {AIC} cli estimate --model-path {{{{model}}}} --system {{{{system}}}} --backend {{{{backend}}}} "
            f"--isl {{{{isl}}}} --osl {{{{osl}}}} --tp-size {tp} --batch-size 1 --no-color")


def two_gpus(system):
    return (f"timeout 300 {AIC} cli default --model-path {{{{model}}}} --total-gpus 2 --system {system} --backend {{{{backend}}}} "
            f"--isl {{{{isl}}}} --osl {{{{osl}}}} --ttft {{{{ttft}}}} --tpot {{{{tpot}}}} --save-dir {{{{run_dir}}}} --no-color")


def sim(workers, tp):
    return (
        "export HF_HUB_OFFLINE=1 HF_HUB_DISABLE_TELEMETRY=1 DYN_RESPONSE_PLANE=tcp\n"
        + SNAP +
        "rm -rf /tmp/dynamo_store_kv\n"
        f"{PY} -m dynamo.mocker --model-path $M --model-name {{{{model}}}} --discovery-backend file --num-workers {workers} "
        f"--ais-perf-model --ais-system {{{{system}}}} --ais-backend vllm --ais-tp-size {tp} > {{{{run_dir}}}}/workers.log 2>&1 & MK=$!\n"
        "trap " + TRAP_MK + " EXIT\n"
        f"{PY} -m dynamo.frontend --http-port {{{{port}}}} --discovery-backend file --router-mode round-robin 2>&1 | tee {{{{run_dir}}}}/frontend.log | grep --line-buffered -v -E 'http-request|http response sent'"
    )


SWEEP = (SNAP +
         "aiperf profile --model {{model}} --url http://127.0.0.1:{{port}} --endpoint-type chat --streaming --tokenizer $M "
         "--isl {{isl}} --osl {{osl}} --extra-inputs ignore_eos:true --concurrency {{levels}} --benchmark-duration 20 --benchmark-grace-period 60 "
         "--warmup-request-count 16 --warmup-concurrency 8 --goodput \"time_to_first_token:{{ttft}} inter_token_latency:{{tpot}}\" "
         "--no-gpu-telemetry --ui simple --artifact-dir {{run_dir}}")

ANN = {
    "timeout": "Stop the command if it runs longer than the limit after it: AIConfigurator first fetches config.json from Hugging Face, and WSL's connection there sometimes hangs without an error.",
    "300": "Five minutes; a run normally takes seconds.",
    AIC: "AIConfigurator, from Lab 6's venv.",
    "cli": "The classic command set.",
    "estimate": "Predict one configuration: TTFT, ITL (TPOT) and throughput for exactly this TP size and batch size.",
    "default": "Search every way to use the GPU budget (replicas, TP size, batch size, aggregated or disaggregated) and rank what meets both SLOs by tokens/s per GPU.",
    "--model-path {{model}}": "Qwen3-8B: about 16 GB of BF16 weights, so it fits on one GPU. The question is only how best to use two.",
    "--system {{system}}": "H100 SXM: 80 GB, 3.35 TB/s, NVLink between the GPUs.",
    "--system {{system_pcie}}": "L40S: 48 GB, 864 GB/s, and only PCIe between GPUs.",
    "--backend {{backend}}": "Model vLLM's kernels and scheduler, like the simulation in section 2.",
    "--isl {{isl}}": "1,000 tokens in per request.",
    "--osl {{osl}}": "400 tokens out per request.",
    "--tp-size 1": "Tensor parallelism 1: the whole model on one GPU.",
    "--tp-size 2": "Tensor parallelism 2: every layer split across two GPUs; each reads half the weights per token, then they all-reduce twice per layer.",
    "--batch-size 1": "One request at a time: the decode floor, as in Lab 2.",
    "--total-gpus 2": "A two-GPU server: two TP1 replicas, one TP2 instance, or one prefill plus one decode GPU.",
    "--ttft {{ttft}}": "TTFT target in ms.",
    "--tpot {{tpot}}": "ITL target in ms: 25 ms is 40 tokens a second per user.",
    "--save-dir {{run_dir}}": "Save the results into this run's folder.",
    "--no-color": "Plain text.",
}

SIM_ANN = {
    "HF_HUB_OFFLINE=1": "Don't contact Hugging Face: step 6 already downloaded the tokenizer and the timing data.",
    "HF_HUB_DISABLE_TELEMETRY=1": "No telemetry.",
    "DYN_RESPONSE_PLANE=tcp": "Keep Dynamo's current answer transport and silence its warning, as in Lab 7.",
    "MD={{model}}": "The model id, e.g. Qwen/Qwen3-8B.",
    "M=$(ls": "Find the model's downloaded folder in the Hugging Face cache: the mocker and AIPerf read the tokenizer from there, with no network at all.",
    "-d ~/.cache/huggingface/hub/models--${MD/\\//--}/snapshots/*/": "${MD/\\//--} turns the slash into --, the cache's folder naming (models--Qwen--Qwen3-8B). ls -d lists the folder itself, not its contents; each snapshot is one revision of the repo.",
    "-1)": "head -1: keep the first.",
    "rm": "Remove files.",
    "-rf /tmp/dynamo_store_kv": "Clear the discovery folder, so the frontend can't find workers from an earlier run.",
    PY: "Lab 7's Dynamo venv. Dynamo 1.8 includes aisim, AISimulate's engine, so no extra install is needed.",
    "-m dynamo.mocker": "Simulated workers: a real KV block table and scheduler, with each step's time taken from AISimulate's measured kernel timings instead of a real GPU.",
    "--model-path $M": "The model's config (layers, heads, sizes) and tokenizer, from the folder found above.",
    "--model-name {{model}}": "The name the API serves it under, so AIPerf can ask for {{model}}.",
    "--discovery-backend file": "Frontend and workers find each other through files in /tmp.",
    "--num-workers 2": "Two workers: two GPUs, each running its own copy of the model (two TP1 replicas).",
    "--num-workers 1": "One worker, which stands for both GPUs together.",
    "--ais-perf-model": "Take every prefill and decode step's time from AISimulate's model instead of a fixed formula. (This flag-style form is deprecated in Dynamo 1.8 and goes in 1.9, in favour of a config file; it prints a FutureWarning.)",
    "--ais-system {{system}}": "The timings of an H100 SXM.",
    "--ais-backend vllm": "vLLM's kernels.",
    "--ais-tp-size 1": "Each worker is one GPU.",
    "--ais-tp-size 2": "The worker runs TP2: its step times include the split matrix multiplications and the NVLink all-reduces. Its KV cache is estimated for two GPUs' memory.",
    "{{run_dir}}/workers.log": "The workers' log, saved with the run.",
    "2>&1": "Errors go to the same place as normal output.",
    "&": "Run the workers in the background, so the next line can start the frontend.",
    "MK=$!": "The workers' process id, to stop them at the end.",
    "trap": "When the step ends, however it ends, run the command in quotes.",
    TRAP_MK: "Stop the workers and wait until they've exited.",
    "EXIT": "Run the trap when the script exits, including when you press Stop.",
    "-m dynamo.frontend": "Dynamo's OpenAI-compatible frontend.",
    "--http-port {{port}}": "Where AIPerf sends its requests.",
    "--router-mode round-robin": "Alternate between the workers. With identical requests and no shared prefixes, that's as good as any routing: what AIPerf does itself when you give it two --url.",
    "{{run_dir}}/frontend.log": "The frontend's full log, saved with the run.",
    "--line-buffered": "Pass each line on as soon as it arrives, so you see it live.",
    "-v": "grep -v: keep the lines that don't match.",
    "-E 'http-request|http response sent'": "-E: extended regular expressions, so | means 'or'. The frontend logs several lines per request and per metrics poll, thousands in a sweep: they stay in frontend.log, off the screen.",
}

SWEEP_ANN = {**{k: v for k, v in BENCH_ANN.items() if k != "--gpu-telemetry pynvml"}, "--no-gpu-telemetry": NO_GPU_ANN,
    "MD={{model}}": SIM_ANN["MD={{model}}"],
    "M=$(ls": SIM_ANN["M=$(ls"],
    "-d ~/.cache/huggingface/hub/models--${MD/\\//--}/snapshots/*/": SIM_ANN["-d ~/.cache/huggingface/hub/models--${MD/\\//--}/snapshots/*/"],
    "-1)": "head -1: keep the first.",
    "--model {{model}}": "The served name.",
    "--url http://127.0.0.1:{{port}}": "Dynamo's frontend, in front of the simulated GPUs.",
    "--tokenizer $M": "Qwen3-8B's tokenizer, from the folder found above.",
    "--isl {{isl}}": "1,000 tokens in.",
    "--osl {{osl}}": "400 tokens out.",
    "--concurrency {{levels}}": "One run per level: 1, 8, 32, 128, 256 and 512 users at once.",
    "--benchmark-duration 20": "Measure each level for 20 seconds.",
    "--benchmark-grace-period 60": "Let requests still running at the end finish, for up to a minute, so long answers aren't cut off.",
    "--warmup-request-count 16": "Unmeasured requests first.",
    "--warmup-concurrency 8": "Warm up 8 at a time, so start-up costs stay out of the measured runs.",
    "--goodput \"time_to_first_token:{{ttft}} inter_token_latency:{{tpot}}\"": "Also count requests that met both SLOs: TTFT under {{ttft}} ms and ITL under {{tpot}} ms. Goodput is what a customer gets; throughput includes the requests that were too slow.",
}

AIC_BUBBLES = [
    {"pattern": "TTFT:\\s+([\\d.]+) ms", "kind": "info", "title": "TTFT {1} ms", "text": "Prefill of {{isl}} tokens, one request alone."},
    {"pattern": "TPOT:\\s+([\\d.]+) ms", "kind": "insight", "title": "ITL {1} ms", "text": "Time per output token at batch 1."},
    {"pattern": "Memory \\(GPU\\):\\s+([\\d.]+) GB", "kind": "info", "title": "{1} GB per GPU", "text": "Weights plus KV cache and activations for this one request."},
    {"pattern": "is a deprecated compatibility command", "kind": "info", "title": "Deprecation warning: expected", "text": "As in Lab 6."},
]
DEFAULT_BUBBLES = [
    {"pattern": "Best Experiment Chosen: (\\w+) at ([\\d.]+) tokens/s/gpu", "kind": "insight", "title": "{1} wins: {2} tokens/s per GPU", "text": "Now read the agg table: which 'parallel' is rank 1, tp1pp1 (two replicas) or tp2pp1 (one TP2 instance)?"},
    {"pattern": "^agg Top Configurations", "kind": "info", "title": "The two aggregated layouts", "text": "replicas 2 × tp1pp1, or replicas 1 × tp2pp1. bs is the batch each replica runs at within the SLOs."},
    {"pattern": "not a valid HuggingFace model path|timed out|Connection reset", "kind": "error", "title": "Couldn't fetch the model's config", "text": "AIConfigurator reads config.json from Hugging Face. Run the step again; a run that sits silent stops itself after 5 minutes (exit code 124)."},
]
SIM_BUBBLES = [
    {"pattern": "HTTP server listening address=([\\d.:]+)", "kind": "info", "title": "Frontend on {1}", "text": "Waiting for the workers to register."},
    {"pattern": "Activating router model_name=\"([^\"]+)\"", "kind": "success", "title": "Serving {1}", "text": "The simulated GPUs are up. Run the sweep below."},
    {"pattern": "MissingDataError|cannot obtain op-latency data", "kind": "error", "title": "No timing data", "text": "AISimulate's kernel timings aren't downloaded. Run step 6, then start again."},
    {"pattern": "Address already in use", "kind": "error", "title": "Port taken", "text": "Another server is on this port: stop the other simulation (or Lab 7's cluster), then start again."},
]
SWEEP_BUBBLES = [
    {"pattern": "metrics export enabled: .*/concurrency_(\\d+)/", "kind": "info", "once": False, "title": "{1} users", "text": "Measuring this level for 20 seconds."},
]



def agg_cell(tp, before, after):
    """Regex for one cell of the agg table's row whose 'parallel' column is tp (tp1pp1, tp2pp1). Cells counted after 'backend'."""
    return f"out:\\n\\|\\s+\\d+\\s+\\|\\s+\\w+\\s+\\|(?:[^|\\n]*\\|){{{before}}}\\s*([\\d.]+)\\s*\\|(?:[^|\\n]*\\|){{{after}}}\\s*{tp}\\s*\\|"


TPS = lambda tp: agg_cell(tp, 0, 9)
TTFT = lambda tp: agg_cell(tp, 3, 6)
USER = lambda tp: agg_cell(tp, 1, 8)
BS = lambda tp: f"out:\\n\\|\\s+\\d+\\s+\\|\\s+\\w+\\s+\\|(?:[^|\\n]*\\|){{10}}\\s*{tp}\\s*\\|\\s*(\\d+)\\s*\\|"

lab = {
    "id": "lab8",
    "number": 8,
    "status": "ready",
    "title": "TP2 or two replicas? Predicted, then simulated",
    "tags": ["Free", "About 1 hour", "CPU only: no second GPU needed"],
    "why": (
        "The classic sizing question: on a server with two GPUs, run a model that fits on one as two independent copies ([[replica]]s), "
        "or as one [[tensor parallelism]] TP2 instance across both? TP2 reads half the weights per GPU per token, so each user gets tokens faster, "
        "but the GPUs must [[all-reduce]] twice per layer. Two replicas spend nothing on communication and each runs its own batch.\n\n"
        "The original lab measures this on a rented two-GPU node. Here you answer it twice without one: first with [[AIConfigurator]]'s predictions "
        "(Lab 6's tool), then by benchmarking [[Dynamo]]'s [[mocker]] while it replays AISimulate's measured H100 kernel timings, with AIPerf and the "
        "exact sweep the original lab uses. The numbers are simulated, so the report says so; the method and the reasoning are the real thing."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-8B", "help": "An 8B dense model, like the original lab's Llama 3.1 8B: 36 layers, 8 KV heads, about 16 GB in BF16. Another model needs step 6 again, to fetch its tokenizer, and timing data for it in AISimulate."},
        {"id": "system", "label": "GPU system", "default": "h100_sxm", "help": "H100 SXM, with NVLink between GPUs."},
        {"id": "system_pcie", "label": "PCIe GPU (step 5)", "default": "l40s", "help": "L40S: no NVLink, about a quarter of the H100's bandwidth, 48 GB."},
        {"id": "backend", "label": "Engine", "default": "vllm", "help": "vLLM, so the predictions and the simulation model the same engine."},
        {"id": "isl", "label": "Input tokens", "default": "1000"},
        {"id": "osl", "label": "Output tokens", "default": "400"},
        {"id": "ttft", "label": "TTFT target (ms)", "default": "500"},
        {"id": "tpot", "label": "ITL target (ms)", "default": "25"},
        {"id": "levels", "label": "Users per run", "default": "1,8,32,128,256,512", "help": "The original lab's sweep, plus 256 and 512: simulated users are cheap, and that's where the layouts reach the ITL target."},
        {"id": "port", "label": "Frontend port", "default": "8002", "help": "Not 8000 or 8001, so it can't collide with Labs 2 to 7."},
    ],
    "sections": [
        {
            "title": "Before you start",
            "intro": "This lab uses AIConfigurator from Lab 6 and Dynamo from Lab 7. Neither touches your GPU.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check Labs 6 and 7's tools",
                    "kind": "setup",
                    "explain": "Both venvs must exist: run Lab 6 step 1 and Lab 7 step 1 first if this fails.",
                    "watch": "Two versions.",
                    "command": ("test -x ~/.venvs/aic/bin/aiconfigurator || { echo 'No AIConfigurator yet: run Lab 6 step 1 first.'; exit 1; }\n"
                                "test -x ~/.venvs/dynamo/bin/python || { echo 'No Dynamo yet: run Lab 7 step 1 first.'; exit 1; }\n"
                                f"{AIC} version\n"
                                f"{PY} -c \"import aisim; print('aisim', aisim.__version__)\""),
                    "annotations": {
                        "test": "Check a condition; fails if it's false.",
                        "-x ~/.venvs/aic/bin/aiconfigurator": "Is Lab 6's AIConfigurator installed?",
                        "-x ~/.venvs/dynamo/bin/python": "Is Lab 7's Dynamo venv there?",
                        "||": "Run the braces only if the test failed.",
                        "'No AIConfigurator yet: run Lab 6 step 1 first.'": "What you see if Lab 6's install hasn't run.",
                        "'No Dynamo yet: run Lab 7 step 1 first.'": "What you see if Lab 7's install hasn't run.",
                        "1": "exit 1: stop the step as failed.",
                        AIC: "AIConfigurator.",
                        "version": "Print its version.",
                        PY: "Dynamo's venv.",
                        "-c \"import aisim; print('aisim', aisim.__version__)\"": "Dynamo includes aisim, the engine behind AISimulate: the simulation in section 2 uses it.",
                    },
                    "bubbles": [
                        {"pattern": "aiconfigurator (\\d+\\.\\d+\\.\\d+)", "kind": "success", "title": "AIConfigurator {1}", "text": "For section 1."},
                        {"pattern": "aisim (\\d+\\.\\d+\\.\\d+)", "kind": "success", "title": "aisim {1}", "text": "For section 2."},
                        {"pattern": "No (AIConfigurator|Dynamo) yet", "kind": "error", "title": "{1} missing", "text": "Run that lab's install step first."},
                    ],
                },
            ],
        },
        {
            "title": "On paper: what AIConfigurator predicts",
            "intro": "First one request alone, the decode floor from Lab 2, on one GPU and on two. Then the full question with SLOs: on two GPUs, which layout serves the most tokens per GPU while every user stays inside {{ttft}} ms TTFT and {{tpot}} ms ITL?",
            "steps": [
                {
                    "id": "est-tp1",
                    "title": "One request, one H100",
                    "kind": "local",
                    "explain": "Predict the ITL first, the Lab 2 way: 16 GB of weights ÷ 3.35 TB/s ≈ 4.9 ms, plus overhead.",
                    "watch": "TPOT is AIConfigurator's name for ITL.",
                    "command": estimate(1),
                    "annotations": ANN,
                    "bubbles": AIC_BUBBLES,
                },
                {
                    "id": "est-tp2",
                    "title": "One request, TP2 across two H100s",
                    "kind": "local",
                    "explain": "Each GPU now reads 8 GB per token. Predict: half of step 2's ITL, or more?",
                    "watch": "ITL against step 2's.",
                    "after": "Less than 2× faster: the all-reduces and the fixed costs per step don't shrink with TP. The report has the ratio.",
                    "command": estimate(2),
                    "annotations": ANN,
                    "bubbles": AIC_BUBBLES,
                },
                {
                    "id": "two-h100",
                    "title": "Two H100s with SLOs: replicas or TP2?",
                    "kind": "local",
                    "explain": "Now with load: AIConfigurator raises the batch until an SLO breaks, for each layout, and ranks them by tokens/s per GPU.",
                    "watch": "The agg table: rank 1's 'parallel' column. tp1pp1 with 2 replicas, or tp2pp1 with 1?",
                    "after": "Each layout runs the biggest batch that still meets the ITL target, and replicas come out ahead per GPU. At batches this large the KV cache dominates every step, so TP2's saving on weights matters less, while its all-reduces grow with the batch.",
                    "command": two_gpus("{{system}}"),
                    "annotations": ANN,
                    "bubbles": DEFAULT_BUBBLES,
                },
                {
                    "id": "two-l40s",
                    "title": "The same on two L40S, with only PCIe",
                    "kind": "local",
                    "suppress": ["traceback"],
                    "explain": "No NVLink, so all-reduces are slower: the rule of thumb says TP2 should lose by more. Predict it before you run.",
                    "watch": "Which layout wins, and by how much.",
                    "after": "TP2 wins, against the rule of thumb about PCIe. The SLO decides: at 864 GB/s one L40S needs about 19 ms just to read 16 GB of weights per step, so inside a {{tpot}} ms ITL target TP1 can barely run one request at a time. TP2 halves the read per GPU and leaves room for a real batch. Compare the bs column.",
                    "command": two_gpus("{{system_pcie}}"),
                    "annotations": ANN,
                    "bubbles": DEFAULT_BUBBLES + [
                        {"pattern": "Fact self-resolution failed", "kind": "info", "title": "A traceback you can ignore",
                         "text": "After the estimate, AIConfigurator also writes example launch files. Their generator has no L40S hardware profile, so it prints a KeyError and carries on without one. The estimate above and the result files are complete."},
                    ],
                },
            ],
        },
        {
            "title": "In simulation: benchmark both layouts",
            "intro": "Dynamo's [[mocker]] again, as in Lab 7, but now every step's duration comes from AISimulate's measured H100 kernel timings for this model, TP size and batch. You benchmark it with the original lab's AIPerf sweep, [[goodput]] included. Run each simulation, leave it running, then its sweep.",
            "steps": [
                {
                    "id": "fetch",
                    "title": "Download the tokenizer and the timing data",
                    "kind": "setup",
                    "explain": "Two downloads: Qwen3-8B's config and tokenizer (about 16 MB, no weights), and AISimulate's kernel timings for every GPU type (about 250 MB, once, into ~/.cache/aisim).",
                    "watch": "The snapshot folder, then 'timing data ready'. The timings can take a few minutes the first time.",
                    "command": ("export HF_HUB_DISABLE_TELEMETRY=1\n"
                                "HF_HUB_OFFLINE=1 ~/.venvs/dynamo/bin/hf download {{model}} --include \"*.json\" --include \"*.txt\" --quiet 2>/dev/null || ~/.venvs/dynamo/bin/hf download {{model}} --include \"*.json\" --include \"*.txt\" --quiet\n"
                                f"{PY} -c \"from aisim_core.data.default_systems import default_systems_path as p; print('timing data ready:', p())\""),
                    "annotations": {
                        "HF_HUB_DISABLE_TELEMETRY=1": "No telemetry.",
                        "~/.venvs/dynamo/bin/hf": "Hugging Face's CLI, from Dynamo's venv.",
                        "download": "Fetch files into ~/.cache/huggingface/hub. Already there? It only checks.",
                        "{{model}}": "Qwen3-8B.",
                        "--include \"*.json\"": "Only the files matching these patterns: the JSON config and tokenizer files (config.json, tokenizer.json...), not the 16 GB of weights. A simulation needs no weights.",
                        "--include \"*.txt\"": "And the text files: merges.txt, the tokenizer's merge rules. Each --include takes one pattern.",
                        "--quiet": "Print only the folder.",
                        PY: "Dynamo's venv.",
                        "-c \"from aisim_core.data.default_systems import default_systems_path as p; print('timing data ready:', p())\"": "Ask aisim for its timing data: on first use it downloads the dataset ai-dynamo/aisim-data from Hugging Face, checks it and builds its tables. Afterwards this returns at once.",
                    },
                    "bubbles": [
                        {"pattern": "models--[^/]+/snapshots/(\\w{8})", "kind": "success", "title": "Tokenizer ready", "text": "Revision {1}…, no weights."},
                        {"pattern": "fetching op-latency data", "kind": "info", "title": "Downloading kernel timings", "text": "About 250 MB, once. A first use can take minutes."},
                        {"pattern": "timing data ready: (\\S+)", "kind": "success", "title": "Timing data ready", "text": "Composed in {1}."},
                        {"pattern": "MissingDataError|cannot obtain op-latency data", "kind": "error", "title": "Download failed", "text": "Hugging Face didn't answer. Run the step again; if Ubuntu can't reach huggingface.co at all, wsl --shutdown in PowerShell usually resets its network."},
                    ],
                },
                {
                    "id": "sim-tp1",
                    "title": "Simulate layout A: two TP1 replicas",
                    "kind": "service",
                    "group": "sim",
                    "readyPattern": "Activating router",
                    "explain": "Two simulated H100s, each serving its own copy of the model, behind one frontend that alternates between them.",
                    "watch": "'Activating router', then leave it running.",
                    "command": sim(2, 1),
                    "annotations": SIM_ANN,
                    "bubbles": SIM_BUBBLES,
                },
                {
                    "id": "sweep-tp1",
                    "aiperf": True,
                    "title": "Sweep layout A",
                    "kind": "local",
                    "target": "sim-tp1",
                    "where": "mock",
                    "explain": "Six levels from 1 to 512 users, 20 seconds each: about 4 minutes. Predict ITL at 1 user (step 2's estimate) and total tokens/s at 128.",
                    "watch": "One block of results per level.",
                    "after": "Stop the simulation above before starting the next one.",
                    "command": SWEEP,
                    "annotations": SWEEP_ANN,
                    "bubbles": SWEEP_BUBBLES,
                },
                {
                    "id": "sim-tp2",
                    "title": "Simulate layout B: one TP2 instance",
                    "kind": "service",
                    "group": "sim",
                    "readyPattern": "Activating router",
                    "explain": "One simulated worker that stands for both GPUs: TP2 step times, and the KV cache of two GPUs' memory.",
                    "watch": "'Activating router'.",
                    "command": sim(1, 2),
                    "annotations": SIM_ANN,
                    "bubbles": SIM_BUBBLES,
                },
                {
                    "id": "sweep-tp2",
                    "aiperf": True,
                    "title": "Sweep layout B",
                    "kind": "local",
                    "target": "sim-tp2",
                    "where": "mock",
                    "explain": "The same sweep. Predict: lower ITL at 1 user. Which layout wins at 128 users, and at 512?",
                    "watch": "ITL at 1 user against layout A's.",
                    "after": "With this lab's settings, up to 256 users TP2 comes out ahead: two replicas each read all 16 GB of weights every step, TP2 reads them once across both GPUs. At 512 the ranking flips. Each simulated worker holds at most 256 requests (the mocker's max_num_seqs; real servers set their own), and TP2 is one worker: half the users wait in a queue, its throughput stops growing and TTFT jumps to seconds. The two replicas hold 512 between them, and their ITL is still inside the {{tpot}} ms target. The flip at 512 comes from that cap, a setting, not physics; the physics is step 4's: at the biggest batch the SLO allows, KV reads dominate each step and replicas come out ahead per GPU. The answer depends on the operating point, and the report shows both.",
                    "command": SWEEP,
                    "annotations": SWEEP_ANN,
                    "bubbles": SWEEP_BUBBLES,
                },
            ],
        },
        {
            "title": "How your GPUs talk",
            "intro": "The original lab's last step, which you can run on any machine with an NVIDIA GPU.",
            "steps": [
                {
                    "id": "topo",
                    "title": "Read the GPU topology",
                    "kind": "local",
                    "explain": "nvidia-smi topo -m prints a matrix of how each pair of GPUs is connected. On your PC there's one GPU, so you see one row; on a two-GPU server the cell between GPU0 and GPU1 is what decides how expensive TP2's all-reduces are.",
                    "watch": "The legend at the bottom: NV# means NVLink with # links; PIX, PXB and PHB are PCIe through one or more switches or the CPU's root; SYS crosses between CPU sockets, the slowest.",
                    "command": "nvidia-smi topo -m",
                    "annotations": {
                        "nvidia-smi": "NVIDIA's command-line tool.",
                        "topo": "Topology: how GPUs, NICs and CPUs are connected.",
                        "-m": "Print it as a matrix.",
                    },
                    "bubbles": [
                        {"pattern": "^GPU0\\s+X\\s+(\\S+)?", "kind": "info", "title": "One GPU", "text": "X on the diagonal is the GPU itself. With two, you'd read the GPU0–GPU1 cell."},
                        {"pattern": "NV(\\d+)", "kind": "insight", "title": "NVLink: {1} links", "text": "TP2's all-reduces stay cheap."},
                        {"pattern": "(?i)not supported", "kind": "warn", "title": "Not supported here", "text": "Some WSL drivers don't report topology. On a Linux server it works."},
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "itl1", "step": "est-tp1", "label": "ITL, one request, one H100 (ms)", "metric": "out:TPOT:\\s+([\\d.]+) ms", "unit": "ms", "hint": "16 GB ÷ 3.35 TB/s ≈ 4.9 ms, plus overhead"},
        {"id": "itl2", "step": "est-tp2", "label": "ITL, one request, TP2 (ms)", "metric": "out:TPOT:\\s+([\\d.]+) ms", "unit": "ms", "hint": "half of TP1's, plus the all-reduces"},
        {"id": "l40s", "step": "two-l40s", "label": "Two L40S: tokens/s per GPU of the TP2 layout", "metric": TPS("tp2pp1"), "unit": "tok/s", "hint": "and does it beat two replicas?"},
        {"id": "sim128", "step": "sweep-tp1", "label": "Simulated, 2× TP1 at 128 users: total tokens/s", "metric": "sweep:at:128:output_token_throughput.avg", "unit": "tok/s", "hint": "128 ÷ ITL, but ITL grows with 64 users per GPU (each step also reads their KV), and users spend part of their time in prefill"},
    ],
    "values": {
        "i1": {"step": "est-tp1", "metric": "out:TPOT:\\s+([\\d.]+) ms"},
        "i2": {"step": "est-tp2", "metric": "out:TPOT:\\s+([\\d.]+) ms"},
        "tpgain": {"op": "ratio", "a": "i1", "b": "i2"},
        "h_tp1": {"step": "two-h100", "metric": TPS("tp1pp1")},
        "h_tp2": {"step": "two-h100", "metric": TPS("tp2pp1")},
        "h_x": {"op": "ratio", "a": "h_tp1", "b": "h_tp2"},
        "h_t1": {"step": "two-h100", "metric": TTFT("tp1pp1")},
        "h_t2": {"step": "two-h100", "metric": TTFT("tp2pp1")},
        "l_tp1": {"step": "two-l40s", "metric": TPS("tp1pp1")},
        "l_tp2": {"step": "two-l40s", "metric": TPS("tp2pp1")},
        "l_x": {"op": "ratio", "a": "l_tp2", "b": "l_tp1"},
        "l_b1": {"step": "two-l40s", "metric": BS("tp1pp1")},
        "l_b2": {"step": "two-l40s", "metric": BS("tp2pp1")},
        "s1_itl": {"step": "sweep-tp1", "metric": "sweep:at:1:inter_token_latency.p50"},
        "s2_itl": {"step": "sweep-tp2", "metric": "sweep:at:1:inter_token_latency.p50"},
        "s_itlx": {"op": "ratio", "a": "s1_itl", "b": "s2_itl"},
        "s1_top": {"step": "sweep-tp1", "metric": "sweep:at:128:output_token_throughput.avg"},
        "s2_top": {"step": "sweep-tp2", "metric": "sweep:at:128:output_token_throughput.avg"},
        "s_topx": {"op": "ratio", "a": "s2_top", "b": "s1_top"},
        "s1_512": {"step": "sweep-tp1", "metric": "sweep:at:512:output_token_throughput.avg"},
        "s2_512": {"step": "sweep-tp2", "metric": "sweep:at:512:output_token_throughput.avg"},
        "s_512x": {"op": "ratio", "a": "s1_512", "b": "s2_512"},
        "t1_512": {"step": "sweep-tp1", "metric": "sweep:at:512:time_to_first_token.p50"},
        "t2_512": {"step": "sweep-tp2", "metric": "sweep:at:512:time_to_first_token.p50"},
        "i1_512": {"step": "sweep-tp1", "metric": "sweep:at:512:inter_token_latency.p50"},
        "s1_good": {"step": "sweep-tp1", "metric": "sweep:at:128:goodput.avg"},
        "s2_good": {"step": "sweep-tp2", "metric": "sweep:at:128:goodput.avg"},
    },
    "report": [
        {"type": "tiles", "title": "The answers",
         "sub": "Section 1 is AIConfigurator's prediction; section 2 is a simulation with AISimulate's measured H100 kernel timings. Neither ran on a real H100.",
         "tiles": [
             {"label": "TP2 speed-up, 1 request", "value": "tpgain", "fmt": "x0.00", "sub": "ITL {=i1:0.00} → {=i2:0.00} ms, predicted"},
             {"label": "2 H100s: replicas over TP2", "value": "h_x", "fmt": "x0.00", "sub": "{=h_tp1:#,0} against {=h_tp2:#,0} tokens/s per GPU; TTFT {=h_t1:#,0} against {=h_t2:#,0} ms"},
             {"label": "2 L40S: TP2 over replicas", "value": "l_x", "fmt": "x0.00", "sub": "batch {=l_b2:0} against {=l_b1:0} per replica inside the ITL target"},
             {"label": "Simulated at 128 users: TP2 over replicas", "value": "s_topx", "fmt": "x0.00", "sub": "{=s2_top:#,0} against {=s1_top:#,0} tokens/s; goodput {=s2_good:0.0} against {=s1_good:0.0} req/s"},
             {"label": "Simulated at 512 users: replicas over TP2", "value": "s_512x", "fmt": "x0.00", "sub": "{=s1_512:#,0} against {=s2_512:#,0} tokens/s; TTFT {=t1_512:#,0} against {=t2_512:#,0} ms (TP2's one worker holds 256 requests)"},
         ]},
        {"type": "compare", "title": "Predicted: one request at a time",
         "sub": "AIConfigurator's batch-1 estimates on H100.",
         "rows": [{"label": "TP1, one GPU", "step": "est-tp1"}, {"label": "TP2, two GPUs", "step": "est-tp2"}],
         "cols": [
             {"label": "TTFT", "metric": "out:TTFT:\\s+([\\d.]+) ms", "unit": "ms", "fmt": "0.0"},
             {"label": "ITL", "metric": "out:TPOT:\\s+([\\d.]+) ms", "unit": "ms", "fmt": "0.00"},
             {"label": "tokens/s per user", "metric": "out:tokens/s/user:\\s+([\\d.]+)", "fmt": "0"},
             {"label": "tokens/s per GPU", "metric": "out:tokens/s/gpu:\\s+([\\d.]+)", "fmt": "0"},
             {"label": "Memory per GPU", "metric": "out:Memory \\(GPU\\):\\s+([\\d.]+) GB", "unit": "GB", "fmt": "0.0"},
         ],
         "bar": {"label": "ITL at batch 1 (ms)", "metric": "out:TPOT:\\s+([\\d.]+) ms", "fmt": "0.00"}},
        {"type": "compare", "title": "Predicted: two GPUs inside the SLOs",
         "sub": "AIConfigurator's best aggregated configuration of each layout, ranked by tokens/s per GPU at {{ttft}} ms TTFT and {{tpot}} ms ITL.",
         "rows": [{"label": "H100, NVLink", "step": "two-h100"}, {"label": "L40S, PCIe", "step": "two-l40s"}],
         "cols": [
             {"label": "2× TP1 tok/s/GPU", "metric": TPS("tp1pp1"), "fmt": "#,0"},
             {"label": "TP2 tok/s/GPU", "metric": TPS("tp2pp1"), "fmt": "#,0"},
             {"label": "2× TP1 batch", "metric": BS("tp1pp1"), "fmt": "0"},
             {"label": "TP2 batch", "metric": BS("tp2pp1"), "fmt": "0"},
             {"label": "2× TP1 TTFT", "metric": TTFT("tp1pp1"), "unit": "ms", "fmt": "#,0"},
             {"label": "TP2 TTFT", "metric": TTFT("tp2pp1"), "unit": "ms", "fmt": "#,0"},
         ]},
        {"type": "sweeps", "title": "Simulated: the two layouts under load",
         "sub": "Dynamo's mocker with AISimulate's H100 timings, swept by AIPerf. Compare the layouts with each other, not with a real GPU.",
         "series": [{"label": "2× TP1", "step": "sweep-tp1"}, {"label": "TP2", "step": "sweep-tp2"}],
         "charts": [
             {"title": "Total tokens/s", "metric": "output_token_throughput.avg", "y": "tokens/s"},
             {"title": "ITL p50", "metric": "inter_token_latency.p50", "y": "ms", "target": "tpot", "targetLabel": "ITL target"},
             {"title": "Goodput: requests/s inside both SLOs", "metric": "goodput.avg", "y": "req/s"},
             {"title": "TTFT p50", "metric": "time_to_first_token.p50", "y": "ms", "target": "ttft", "targetLabel": "TTFT target"},
         ],
         "cols": [
             {"label": "tok/s", "metric": "output_token_throughput.avg", "fmt": "#,0"},
             {"label": "ITL", "metric": "inter_token_latency.p50", "unit": "ms", "fmt": "0.00"},
             {"label": "goodput", "metric": "goodput.avg", "fmt": "0.00"},
         ],
         "ratio": {"label": "tok/s, 2× TP1 ÷ TP2", "metric": "output_token_throughput.avg", "fmt": "x0.00"}},
    ],
    "say": ("\"Without a second GPU I answered TP2 against two replicas twice. AIConfigurator predicted that TP2 cuts batch-one ITL on H100 by {=tpgain:0.00}×, not 2×, "
            "and that at the biggest batch inside a {{tpot}} ms ITL target two replicas serve {=h_x:0.00}× the tokens per GPU. "
            "Then I benchmarked both layouts with AIPerf against Dynamo's mocker replaying H100 kernel timings: at 128 users TP2 gave {=s_topx:0.00}× the throughput, "
            "because two replicas read the weights twice. At 512 users it flipped: TP2's single worker ran out of batch slots and queued, TTFT {=t2_512:#,0} ms, "
            "while two replicas gave {=s_512x:0.00}× its throughput with ITL at {=i1_512:0.0} ms, inside the target. On two L40S, TP1 can barely batch inside the ITL target, so TP2 wins by {=l_x:0}×. "
            "So the answer depends on the operating point and the SLO: I'd size with AIConfigurator, then benchmark the top two layouts at the customer's real load.\""),
    "cannotConclude": [
        "Real GPU numbers: both sections are models built from measured kernel timings, not measurements of a whole system. A real NIM adds its own scheduler, CUDA graphs and network stack.",
        "Anything about NVLink versus PCIe from the simulation: the mocker models TP2's step times, not the link itself.",
        "Your own card: AISimulate has no GeForce data, and your PC has one GPU.",
    ],
}

write(lab)
