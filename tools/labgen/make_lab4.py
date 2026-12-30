"""Writes content/labs/lab4.json: speculative decoding (EAGLE-3, then n-gram) on the RTX 3070 with Qwen3-1.7B, on real questions."""
from common import *

M = "{{model}}"
# 0.19.1 leaves CUDA-graph memory out of its budget unless told; with a draft head on 8 GB that overshoots and Windows starts paging.
GRAPH_ENV = "export VLLM_MEMORY_PROFILER_ESTIMATE_CUDAGRAPHS=1\n"
LIMITS = " --max-num-seqs 16 --max-cudagraph-capture-size 64"
EAGLE = " --speculative-config '{\"method\":\"eagle3\",\"model\":\"{{draft}}\",\"num_speculative_tokens\":{{k}}}'"
NGRAM = " --speculative-config '{\"method\":\"ngram\",\"num_speculative_tokens\":{{k}},\"prompt_lookup_max\":4,\"prompt_lookup_min\":2}'"


def serve4(extra=""):
    return (UTIL + ENV + GRAPH_ENV +
            f"~/.venvs/vllm/bin/vllm serve {M} --port {{{{port}}}} --max-model-len {{{{max_len}}}} --gpu-memory-utilization $UTIL{LIMITS} "
            f"--disable-uvicorn-access-log{extra} 2>&1 | tee -a {{{{run_dir}}}}/server.log")


SERVE4_ANN = {**UTIL_ANN,
    "VLLM_MEMORY_PROFILER_ESTIMATE_CUDAGRAPHS=1": "Count the CUDA graphs' memory inside the budget. vLLM 0.19.1 leaves it out by default; with a draft model on an 8 GB card that overshoots, Windows starts paging GPU memory, and every request stalls.",
    "--max-model-len {{max_len}}": "Longest request: a question plus a 256-token answer fits easily.",
    "--max-num-seqs 16": "At most 16 requests at once, the most this lab sends. Fewer slots, less memory.",
    "--max-cudagraph-capture-size 64": "Capture CUDA graphs for batches up to 64 tokens. vLLM's default is 16 sequences × (1 + draft tokens) × 2, so 128 with 3 draft tokens on the speculative servers, and their graphs don't fit beside a draft head in 8 GB. The base server, whose default would be 32, gets the same cap of 64; the speculative servers round their sizes to multiples of 1 + the draft tokens (4 with 3).",
}
SPEC_ANN = {
    EAGLE.strip(): "Turn on EAGLE-3: a one-layer draft head ({{draft}}) reads the target's hidden states and proposes {{k}} tokens; the target checks them all in one forward pass.",
    NGRAM.strip(): "Turn on n-gram speculation: no draft model. It looks for the last 2 to 4 tokens earlier in the prompt and answer, and proposes the {{k}} tokens that followed them there.",
}

SNAP = "curl -s http://127.0.0.1:{{port}}/metrics | awk '/^vllm:(spec_decode|generation_tokens_total)/' > {{run_dir}}/"


def spec_bench(rest):
    return (SNAP + "before.prom\n" + bench(M, rest) + "\n" + SNAP + "after.prom\n"
            "awk -f content/lab4/accept.awk {{run_dir}}/before.prom {{run_dir}}/after.prom | tee {{run_dir}}/accept.txt")


REAL = ("--input-file content/lab4/prompts.jsonl --custom-dataset-type single_turn "
        "--extra-inputs '{\"max_tokens\":{{osl}},\"temperature\":0,\"chat_template_kwargs\":{\"enable_thinking\":false}}' "
        "--concurrency {{levels}} --benchmark-duration 30 --benchmark-grace-period 60 --warmup-request-count 16 --warmup-concurrency 16")
SYNTH = ("--isl 256 --osl {{osl}} --extra-inputs ignore_eos:true --extra-inputs temperature:0 --prompt-corpus coding "
         "--concurrency 1 --request-count 10 --warmup-request-count 4")

SPEC_BENCH_ANN = {**BENCH_ANN,
    "curl": "Ask the server for its counters.",
    "-s": "curl -s: silent, no progress bar.",
    "http://127.0.0.1:{{port}}/metrics": "vLLM's Prometheus counters. With speculation on, they count drafts, drafted tokens and accepted tokens, overall and by position in the draft.",
    "|": "Pipe into the next command.",
    "awk": "Keep matching lines. Unlike grep, awk succeeds when nothing matches: the baseline server has no speculation counters, and the app stops a step at the first failing command.",
    "'/^vllm:(spec_decode|generation_tokens_total)/'": "Only the speculation counters, plus the count of generated tokens, which gives the number of steps.",
    ">": "Write to a file.",
    "{{run_dir}}/before.prom": "The counters before the benchmark.",
    "{{run_dir}}/after.prom": "And after it.",
    "aiperf": "AIPerf.", "profile": "Run one benchmark.",
    "--model {{model}}": "The served model.", "--tokenizer {{model}}": "Its own tokenizer.",
    "--endpoint-type chat": "Chat completions.", "--streaming": "Stream tokens, so AIPerf can time each one.",
    "--input-file content/lab4/prompts.jsonl": "16 real requests: code to write, concepts to explain, an email. Open the file to read them.",
    "--custom-dataset-type single_turn": "One JSON line per request, each a single user message.",
    "--extra-inputs '{\"max_tokens\":{{osl}},\"temperature\":0,\"chat_template_kwargs\":{\"enable_thinking\":false}}'":
        "Fields added to every request: up to {{osl}} tokens; temperature 0 (greedy: always the most likely token, so every server writes the same answers); and Qwen3's thinking turned off, so the answer starts at once.",
    "--concurrency {{levels}}": "One run per level: 1 user, then more.",
    "--benchmark-duration 30": "30 seconds per level.",
    "--benchmark-grace-period 60": "Let requests still running at the end finish.",
    "--warmup-request-count 16": "Unmeasured requests first.",
    "--warmup-concurrency 16": "16 at a time, so the CUDA graphs for every batch size are warm.",
    "--isl 256": "256 prompt tokens of AIPerf's synthetic text.",
    "--osl {{osl}}": "{{osl}} output tokens.",
    "--extra-inputs ignore_eos:true": "Keep generating to {{osl}} tokens even past the natural end.",
    "--extra-inputs temperature:0": "Greedy decoding.",
    "--prompt-corpus coding": "AIPerf's code corpus: real code, cut into chunks and shuffled into each prompt.",
    "--concurrency 1": "One user.",
    "--request-count 10": "Ten measured requests.",
    "--warmup-request-count 4": "Four unmeasured first.",
    "awk": "A small text-processing language.",
    "-f": "awk -f: run the program in a file instead of one on the command line.",
    "content/lab4/accept.awk": "This lab's program (open it: 23 lines). It subtracts the counters before from those after, and prints what was drafted and accepted, overall and by position.",
    "{{run_dir}}/accept.txt": "Save the result with the run; the report reads it from there.",
    "tee": "Show the lines and save them.",
}

ACCEPT_BUBBLES = [
    {"pattern": "speculation: (\\d+) of (\\d+) drafted tokens accepted \\(([\\d.]+)%\\), ([\\d.]+) tokens per step", "kind": "insight",
     "title": "{3}% of drafts accepted: {4} tokens per drafting step", "text": "{1} of {2} drafted tokens matched what the model would have written. Each step that drafted yielded {4} tokens instead of 1."},
    {"pattern": "drafted on (\\d+)% of steps; over all steps: ([\\d.]+) tokens per step", "kind": "insight",
     "title": "Over all steps: {2} tokens per step", "text": "It drafted on {1}% of steps. EAGLE-3 drafts on almost every step; n-gram only when it finds a match. This figure is the one that sets the speed-up."},
    {"pattern": "draft token 1 accepted in (\\d+)% of drafting steps", "kind": "info", "title": "First draft token: {1}%", "text": "The easiest guess. Each later one only counts if all before it were right."},
    {"pattern": "draft token 3 accepted in (\\d+)% of drafting steps", "kind": "insight", "title": "Third draft token: {1}%", "text": "Each extra draft token costs as much as the first, but pays off less often."},
    {"pattern": "speculation: off", "kind": "info", "title": "No speculation", "text": "This server drafts nothing: the baseline."},
]
SWEEP_BUBBLES = [
    {"pattern": "metrics export enabled: .*/concurrency_(\\d+)/", "kind": "info", "once": False, "title": "{1} users", "text": "Measuring this level."},
    {"pattern": "(?i)Connection refused", "kind": "error", "title": "No server", "text": "Start this section's server first."},
    {"pattern": "(?i)No such file or directory: 'content/lab4", "kind": "error", "title": "Prompt file missing", "text": "content/lab4/prompts.jsonl should be in the repo."},
]

lab = {
    "id": "lab4",
    "number": 4,
    "status": "ready",
    "title": "Speculative decoding: EAGLE-3 and n-gram",
    "tags": ["Free", "About 45 minutes", "Your RTX 3070, in WSL"],
    "why": (
        "At low concurrency, decoding is one token per forward pass, and each pass reads every weight. [[speculative decoding]] guesses several tokens "
        "cheaply, then has the model check them all in a single pass: every guess it accepts is a token that didn't need its own pass. The model still decides "
        "every token, so the answer doesn't change; only the time does.\n\n"
        "Whether it pays comes down to two numbers you'll measure: how many guesses are accepted ([[acceptance rate]]), and how much a step with "
        "drafting and checking costs against a plain one. You'll try [[EAGLE-3]], a small trained draft head, and [[n-gram speculation]], which copies "
        "from the prompt. This lab was first written for Llama 3.1 8B on a rented H100; here it's Qwen3-1.7B on your 3070, where the costs show plainly."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-1.7B", "help": "3.2 GiB of BF16 weights. Lab 2 downloaded it."},
        {"id": "draft", "label": "EAGLE-3 draft head", "default": "AngelSlim/Qwen3-1.7B_eagle3", "help": "Tencent AngelSlim's head for this model: one layer, 32,000-token draft vocabulary, about 0.25 GiB. Apache 2.0."},
        {"id": "k", "label": "Draft tokens per step", "default": "3", "help": "num_speculative_tokens. Try 1 afterwards: fewer wasted guesses."},
        {"id": "port", "label": "Server port", "default": "8000"},
        {"id": "headroom", "label": "GPU memory left for Windows (MiB)", "default": "1024", "help": "With less, a draft head on 8 GB pushed the driver into paging in testing, and requests stalled for seconds."},
        {"id": "max_len", "label": "Max model length", "default": "1024"},
        {"id": "osl", "label": "Answer length (tokens)", "default": "256"},
        {"id": "levels", "label": "Users per run", "default": "1,4,16"},
    ],
    "sections": [
        {
            "title": "Ready",
            "intro": "Reuses Lab 2's [[vLLM]]. The check downloads anything missing, the 1.7B model and the draft head, because the servers start offline.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check vLLM, the model and the draft head",
                    "kind": "setup",
                    "explain": "The head's weights come as pytorch_model.bin, PyTorch's older pickle format. Recent PyTorch loads those in weights-only mode, which refuses to run code from the file. Its licence is in License_AngelSlim_model_and_dataset.txt: Apache 2.0.",
                    "watch": "The vLLM version, then two cache folders.",
                    "command": CHECK_VLLM + "export HF_HUB_DISABLE_TELEMETRY=1\nHF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model}} --quiet\nHF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{draft}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{draft}} --quiet",
                    "annotations": {**CHECK_ANN, "{{model}}": "The model that writes the answer.", "{{draft}}": "The draft head that guesses ahead."},
                    "bubbles": [
                        {"pattern": "vLLM (\\S+)", "kind": "success", "title": "vLLM {1}", "text": "Lab 2's install is there."},
                        {"pattern": "No vLLM venv yet", "kind": "error", "title": "Do Lab 2's install first", "text": "Lab 2's step 2 installs vLLM. This step then downloads the model and its draft head itself."},
                        {"pattern": "models--AngelSlim[^/]*/snapshots/\\w+", "kind": "success", "title": "Draft head in your cache", "text": "About 0.25 GiB."},
                    ],
                },
            ],
        },
        {
            "title": "Baseline: one token per step",
            "intro": "First the plain server, measured on 16 real requests at 1, 4 and 16 users. Each server in this lab answers the same questions with temperature 0, so they write the same answers (barring a rare tie that batched arithmetic breaks the other way) and only the timing differs.",
            "steps": [
                {
                    "id": "serve-base",
                    "title": "Start vLLM without speculation",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "Lab 2's start-up, with smaller limits so a draft head fits later. Predict ITL at one user: your own Lab 2 report has it for this model (about 10 ms on the RTX 3070 this lab was built on).",
                    "watch": "Weights about 3.2 GiB, the KV cache, then 'Application startup complete'.",
                    "command": serve4(),
                    "annotations": SERVE4_ANN,
                    "bubbles": SERVER_BUBBLES + [STATS_BUBBLE],
                },
                {
                    "id": "bench-base",
                    "title": "Real questions, no speculation",
                    "kind": "local",
                    "target": "serve-base",
                    "aiperf": True,
                    "explain": "About two minutes: 30 seconds at each level after a warm-up. The counters around it read zero, because nothing is drafted.",
                    "watch": "ITL p50 at each level, then 'speculation: off'.",
                    "after": "Stop the server (section 2's ■), so the next one has the GPU.",
                    "command": spec_bench(REAL),
                    "annotations": SPEC_BENCH_ANN,
                    "bubbles": SWEEP_BUBBLES + ACCEPT_BUBBLES,
                },
            ],
        },
        {
            "title": "EAGLE-3: a trained draft head",
            "intro": "[[EAGLE-3]] adds one transformer layer that reads the model's own hidden states and guesses ahead: k = {{k}} draft tokens per step. The model then runs once over all of them: it keeps the guesses up to the first one it disagrees with, plus one token of its own. So a step yields at least 1 token and at most k + 1 = {{k}} + 1.",
            "steps": [
                {
                    "id": "serve-eagle",
                    "title": "Start vLLM with EAGLE-3",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "The same server plus the head. Predict the KV cache: smaller than the baseline's, because the head's weights and its own KV take room.",
                    "watch": "One 'Model loading' line, about 0.25 GiB more than the baseline's (the draft head), a smaller KV cache, then 'Application startup complete'.",
                    "command": serve4(EAGLE),
                    "annotations": {**SERVE4_ANN, **SPEC_ANN},
                    "bubbles": SERVER_BUBBLES + [STATS_BUBBLE,
                        {"pattern": "SpecDecoding metrics: Mean acceptance length: ([\\d.]+)", "kind": "info", "once": False, "title": "Acceptance length {1}", "text": "vLLM's own running figure: tokens per step, counting the model's own token."}],
                },
                {
                    "id": "bench-eagle",
                    "title": "Real questions with EAGLE-3",
                    "kind": "local",
                    "target": "serve-eagle",
                    "aiperf": True,
                    "explain": "The same benchmark. Predict the acceptance, and from it ITL at one user: about the baseline's ITL ÷ tokens per step, if drafting were free.",
                    "watch": "ITL at each level against the baseline's, then the acceptance lines.",
                    "after": "Speed-up = tokens per step ÷ the cost of a speculative step relative to a plain one. The report works out that cost from your numbers. At 16 users the GPU is busier and checked-but-rejected tokens are wasted work, so the gain shrinks or turns negative.",
                    "command": spec_bench(REAL),
                    "annotations": SPEC_BENCH_ANN,
                    "bubbles": SWEEP_BUBBLES + ACCEPT_BUBBLES,
                },
                {
                    "id": "synth-eagle",
                    "title": "The same head on synthetic prompts",
                    "kind": "local",
                    "target": "serve-eagle",
                    "aiperf": True,
                    "explain": "AIPerf's usual synthetic prompts, forced to {{osl}} tokens. Predict: higher or lower acceptance than real questions?",
                    "watch": "The acceptance lines.",
                    "after": "Lower: the prompts are shuffled chunks of code, and the answer is forced on past its natural end, so the text is harder to guess. A benchmark of speculation is only as good as its prompts: measure on the customer's own traffic.",
                    "command": spec_bench(SYNTH),
                    "annotations": SPEC_BENCH_ANN,
                    "bubbles": ACCEPT_BUBBLES,
                },
            ],
        },
        {
            "title": "N-gram: speculation without a model",
            "intro": "[[n-gram speculation]] (prompt lookup) costs nothing to draft: it looks for the last few tokens earlier in the text and proposes what followed them there. It shines when answers copy from the prompt: code edits, quoting, retrieval. Stop the EAGLE server first.",
            "steps": [
                {
                    "id": "serve-ngram",
                    "title": "Start vLLM with n-gram speculation",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "No extra weights: predict a KV cache close to the baseline's.",
                    "watch": "The KV cache, then 'Application startup complete'.",
                    "command": serve4(NGRAM),
                    "annotations": {**SERVE4_ANN, **SPEC_ANN},
                    "bubbles": SERVER_BUBBLES + [STATS_BUBBLE, {"pattern": "Async scheduling not supported with ngram", "kind": "insight", "title": "Async scheduling off",
                        "text": "vLLM normally schedules the next step on the CPU while the GPU runs this one. With n-gram it can't, so each step waits for the CPU: remember this when you compare ITL in step 8."}],
                },
                {
                    "id": "bench-ngram",
                    "title": "Real questions with n-gram speculation",
                    "kind": "local",
                    "target": "serve-ngram",
                    "aiperf": True,
                    "explain": "The same benchmark. Predict: these questions mostly ask for new text, so few answers copy from the prompt.",
                    "watch": "Acceptance against EAGLE-3's, and ITL against the baseline's.",
                    "after": "Read the 'over all steps' line: n-gram drafts only when the last few tokens appeared earlier, so most steps get no draft at all and the gain is small. And vLLM turns async scheduling off for n-gram (a warning in step 7's log), so the CPU's scheduling no longer overlaps the GPU's work: on a 10 ms step that overhead is likely why ITL ends up above the baseline's. The 'loop to list comprehension' question is the one where copying from the prompt helps.",
                    "command": spec_bench(REAL),
                    "annotations": SPEC_BENCH_ANN,
                    "bubbles": SWEEP_BUBBLES + ACCEPT_BUBBLES,
                },
            ],
        },
    ],
    "predictions": [
        {"id": "itl_b1", "step": "bench-base", "label": "ITL at 1 user, no speculation (ms)", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms", "hint": "Your Lab 2 report has it (about 10 ms when this lab was built)"},
        {"id": "acc", "step": "bench-eagle", "label": "Drafted tokens accepted, EAGLE-3 (%)", "metric": "file:accept.txt:\\(([\\d.]+)%\\)", "unit": "%", "hint": "each later draft token needs all before it right"},
        {"id": "itl_e1", "step": "bench-eagle", "label": "ITL at 1 user, EAGLE-3 (ms)", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms", "hint": "baseline ÷ tokens per step, plus the drafting"},
        {"id": "acc_syn", "step": "synth-eagle", "label": "Accepted on synthetic prompts (%)", "metric": "file:accept.txt:\\(([\\d.]+)%\\)", "unit": "%", "hint": "higher or lower than real questions?"},
    ],
    "values": {
        "b1": {"step": "bench-base", "metric": "sweep:at:1:inter_token_latency.p50"},
        "e1": {"step": "bench-eagle", "metric": "sweep:at:1:inter_token_latency.p50"},
        "n1": {"step": "bench-ngram", "metric": "sweep:at:1:inter_token_latency.p50"},
        "speed1": {"op": "ratio", "a": "b1", "b": "e1"},
        "bt16": {"step": "bench-base", "metric": "sweep:at:16:output_token_throughput.avg"},
        "et16": {"step": "bench-eagle", "metric": "sweep:at:16:output_token_throughput.avg"},
        "gain16": {"op": "ratio", "a": "et16", "b": "bt16"},
        "acc_real": {"step": "bench-eagle", "metric": "file:accept.txt:\\(([\\d.]+)%\\)"},
        "len_real": {"step": "bench-eagle", "metric": "file:accept.txt:([\\d.]+) tokens per step"},
        "pos1": {"step": "bench-eagle", "metric": "file:accept.txt:draft token 1 accepted in (\\d+)%"},
        "acc_syn": {"step": "synth-eagle", "metric": "file:accept.txt:\\(([\\d.]+)%\\)"},
        "acc_ng": {"step": "bench-ngram", "metric": "file:accept.txt:\\(([\\d.]+)%\\)"},
        "e_step": {"op": "mul", "a": "e1", "b": "len_real"},
        "stepcost": {"op": "ratio", "a": "e_step", "b": "b1"},
    },
    "report": [
        {"type": "tiles", "title": "Did speculation pay?",
         "sub": "Same model, same questions, same answers: only the drafting changed.",
         "tiles": [
             {"label": "ITL at 1 user, EAGLE-3", "value": "speed1", "fmt": "x0.00", "sub": "baseline ÷ EAGLE-3: {=b1:0.00} ms → {=e1:0.00} ms per token"},
             {"label": "Drafted tokens accepted", "value": "acc_real", "fmt": "%0", "sub": "{=len_real:0.00} tokens per step; the first draft token alone: {=pos1:0}%"},
             {"label": "Cost of a speculative step", "value": "stepcost", "fmt": "x0.00", "sub": "against a plain one; speed-up = tokens per step ÷ this"},
             {"label": "Throughput at 16 users", "value": "gain16", "fmt": "x0.00", "sub": "EAGLE-3 {=et16:#,0} against {=bt16:#,0} tokens/s"},
         ]},
        {"type": "sweeps", "title": "Three servers, three loads",
         "sub": "Real questions, temperature 0. Speculation helps most at one user and fades as the batch fills the GPU.",
         "series": [{"label": "EAGLE-3", "step": "bench-eagle"}, {"label": "none", "step": "bench-base"}, {"label": "n-gram", "step": "bench-ngram"}],
         "charts": [
             {"title": "ITL p50: lower is better", "metric": "inter_token_latency.p50", "y": "ms"},
             {"title": "Output tokens/s", "metric": "output_token_throughput.avg", "y": "tokens/s"},
         ],
         "cols": [
             {"label": "ITL p50", "metric": "inter_token_latency.p50", "unit": "ms", "fmt": "0.00"},
             {"label": "tok/s", "metric": "output_token_throughput.avg", "fmt": "#,0"},
         ],
         "ratio": {"label": "tok/s, EAGLE-3 ÷ none", "metric": "output_token_throughput.avg", "fmt": "x0.00"}},
        {"type": "compare", "title": "What was accepted",
         "sub": "From vLLM's counters around each run, warm-up included.",
         "rows": [{"label": "EAGLE-3, real questions", "step": "bench-eagle"}, {"label": "EAGLE-3, synthetic prompts", "step": "synth-eagle"}, {"label": "n-gram, real questions", "step": "bench-ngram"}],
         "cols": [
             {"label": "Accepted", "metric": "file:accept.txt:\\(([\\d.]+)%\\)", "fmt": "%0"},
             {"label": "Tokens per step, all steps", "metric": "file:accept.txt:([\\d.]+) tokens per step", "fmt": "0.00"},
             {"label": "1st draft token", "metric": "file:accept.txt:draft token 1 accepted in (\\d+)%", "fmt": "%0"},
             {"label": "2nd", "metric": "file:accept.txt:draft token 2 accepted in (\\d+)%", "fmt": "%0"},
             {"label": "3rd", "metric": "file:accept.txt:draft token 3 accepted in (\\d+)%", "fmt": "%0"},
         ],
         "bar": {"label": "Drafted tokens accepted (%)", "metric": "file:accept.txt:\\(([\\d.]+)%\\)", "unit": "%", "fmt": "0"}},
        {"type": "text", "title": "Why it pays more on a big GPU",
         "text": ("Speed-up ≈ tokens per step ÷ the cost of a speculative step. At batch one, a step of an 8B model on an H100 reads 16 GB of weights; checking 4 tokens "
                  "instead of 1 barely adds to that, and a one-layer head is tiny beside it, so a step costs little more than a plain one and most of the tokens per step "
                  "turn into speed. On the 1.7B the head is big next to the model: three draft passes of about 0.25 GiB each against 3.2 GiB of weights, each with its own fixed launch costs. "
                  "Under load, the GPU is busy anyway and rejected tokens are wasted compute, so deployments often turn speculation off at high concurrency. "
                  "Lab 1's Nemotron streamed about 2.5 tokens per chunk, which suggests its own built-in draft heads (MTP) at work, though the API doesn't say.")},
    ],
    "say": ("\"Speculative decoding trades compute for fewer sequential steps, and it's measurable. On my RTX 3070 with Qwen3-1.7B and an EAGLE-3 head, "
            "{=acc_real:0}% of drafted tokens were accepted on real questions, {=len_real:0.00} tokens per step, but a speculative step cost {=stepcost:0.00}× a plain one, "
            "so ITL at one user improved {=speed1:0.00}×, and at 16 users throughput went to {=gain16:0.00}×. On synthetic prompts acceptance was only {=acc_syn:0}%, "
            "so I'd measure on the customer's real traffic, at their real concurrency, before turning it on; on a big model at low concurrency the same acceptance buys much more.\""),
    "cannotConclude": [
        "What EAGLE-3 does for an 8B or 70B model on a data-centre GPU: there a step costs far more than the drafting, so the same acceptance buys much more speed.",
        "Acceptance on your customer's traffic: it depends on the text, and 16 questions are a small sample.",
        "Tree drafts and other methods: this lab drafts one chain of {{k}} tokens. Tree drafting (vLLM has an experimental speculative_token_tree) checks several alternatives per step; MTP is a built-in head that drafts a chain.",
    ],
}

write(lab)
