"""Writes content/labs/lab11.json: long context on the RTX 3070 (Qwen3-1.7B in vLLM, prompts up to 15,000 tokens,
chunked prefill on, off and smaller)."""
from common import *

# The measured texts below come from the runs in AFTER; the step texts say what to look for.
AFTER = {
    "chunked": (
        "In testing the KV cache needed 112 KiB per token, what the config predicts, and vLLM's log agreed: 2.56 GiB for "
        "23,984 tokens. One 16,384-token request takes 1.75 GiB of it, so only 1.46 fit at once. TTFT went from 50 ms at "
        "512 tokens to 1,891 ms at 15,000: about 11,800 prompt tokens a second up to 2,048 tokens, 7,900 at 15,000. A "
        "straight line through the short prompts predicted 1,334 ms; the fit's squared term, attention, was 43% of the "
        "long prompt's TTFT. Every later token paid too: ITL rose from 9.5 ms with a short prompt to 13.6 ms with 15,000 "
        "tokens of context, +4.1 ms, against the 3.8 ms that reading 1.72 GB of KV cache at 448 GB/s takes. And the user "
        "decoding beside the long prompt waited: its tokens normally came every 9.5 ms, but about one step per 2,048-token "
        "chunk (8 here) took up to 328 ms, 1.8 s lost in all."),
    "whole": (
        "With chunking off, the other user's pauses became one: 1,765 ms without a token, against 328 ms with chunks. "
        "The total it lost was the same, 1.76 s against 1.78: chunking doesn't make the prefill cheaper, it spreads it so "
        "no single gap is long. The long prompt itself was a little faster in one piece (1,790 ms alone against 1,891). "
        "Not because of the extra steps: at 4,096 tokens two chunks cost only about 5 ms more than one. The difference "
        "grows with the prompt and sits in the fit's squared part (3.1 against 3.6 ms per (1,000 tokens)², while the "
        "per-token part is the same): attention cost more done in chunks. The bigger step budget also needs more working "
        "memory: the KV cache shrank from 23,984 to 22,016 tokens."),
    "chunk512": (
        "512-token chunks cut the longest pause to 92 ms (from 328 with 2,048 and 1,765 with none), spread over 30 slow "
        "steps; the total lost was again about 1.76 s. The long prompt paid for it: 2,034 ms alone, 14% more than in one "
        "piece: 30 steps each pay their fixed cost, attention costs more in chunks (as it did at 2,048), and 512 tokens "
        "use the GPU less fully than 2,048. That's the dial: smaller chunks protect the users already decoding (their worst ITL), bigger chunks get new "
        "prompts their first token sooner."),
    "small": (
        "Qwen3-0.6B needed exactly the same 112 KiB per token: the KV cache depends on layers, KV heads and head size, not "
        "on parameters, and those are the same. With 2.1 GiB less weights, its KV cache held 43,648 tokens: 2.66 requests "
        "of 16,384 against 1.46. Its ITL more than doubled with a long context, 3.9 to 8.3 ms: +4.3 ms of KV reads, "
        "about the 1.7B's +4.1, on a step less than half as long. And attention was 59% of its 15,000-token TTFT: the squared "
        "term was about the same as the 1.7B's (3.1 ms per (1,000 tokens)² against 3.1 to 3.6), because attention's "
        "work depends on the same layers and heads. Only the weights' part shrank."),
}

LONG_ANN = {
    "python3": "The lab venv's Python (the runner activates ~/.venvs/inferencelabs): the script needs only the standard library.",
    "tools/lab11/longctx.py": "This lab's client. Its prompts are random token ids, so each one's length is exact and none shares a first block with another: the prefix cache never helps, and every prompt is prefilled from scratch.",
    "--port {{port}}": "The server this step started.",
    "--model {{model}}": "The model the server loaded: requests name it.",
    "--model {{model_small}}": "The smaller model this server loaded: requests name it.",
    "--long {{long}}": "The long prompt, in tokens. It must fit under the max model length with room for the answer.",
    "--bandwidth {{bandwidth}}": "Your card's peak memory bandwidth: the script divides the KV cache a step reads by it.",
    "--parts kv,ttft,decode,stall": "All four measurements: the KV cache per token, TTFT against prompt length, ITL against context length, and the stall another user feels.",
    "--parts kv,ttft,stall": "The measurements chunking changes: TTFT against prompt length and the stall another user feels (decode doesn't change).",
    "--out {{run_dir}}": "Save longctx.json, every timing, in this run's folder.",
    "-a {{run_dir}}/longctx.txt": "tee -a: show the lines and append them to longctx.txt in the run's folder, where the report reads them.",
}

LONG_BUBBLES = [
    {"pattern": "kv per token: (\\d+) layers x (\\d+) KV heads x (\\d+) dims x 2 \\(K and V\\) x 2 bytes = ([\\d,]+) bytes \\(([\\d.]+) KiB\\)", "kind": "insight",
     "title": "KV cache: {5} KiB per token",
     "text": "{1} layers × {2} KV heads × {3} numbers, for K and for V, 2 bytes each in BF16. Compare it with what vLLM's log said above: its KV cache memory divided by its tokens."},
    {"pattern": "ttft ([\\d,]+) tokens: p50 ([\\d,.]+) ms .*?, ([\\d,]+) prompt tokens/s", "kind": "info", "once": False,
     "title": "{1} tokens: {2} ms", "text": "{3} prompt tokens a second. Watch the rate fall as prompts grow: each new token's attention looks at every token before it."},
    {"pattern": "at ([\\d,]+) tokens the squared part, attention, is (\\d+)% of the TTFT", "kind": "insight", "title": "Attention: {2}% of a {1}-token prefill",
     "text": "TTFT = a + b × L + c × L². The b part is the weights' work, the same for every token. The c part is attention, which grows with the square of the prompt: at short lengths you can't see it, at long ones it bends the line."},
    {"pattern": "a straight line through 512-4,096 tokens predicts ([\\d,]+) ms at ([\\d,]+); measured ([\\d,]+) ms", "kind": "insight", "title": "Predicted {1} ms, measured {3}",
     "text": "Extrapolating from short prompts underestimates a long one: the extra is attention."},
    {"pattern": "itl with ([\\d,]+) tokens of context: ([\\d.]+) ms", "kind": "info", "once": False, "title": "{1} tokens of context: {2} ms a token",
     "text": "Every decode step reads all the weights and the whole KV cache of the request so far."},
    {"pattern": "reading ([\\d,]+) tokens of KV cache \\(([\\d.]+) GB\\) at ([\\d.]+) GB/s takes ([\\d.]+) ms a step; measured \\+([\\d.]+) ms", "kind": "insight",
     "title": "The KV cache: +{5} ms a step", "text": "{2} GB of KV cache at {3} GB/s is {4} ms per step if read at full speed. The measured extra is what a long context costs every later token."},
    {"pattern": "its longest pause was ([\\d,]+) ms, (\\d+) slow steps, ([\\d,]+) ms lost; the long prompt's TTFT ([\\d,]+) ms", "kind": "insight", "once": False,
     "title": "The other user: a {1} ms pause", "text": "Its tokens normally come every few ms. While the long prompt was prefilled it waited: {2} slow steps, {3} ms lost in all. The long prompt's own first token took {4} ms."},
    {"pattern": "the server takes at most ([\\d,]+) tokens per request: the long prompt is ([\\d,]+) tokens", "kind": "warn",
     "title": "The long prompt: {2} tokens", "text": "The client keeps 1,000 tokens of the max model length for the answer. The report labels what was measured; a prediction made for a longer prompt will come out high."},
    {"pattern": "error: (.*)", "kind": "error", "title": "The client stopped", "text": "{1}"},
]

# vLLM's warning whenever chunked prefill is turned off, whatever the model.
WHOLE_BUBBLES = [
    {"pattern": "does not officially support disabling chunked prefill", "kind": "info", "title": "vLLM's warning about chunking off",
     "text": "vLLM prints it for any model when chunked prefill is off: on is the default it's tested with. One measurement here is fine; leave chunking on when you serve."},
]


def long_step(step_id, title, explain, watch, extra="", parts="kv,ttft,stall", model="{{model}}", optional=False, bubbles=()):
    st = {
        "id": step_id,
        "title": title,
        "kind": "local",
        "group": "gpu",
        "explain": explain,
        "watch": watch,
        "after": AFTER[step_id],
        # A step's own bubbles watch server lines too (chunking off's warning): copy those lines to the console with the rest.
        "command": (self_serve(model, "{{max_len}}", extra, grep="|".join(["Model loading took|Available KV cache memory|GPU KV cache size|Maximum concurrency"] + [b["pattern"] for b in bubbles]))
                    + f"python3 tools/lab11/longctx.py --port {{{{port}}}} --model {model} --long {{{{long}}}} --bandwidth {{{{bandwidth}}}} --parts {parts} --out {{{{run_dir}}}} | tee -a {{{{run_dir}}}}/longctx.txt"),
        "annotations": {**UTIL_SELF, **SELF_ANN, **LONG_ANN, **EXTRA_ANN},
        # By title, not position: the shared list grows. FREE_BUBBLES are in it.
        "bubbles": [b for b in SERVER_BUBBLES if b["title"] != "Serving"] + LONG_BUBBLES + list(bubbles),
    }
    st["annotations"] = {k: v for k, v in st["annotations"].items() if k in st["command"] or k in UTIL_SELF or k in SELF_ANN}
    if optional:
        st["optional"] = True
    return st


EXTRA_ANN = {
    "--no-enable-chunked-prefill": "Turn chunked prefill off: a prompt is prefilled in one step, however long, and every other request in the batch waits for that step.",
    "--max-num-batched-tokens {{max_len}}": "The token budget of one step. With chunking off it must hold a whole prompt, so it's the max model length.",
    "--max-num-batched-tokens 512": "A smaller token budget per step: long prompts go in 512-token chunks instead of vLLM's default 2,048 on this card.",
}


def keyed(step, label, key):
    return {"label": label, "step": step, "key": key}


lab = {
    "id": "lab11",
    "number": 11,
    "status": "ready",
    "title": "Long context: what a long prompt costs",
    "tags": ["Free", "About 30 minutes", "Your RTX 3070, in WSL"],
    "why": (
        "Agents carry long contexts: a system prompt, tool results, retrieved documents, the conversation so far. A long "
        "prompt costs three times. Its [[prefill]] makes its own first token late. Its [[KV cache]] is read again at every "
        "[[decode]] step, so every later token is slower. And while it's prefilled, the other users on the same server "
        "wait. [[Chunked prefill]] splits a long prompt into pieces that share each step with the others' decode, so nobody "
        "waits for the whole prefill at once.\n\n"
        "Here you measure all three on Qwen3-1.7B (the default model) with prompts up to 15,000 tokens, predict the KV cache per token from "
        "the model's shape, then turn chunking off and make the chunks smaller."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-1.7B",
         "help": "{{model.params}} parameters, {{model.weights_gb}} GB of weights, {{model.kv_kib}} KiB of KV cache per token. The default is Lab 2's bigger model, already in your cache: it accepts 40,960 tokens, more than an 8 GB card's KV cache holds."},
        {"id": "model_small", "label": "Smaller model (optional step)", "default": "Qwen/Qwen3-0.6B",
         "help": "{{model_small.params}} parameters, {{model_small.weights_gb}} GB of weights, {{model_small.kv_kib}} KiB of KV cache per token. The default is Lab 2's smaller model, also in your cache. The optional last step repeats step 2 with it."},
        {"id": "port", "label": "Server port", "default": "8000", "help": "Where vLLM listens inside WSL."},
        {"id": "headroom", "label": "Headroom for Windows (MiB)", "default": "512",
         "help": "GPU memory left free when vLLM starts, as in Lab 2: Windows draws your desktop on the same GPU."},
        {"id": "max_len", "label": "Max model length", "default": "16384",
         "help": "The longest request vLLM accepts: the long prompt plus its answer. vLLM refuses to start if one request this long doesn't fit in the KV cache."},
        {"id": "long", "label": "Long prompt (tokens)", "default": "15000",
         "help": "The longest prompt the client sends. The client keeps it 1,000 tokens under the max model length."},
        {"id": "bandwidth", "label": "Peak memory bandwidth (GB/s)", "default": "448", "gpu": "bandwidthGbs",
         "help": "From the card Setup recognised, or your card's spec sheet. The client divides the KV cache a step reads by it. RTX 3070: 448 GB/s."},
    ],
    "sections": [
        {
            "title": "Ready",
            "intro": "This lab reuses Lab 2's [[vLLM]] venv and models.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check vLLM and the model",
                    "kind": "setup",
                    "explain": "Confirms Lab 2's vLLM install, then makes sure {{model}}, and {{model_small}} for the optional last step, are in your cache (Lab 2 downloaded the defaults).",
                    "watch": "The vLLM version, then the models' folders.",
                    "command": (CHECK_VLLM
                                + "export HF_HUB_DISABLE_TELEMETRY=1\n"
                                + "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model}} --quiet\n"
                                + "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model_small}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model_small}} --quiet"),
                    "annotations": {**CHECK_ANN},
                    "bubbles": [
                        {"pattern": "vLLM (\\S+)", "kind": "success", "title": "vLLM {1}", "text": "Lab 2's install is there."},
                        {"pattern": "No vLLM venv yet", "kind": "error", "title": "Do Lab 2's install first", "text": "Lab 2's step 2 installs vLLM."},
                        {"pattern": "snapshots/\\w+", "kind": "success", "title": "The models are in your cache", "text": "The servers below can start offline."},
                    ],
                },
            ],
        },
        {
            "title": "A long prompt, three costs",
            "intro": "One server with vLLM's defaults, chunks of 2,048 tokens on this card. The client measures each cost in turn.",
            "steps": [
                long_step("chunked", "Long prompts with vLLM's defaults",
                          "Starts vLLM with room for 16,384-token requests, then: the KV cache per token from the model's config; TTFT at 512 to 15,000 tokens, three tries each; ITL with a short, a 4,096-token and a 15,000-token context; and one user decoding while another sends 15,000 tokens.",
                          "The KV cache per token, then vLLM's own KV cache size in its log. TTFT growing faster than the prompt. ITL growing with the context. The decoding user's longest pause.",
                          parts="kv,ttft,decode,stall"),
            ],
        },
        {
            "title": "Chunked prefill: off, then smaller",
            "intro": "The same model and prompts. Only the size of the pieces a long prompt is prefilled in changes.",
            "steps": [
                long_step("whole", "Chunked prefill off: one prompt, one step",
                          "Starts vLLM with chunked prefill off, so the step budget must hold a whole prompt, then measures TTFT and the other user's stall again. Decode doesn't change, so it's skipped.",
                          "The longest pause: the whole prefill in one step. The long prompt's own TTFT against step 2's.",
                          extra=" --no-enable-chunked-prefill --max-num-batched-tokens {{max_len}}", bubbles=WHOLE_BUBBLES),
                long_step("chunk512", "Smaller chunks: 512 tokens a step",
                          "Starts vLLM with a 512-token step budget, then measures TTFT and the stall again.",
                          "A shorter longest pause than step 2's, and a later first token for the long prompt.",
                          extra=" --max-num-batched-tokens 512"),
            ],
        },
        {
            "title": "Optional: a smaller model, the same KV cache?",
            "intro": "The {{model_small.name}} has {{model_small.weights_gb}} GB of weights to the {{model.name}}'s {{model.weights_gb}}, and {{model_small.layers}} layers × {{model_small.kv_heads}} KV heads × {{model_small.head_dim}} numbers to its {{model.layers}} × {{model.kv_heads}} × {{model.head_dim}}. With the defaults that's a third of the weights and exactly the same layers, KV heads and head size.",
            "steps": [
                long_step("small", "The smaller model: the same KV cache per token?",
                          "Repeats step 2 with the smaller model.",
                          "{{model_small.kv_kib}} KiB of KV cache per token against the {{model.name}}'s {{model.kv_kib}}. With the defaults: the same per token, so the smaller weights leave a bigger KV cache in tokens, and ITL grows faster with the context, because the KV cache is a bigger share of what each step reads.",
                          parts="kv,ttft,decode,stall", model="{{model_small}}", optional=True),
            ],
        },
    ],
    "predictions": [
        {"id": "kv_kib", "step": "chunked", "label": "KV cache per token, {{model.name}} (KiB)", "metric": "file:longctx.txt:result kv: ([\\d.]+) KiB", "unit": "KiB",
         "hint": "{{model.layers}} layers, each with {{model.kv_heads}} KV heads of {{model.head_dim}} numbers, for K and for V, 2 bytes each"},
        {"id": "ttft_long", "step": "chunked", "label": "TTFT of the long prompt, {{long}} tokens asked for (ms)", "metric": "file:longctx.txt:result ttft \\d+: ([\\d.]+) ms", "unit": "ms",
         "hint": "About 12,000 prompt tokens a second for short prompts with the default model on an RTX 3070, and attention grows with the square of the length"},
        {"id": "itl_long", "step": "chunked", "label": "ITL with the long prompt as context, {{long}} tokens asked for (ms)", "metric": "file:longctx.txt:result itl: .*long ([\\d.]+) ms", "unit": "ms",
         "hint": "About 9.5 ms with a short prompt (the default model on an RTX 3070), plus {{long}} tokens × {{model.kv_kib}} KiB of KV cache read at {{bandwidth}} GB/s at every step"},
        {"id": "gap_whole", "step": "whole", "label": "The other user's longest pause, chunking off (ms)", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms", "unit": "ms",
         "hint": "The whole {{long}}-token prefill in one step, while the other user's next token waits"},
    ],
    "values": {
        "kvk": {"step": "chunked", "metric": "file:longctx.txt:result kv: ([\\d.]+) KiB"},
        "kvgb": {"step": "chunked", "metric": "file:longctx.txt:result kv: .* ([\\d.]+) GB at"},
        "gib_kib": {"const": 1048576},
        "kvgib": {"step": "chunked", "metric": "file:server.log:Available KV cache memory: ([\\d.]+) GiB"},
        "kvtok": {"step": "chunked", "metric": "file:server.log:GPU KV cache size: ([\\d,]+) tokens"},
        "kvkib": {"op": "mul", "a": "kvgib", "b": "gib_kib"},
        "kvmeas": {"op": "ratio", "a": "kvkib", "b": "kvtok"},
        "conc": {"step": "chunked", "metric": "file:server.log:Maximum concurrency for [\\d,]+ tokens per request: ([\\d.]+)x"},
        "longn": {"step": "chunked", "metric": "file:longctx.txt:result long: (\\d+) tokens"},
        "t512": {"step": "chunked", "metric": "file:longctx.txt:result ttft 512: ([\\d.]+) ms"},
        "tlong": {"step": "chunked", "metric": "file:longctx.txt:result ttft \\d+: ([\\d.]+) ms"},
        "att": {"step": "chunked", "metric": "file:longctx.txt:result fit: .*attention (\\d+)%"},
        "line": {"step": "chunked", "metric": "file:longctx.txt:result fit: .*line (\\d+) ms"},
        "itls": {"step": "chunked", "metric": "file:longctx.txt:result itl: short ([\\d.]+) ms"},
        "itll": {"step": "chunked", "metric": "file:longctx.txt:result itl: .*long ([\\d.]+) ms"},
        "plus": {"step": "chunked", "metric": "file:longctx.txt:result itl: .*plus ([\\d.]+) ms"},
        "read": {"step": "chunked", "metric": "file:longctx.txt:result itl: .*read ([\\d.]+) ms"},
        "gapc": {"step": "chunked", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms"},
        "lostc": {"step": "chunked", "metric": "file:longctx.txt:result stall: .*extra (\\d+) ms"},
        "gapw": {"step": "whole", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms"},
        "tlongw": {"step": "whole", "metric": "file:longctx.txt:result ttft \\d+: ([\\d.]+) ms"},
        "gap5": {"step": "chunk512", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms"},
        "tlong5": {"step": "chunk512", "metric": "file:longctx.txt:result ttft \\d+: ([\\d.]+) ms"},
        "tcost5": {"op": "pct", "a": "tlong5", "b": "tlongw"},
        "kvtoks": {"step": "small", "metric": "file:server.log:GPU KV cache size: ([\\d,]+) tokens"},
        "itlss": {"step": "small", "metric": "file:longctx.txt:result itl: short ([\\d.]+) ms"},
        "itlls": {"step": "small", "metric": "file:longctx.txt:result itl: .*long ([\\d.]+) ms"},
    },
    "report": [
        {"type": "tiles", "title": "A long prompt, three costs",
         "sub": "{{model}} with vLLM's defaults: chunks of 2,048 tokens on this card. The long prompt is {=longn:#,0} tokens.",
         "tiles": [
             {"label": "TTFT, the long prompt", "value": "tlong", "fmt": "#,0", "unit": "ms",
              "sub": "{=t512:0} ms at 512 tokens; a straight line through the short prompts predicts {=line:#,0} ms"},
             {"label": "ITL with it as context", "value": "itll", "fmt": "0.0", "unit": "ms",
              "sub": "{=itls:0.0} ms with a short prompt: +{=plus:0.0} ms, where reading its KV cache takes {=read:0.0} ms"},
             {"label": "Another user's longest pause", "value": "gapc", "fmt": "#,0", "unit": "ms",
              "sub": "{=lostc:#,0} ms lost in all while the long prompt was prefilled"},
             {"label": "KV cache per token", "value": "kvmeas", "fmt": "0.0", "unit": "KiB",
              "sub": "from vLLM's log; the config predicts {=kvk:0.0} KiB. {=conc:0.00} requests of {{max_len}} tokens fit at once"},
         ]},
        {"type": "compare", "title": "TTFT against prompt length",
         "sub": "One user, the median of three tries, vLLM's default chunks. Twice the tokens takes more than twice the time once attention shows.",
         "rows": [keyed("chunked", "512 tokens", "512"), keyed("chunked", "1,024 tokens", "1024"), keyed("chunked", "2,048 tokens", "2048"),
                  keyed("chunked", "4,096 tokens", "4096"), keyed("chunked", "8,192 tokens", "8192"), keyed("chunked", "{=longn:#,0} tokens", "long")],
         "cols": [{"label": "TTFT", "metric": "file:longctx.txt:result ttft {key}: ([\\d.]+) ms", "unit": "ms", "fmt": "#,0"}],
         "bar": {"label": "TTFT (ms)", "metric": "file:longctx.txt:result ttft {key}: ([\\d.]+) ms", "unit": "ms", "fmt": "#,0"}},
        {"type": "compare", "title": "Chunked prefill: what the other user felt",
         "sub": "One user decoding while a second sends the long prompt, the median of three tries. Slow steps took over three times the usual ITL.",
         "rows": [{"label": "No chunking", "step": "whole"}, {"label": "2,048-token chunks (vLLM's default here)", "step": "chunked"},
                  {"label": "512-token chunks", "step": "chunk512"}, {"label": "{{model_small.name}} model, 2,048-token chunks", "step": "small"}],
         "cols": [
             {"label": "Longest pause", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms", "unit": "ms", "fmt": "#,0"},
             {"label": "Slow steps", "metric": "file:longctx.txt:result stall: .*slow steps (\\d+)", "fmt": "0"},
             {"label": "Time lost", "metric": "file:longctx.txt:result stall: .*extra (\\d+) ms", "unit": "ms", "fmt": "#,0"},
             {"label": "Long prompt's TTFT", "metric": "file:longctx.txt:result ttft \\d+: ([\\d.]+) ms", "unit": "ms", "fmt": "#,0"},
             {"label": "KV cache", "metric": "file:server.log:GPU KV cache size: ([\\d,]+) tokens", "unit": "tokens", "fmt": "#,0"},
         ],
         "bar": {"label": "The other user's longest pause (ms)", "metric": "file:longctx.txt:result stall: .*max gap (\\d+) ms", "unit": "ms", "fmt": "#,0"}},
        {"type": "text", "title": "Why the line bends",
         "text": "[[Prefill]] does two kinds of work. Multiplying every prompt token through the weights costs the same for each token, so it grows with the prompt: the b part of the fit. [[Attention]] compares each token with every token before it, so it grows with the square of the prompt: the c part. Short prompts hide it; at {=longn:#,0} tokens it was {=att:0}% of the TTFT. In testing, the 0.6B model, with a third of the 1.7B's weights but the same layers and heads, had about the same c: attention's work doesn't depend on the weights."},
    ],
    "say": ("\"On my {=gpu}, {{model}} took {=tlong:#,0} ms to the first token of a {=longn:#,0}-token prompt, against {=t512:0} ms "
            "for 512 tokens; attention was {=att:0}% of it. Every later token cost {=plus:0.0} ms more than with a short prompt "
            "({=itll:0.0} against {=itls:0.0} ms), about the time to read its {=kvgb:0.00} GB of KV cache at {=kvmeas:0} KiB per "
            "token. While it was prefilled, another user's longest pause was {=gapw:#,0} ms with chunking off, {=gapc:#,0} ms "
            "with vLLM's 2,048-token chunks and {=gap5:#,0} ms with 512-token chunks. The total wait stayed about {=lostc:#,0} "
            "ms: chunking spreads it, and costs the long prompt {=tcost5:0}% more TTFT at 512-token chunks.\""),
    "cannotConclude": [
        "How a bigger card or model behaves: a data-centre GPU prefills many times faster, so the same prompt stalls others for less, but a 70B model needs 320 KiB of KV cache per token (80 layers × 8 KV heads × 128 × 2 × 2 bytes).",
        "Contexts longer than 15,000 tokens: Qwen3 accepts 40,960, but this card's KV cache holds about 24,000 tokens, so longer ones need a smaller model, an FP8 KV cache or a bigger card.",
        "How well the model uses a long context: these prompts are random tokens, which time the work exactly and say nothing about the answers.",
        "Several long prompts at once: one at a time here. A long prompt's chunk takes the whole step's token budget, so a second long prompt waits until the first is prefilled (--long-prefill-token-threshold caps one prompt's share; it's off by default).",
    ],
}

write(lab)
