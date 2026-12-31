"""Writes content/labs/lab12.json: quantization on the RTX 3070, with nothing new to download: Qwen3-1.7B in BF16
and in FP8 made as vLLM loads it, and Qwen3-4B in 4-bit AWQ, the model Lab 2's optional step downloads."""
from common import *

QUALITY_ANN = {
    "python3": "The lab venv's Python (the runner activates ~/.venvs/inferencelabs): the quality script needs only the standard library.",
    "tools/lab12/quality.py": "This lab's quality check: perplexity on a fixed text, the model's top token at every position, and 20 short questions answered greedily.",
    "--port {{port}}": "The port of the server this step started: vLLM listens on it, and the quality script sends its requests there.",
    "--out {{run_dir}}": "Save quality.json with the run: the report and the next steps read it.",
    "--reference {{run_dir}}/../../bf16": "Compare with the newest BF16 run of the 1.7B (step 2's runs folder, two levels up from this run's folder).",
    "-a {{run_dir}}/quality.txt": "tee -a: show the lines and append them to quality.txt in the run's folder, where the report reads them.",
}
QUALITY_BUBBLES = [
    {"pattern": "perplexity: ([\\d.]+) over ([\\d,]+) tokens", "kind": "insight", "title": "Perplexity {1}",
     "text": "Over {2} tokens of a fixed text. It's how surprised the model is by each next token, on average: lower is better. It compares models that share a tokenizer, as every Qwen3 does."},
    {"pattern": "perplexity change against the reference: ([-+][\\d.]+)%", "kind": "insight", "title": "{1}% against the BF16 1.7B",
     "text": "How much more surprised this model is by the same text than the 1.7B in BF16. For the same model, a fraction of a percent is noise and several percent a real loss. For a bigger model, below zero means it reads the text better."},
    {"pattern": "top-1 agreement with the reference: ([\\d.]+)%", "kind": "insight", "title": "Same top token {1}% of the time",
     "text": "At each position of the text, this model's most likely next token against the BF16 1.7B's. For the same model, every disagreement is damage: a place greedy text could change. For a different model, it only says how differently it predicts."},
    {"pattern": "answers: (\\d+) of (\\d+) right", "kind": "info", "title": "{1} of {2} answers right",
     "text": "20 questions are a smoke test, not an evaluation: one answer is 5 points."},
    {"pattern": "answers identical to the reference: (\\d+) of (\\d+)", "kind": "info", "title": "{1} of {2} answers word for word",
     "text": "Greedy answers that match the BF16 1.7B's token for token. A different answer can still be right."},
    {"pattern": "quality check failed", "kind": "error", "title": "Quality check failed",
     "text": "The server didn't answer the quality requests: see the line above. The benchmark's numbers are still saved."},
]


def bench_sweep(model):
    return bench(model, "--isl 128 --osl 256 --extra-inputs ignore_eos:true --concurrency 1,8 --benchmark-duration 20 "
                        "--benchmark-grace-period 30 --warmup-request-count 4")


def quality(model, reference=True):
    ref = " --reference {{run_dir}}/../../bf16" if reference else ""
    return f"python3 tools/lab12/quality.py --port {{{{port}}}} --model {model} --out {{{{run_dir}}}}{ref} | tee -a {{{{run_dir}}}}/quality.txt"


BENCH10_ANN = {**BENCH_ANN,
    "--isl 128": "Short prompts: the KV cache stays small, so each decode step reads little more than the weights.",
    "--osl 256": "256 tokens per answer, exactly (ignore_eos): enough decode steps to average over.",
    "--concurrency 1,8": "Two benchmarks, one after the other: one user (the decode floor, where the weights' bytes matter most) and 8 users (a batch, where they matter less).",
    "--benchmark-duration 20": "20 seconds per level.",
    "--benchmark-grace-period 30": "After the 20 seconds, wait up to 30 more for answers still running, so none is cut off.",
    "--warmup-request-count 4": "Four unmeasured requests first at each level, so cold caches don't count.",
}


# The server's lines this lab's steps copy to the console: the weights, the KV cache memory and size, the concurrency, the
# FP8 warning on cards without FP8, and the kernel vLLM picks for the weights.
KERNEL_GREP = "Model loading took|Available KV cache memory|GPU KV cache size|Maximum concurrency|native support for FP8|Using awq_marlin kernel|(Using|Selected) [A-Za-z0-9]+Kernel for"
# Lab 12's check step downloads nothing: the shared texts that say it does are replaced.
OFFLINE_ANN = {"HF_HUB_OFFLINE=1": "Don't contact Hugging Face: the model and its tokenizer are already in your cache, from Lab 2 (step 1 checked) or, for the optional copies, from step 5. Without it, one stalled request to the Hub can hang the start for minutes."}


def lab12_bubbles(bubbles):
    """The shared server bubbles, with the missing-weights one pointing at this lab's steps."""
    out = []
    for b in bubbles:
        if b.get("title") == "Weights not in the cache":
            b = {**b, "text": "This step runs offline. Step 1 checks the two main models and names the Lab 2 step that downloads a missing one; step 5 downloads the optional copies. Then start again."}
        out.append(b)
    return out


def variant_step(step_id, title, model, explain, watch, after, extra="", reference=True, ann=None, bubbles=None, optional=False):
    st = {
        "id": step_id,
        "title": title,
        "kind": "local",
        "group": "gpu",
        "aiperf": True,
        "explain": explain,
        "watch": watch,
        "after": after,
        "command": self_serve(model, "{{max_len}}", extra, grep=KERNEL_GREP) + bench_sweep(model) + "\n" + quality(model, reference),
        "annotations": {**UTIL_SELF, **SELF_ANN, **BENCH10_ANN, **QUALITY_ANN, **OFFLINE_ANN, **(ann or {})},
        "bubbles": lab12_bubbles([SERVER_BUBBLES[i] for i in (0, 1, 2, 5, 6, 7, 8, 9)]) + FREE_BUBBLES + QUALITY_BUBBLES + (bubbles or []),
    }
    if optional:
        st["optional"] = True
    return st


# The drive the models land on: Windows' C: in WSL, seen at /mnt/c (Ubuntu's own disk reports its virtual size, which
# says nothing about the real drive); the disk with your home folder on Linux.
PICK_DISK = "if grep -qi microsoft /proc/version && [ -d /mnt/c ]; then D=/mnt/c; W=C:; else D=\"$HOME\"; W='your home disk:'; fi\n"
FREE_C_ANN = {
    "if": "Pick the drive to check: run what follows then when the test succeeds, else what follows else.",
    "grep": "Search text.",
    "-qi microsoft": "Quietly, in any case: does the kernel's version string name Microsoft? Only in WSL.",
    "/proc/version": "The running kernel's version string.",
    "&&": "And…",
    "[": "test: is the condition inside the brackets true?",
    "-d /mnt/c": "…is there a folder /mnt/c, Windows' C: drive?",
    "]": "The end of the test.",
    "then": "In WSL…",
    "D=/mnt/c": "…check C:, where Windows keeps Ubuntu's virtual disk (unless you moved it). Ubuntu's own disk reports its virtual size, which says nothing about the real drive,",
    "W=C:": "and call it C: in the messages.",
    "else": "On a Linux machine…",
    "D=\"$HOME\"": "…check the disk with your home folder, where the Hugging Face cache lives,",
    "W='your home disk:'": "and call it that.",
    "fi": "End of the if.",
    "FREE_GB=$(df": "Keep the free space in FREE_GB. df (disk free) reports a drive's free space.",
    "--output avail": "Only the available space, no other columns.",
    "-BG \"$D\"": "In whole GiB, rounded up (Windows calls these GB too), for the drive picked above.",
    "awk": "A small text-processing language: here it picks the number out of df's output.",
    "'NR==2 {print $1+0}')": "Take df's second line (the first is a header) and keep the number: \"21G\" becomes 21.",
}
FP8_ANN = {"--quantization fp8": "Quantize the weights to FP8 while they load, one scale per weight matrix: no FP8 checkpoint needed."}
NO_FP8_BUBBLE = {"pattern": "does not have native support for FP8", "kind": "insight", "title": "No FP8 arithmetic on Ampere",
                 "text": "vLLM stores the weights in FP8 and its Marlin kernel converts them to 16 bits just before multiplying: the bytes shrink, the arithmetic doesn't."}
MARLIN_BUBBLE = {"pattern": "(?i)(awq_marlin|marlin)", "kind": "insight", "title": "Marlin kernels",
                 "text": "vLLM's mixed-precision kernels for Ampere and newer: they stream 4- or 8-bit weights and unpack them to 16 bits in registers, just before multiplying."}

lab = {
    "id": "lab12",
    "number": 12,
    "status": "ready",
    "title": "Quantization: fewer bytes per token",
    "tags": ["Free", "About 45 minutes", "Your RTX 3070, in WSL"],
    "why": (
        "Lab 2 showed that one user's decode step is mostly reading the weights: fewer bytes, faster tokens. "
        "[[Quantization]] stores the weights in fewer bits than the 16 of [[BF16]]: 8 ([[FP8]]) or 4 ([[AWQ]], "
        "[[W4A16]]). That buys one of two things. The same model gets faster and leaves more room for the [[KV cache]]; "
        "or a bigger model fits in the bytes you had. This lab measures both with models Lab 2 already downloaded: "
        "Qwen3-1.7B in BF16 and in FP8 that vLLM makes as it loads the model, and Qwen3-4B in 4 bits. Each run also "
        "checks quality: [[perplexity]] on a fixed text, how often the top token matches the BF16 1.7B's, and 20 short "
        "questions.\n\n"
        "Your 3070 is an Ampere card: it has no FP8 arithmetic. vLLM still reads 8-bit and 4-bit weights, and its "
        "[[Marlin]] kernels turn them back into 16-bit numbers inside the GPU, just before multiplying. So the bytes "
        "shrink and the arithmetic stays 16-bit. Cards from the RTX 40 series on compute in FP8 directly, and can store "
        "the KV cache in FP8 too: the last step tries that and shows what Ampere says."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "BF16 model", "default": "Qwen/Qwen3-1.7B",
         "help": "Lab 2's bigger model, in its original 16-bit weights: about 3.2 GiB. The reference the others are compared with. The text's numbers are for this default."},
        {"id": "model_w4", "label": "4-bit model", "default": "Qwen/Qwen3-4B-AWQ",
         "help": "Qwen3-4B with 4-bit AWQ weights, Qwen's own build (Apache-2.0): 2.7 GB, the model Lab 2's optional 4-bit step downloads."},
        {"id": "model_fp8", "label": "8-bit copy (optional steps)", "default": "RedHatAI/Qwen3-1.7B-FP8-dynamic",
         "help": "Only for the optional download section: Qwen3-1.7B with FP8 weights, one scale per output channel, made by Red Hat with llm-compressor (Apache-2.0). 2.7 GB."},
        {"id": "model_w4s", "label": "4-bit copy (optional steps)", "default": "RedHatAI/Qwen3-1.7B-quantized.w4a16",
         "help": "Only for the optional download section: Qwen3-1.7B with 4-bit integer weights in groups of 64, each with its own scale and zero point (Apache-2.0). 2.0 GB."},
        {"id": "port", "label": "Server port", "default": "8000", "help": "Where vLLM listens inside WSL."},
        {"id": "headroom", "label": "Headroom for Windows (MiB)", "default": "512",
         "help": "GPU memory left free when vLLM starts, as in Lab 2: Windows draws your desktop on the same GPU."},
        {"id": "max_len", "label": "Max model length", "default": "1024",
         "help": "Short, as in Lab 2, so the BF16 model's KV cache can hold the 8-user benchmark (8 × 384 tokens) after its 3.2 GiB of weights."},
        {"id": "bandwidth", "label": "Peak memory bandwidth (GB/s)", "default": "448", "gpu": "bandwidthGbs",
         "help": "From the card Setup recognised, or your card's spec sheet. The report divides each model's bytes per token by it for the decode floor. RTX 3070: 448 GB/s."},
    ],
    "sections": [
        {
            "title": "Ready",
            "intro": "This lab reuses Lab 2's [[vLLM]] venv and two models Lab 2 downloads: Qwen3-1.7B (its step 3) and Qwen3-4B-AWQ (its optional step 10, 2.7 GB). The FP8 model is made from the BF16 one while vLLM loads it. Nothing downloads here: if a model is missing, the check names the Lab 2 step that fetches it, and the buttons open each model's page.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check vLLM and the two models",
                    "kind": "setup",
                    "links": [
                        {"label": "1.7B on Hugging Face", "url": "https://huggingface.co/{{model}}"},
                        {"label": "4-bit 4B on Hugging Face", "url": "https://huggingface.co/{{model_w4}}"},
                    ],
                    "explain": "Confirms Lab 2's vLLM install, then looks for each model in your Hugging Face cache, offline. A model that's missing stops the check with the Lab 2 step that downloads it: this lab's main steps download nothing.",
                    "watch": "The vLLM version, then one folder per model.",
                    "command": (CHECK_VLLM + "export HF_HUB_OFFLINE=1\n"
                                "~/.venvs/vllm/bin/hf download {{model}} --quiet 2>/dev/null || { echo \"{{model}} isn't in your cache: download it first (Lab 2's step 3 does, for its 1.7B)\"; exit 1; }\n"
                                "~/.venvs/vllm/bin/hf download {{model_w4}} --quiet 2>/dev/null || { echo \"{{model_w4}} isn't in your cache: download it first (Lab 2's optional step 10 does, 2.7 GB)\"; exit 1; }"),
                    "annotations": {**CHECK_ANN,
                        "HF_HUB_OFFLINE=1": "Hugging Face's tools use only the local cache from here on: nothing is downloaded.",
                        "download": "Offline, this only checks the cache: it prints the model's folder if every file is there, and fails if not.",
                        "1": "Stop with exit code 1: the step shows as failed, with the Lab 2 step to run first.",
                        "2>/dev/null": "Hide hf's own error for a model that isn't cached: the message after || says what to do.",
                        "\"{{model}} isn't in your cache: download it first (Lab 2's step 3 does, for its 1.7B)\"": "Said when the BF16 model isn't complete in your cache. Lab 2's step 3 downloads its 1.7B, the default here; another model you set needs its own download.",
                        "\"{{model_w4}} isn't in your cache: download it first (Lab 2's optional step 10 does, 2.7 GB)\"": "Said when the 4-bit model isn't in your cache. Lab 2's optional step 10 downloads Qwen3-4B-AWQ, the default here.",
                    },
                    "bubbles": [
                        {"pattern": "vLLM (\\S+)", "kind": "success", "title": "vLLM {1}", "text": "Lab 2's install is there."},
                        {"pattern": "No vLLM venv yet", "kind": "error", "title": "Do Lab 2's install first", "text": "Lab 2's step 2 installs vLLM, and its steps 3 and 10 download the two models."},
                        {"pattern": "snapshots/\\w+", "kind": "success", "once": False, "title": "A model is in your cache", "text": "Two folders, one per model, and the servers can start offline."},
                        {"pattern": "isn't in your cache: (.+)", "kind": "warn", "title": "A model is missing", "text": "{1}. Run that step in Lab 2, then this check again. The buttons above open the models' pages."},
                    ],
                },
            ],
        },
        {
            "title": "The same model in 16 and 8 bits",
            "intro": (
                "Each step starts its own server, runs one user and then eight, checks quality, and stops the server, so "
                "nothing is left running between steps. Predict the bytes first. Qwen3-1.7B has 1.41 billion parameters in "
                "its layers and 0.31 billion in its embedding, which doubles as the output layer and is read in full on "
                "every step (0.62 GB). FP8 shrinks only the layers: 2.82 GB in BF16, 1.41 GB in 8 bits. So the bytes per "
                "token are about 3.4 and 2.0 GB, not 3.4 and 1.7."
            ),
            "steps": [
                variant_step(
                    "bf16", "BF16: the reference", "{{model}}",
                    "The original 16-bit weights, as in Lab 2's step 8. Predict ITL at one user from the line in Lab 2's report: its fixed cost per step plus 3.44 GB ÷ its effective bandwidth. The floor alone, 3.44 GB ÷ {{bandwidth}} GB/s, is the least it could be.",
                    "Weights in the log (about 3.2 GiB), then ITL p50 at one user, then the quality lines. This run becomes the reference for the steps after it.",
                    "This is the reference: every later step compares its quality with this run, so run it first.",
                    reference=False),
                variant_step(
                    "fp8", "FP8 made as it loads: half the bytes of the layers", "{{model}}",
                    "The same BF16 files, with [[--quantization]] fp8: vLLM converts each layer's weights to 8-bit floats while it loads them, with one scale per weight matrix, so there's nothing new to download. The embedding and output layer stay BF16. Your card has no FP8 arithmetic, so vLLM picks a weight-only [[Marlin]] kernel. Predict the weights (1.41 GB + 0.62 GB ≈ 1.9 GiB), the room that frees for the KV cache, and ITL on your Lab 2 line at 2.03 GB. Then predict the quality: a little below BF16's?",
                    "A warning that your GPU has no native FP8, then the weights and the KV cache size. ITL at one user and at eight, then the quality lines against step 2.",
                    ("In the test run on an RTX 3070 with vLLM 0.19.1 it loaded in 5 s into 1.9 GiB, 1.3 GiB less than BF16: room for "
                     "about 12,400 more tokens of KV cache, at 112 KiB each. Its cache held 32,512 tokens against 15,008 for BF16 earlier "
                     "in the same session, but more memory was free when it started (6,642 MiB against 6,105), and that bought the rest: "
                     "compare the GiB the weights gave back, not the token counts. Then the quality lines: perplexity 7.4 million "
                     "against 18.8, the top token matching BF16's at none of 950 positions, and 0 of 20 answers right. It wrote nonsense. "
                     "It wasn't faster either: AIPerf reported 11.3 ms per token, but it counted 273 tokens in each 256-token answer, "
                     "because nonsense splits into tokens differently, so a real token took about 12 ms, slower than BF16's 10 to 11. "
                     "Lab 2's line says 6.4 ms for 2.03 GB; this lab can't tell you why the converted model is that slow on this card, "
                     "only that it is. A benchmark times tokens; it doesn't read them. Only the quality check, and the odd token count, "
                     "gave it away. On cards "
                     "with FP8 arithmetic vLLM takes another path, and a small rise in perplexity is FP8's usual cost. On yours, the "
                     "optional section's FP8 checkpoint tells the format from the conversion."),
                    extra=" --quantization fp8", ann=FP8_ANN, bubbles=[NO_FP8_BUBBLE]),
            ],
        },
        {
            "title": "More model in the same bytes",
            "intro": (
                "4 bits per weight give you a choice: the same model in fewer bytes, or a bigger model in the bytes you had. "
                "Qwen3-4B has 4.0 billion parameters: 3.63 billion in its 36 layers and 0.39 billion in its embedding, "
                "which doubles as its output layer. In BF16 that's 8.0 GB (7.5 GiB): on an 8 GB card, more than vLLM gets once "
                "Windows has its share. Qwen's [[AWQ]] build "
                "stores the layers in 4 bits, in groups of 128 weights that share a 16-bit scale and a 4-bit zero point "
                "(about 4.2 bits a weight): 1.89 GB, plus the 0.78 GB embedding in 16 bits. That's 2.7 GB in all: fewer "
                "bytes per token than the 1.7B in BF16, for 2.3 times the parameters."
            ),
            "steps": [
                variant_step(
                    "w4", "Qwen3-4B in 4 bits: a bigger model in fewer bytes", "{{model_w4}}",
                    "Qwen's AWQ build of Qwen3-4B. vLLM converts it for [[Marlin]] as it loads, and Marlin streams the 4-bit weights and unpacks them in registers. Predict the weights (about 2.5 GiB) and ITL on your Lab 2 line at 2.67 GB: below the 1.7B's in BF16, and a little above the line for unpacking. Then predict the quality against the 1.7B: is a 4B in 4 bits better or worse than a 1.7B in 16?",
                    "awq_marlin in the log, the weights and the KV cache size, ITL at one user and at eight, then the quality lines against the 1.7B.",
                    ("In the test run on an RTX 3070: 2.5 GiB of weights, and 8.5 ms per token at one user against the BF16 1.7B's 10.2, "
                     "1.2 times faster for 2.3 times the parameters. Lab 2's line (about 1.25 ms per step, plus the bytes at 395 GB/s, "
                     "88% of the peak) puts them at 8.0 and 10.0 ms. Both ran within half a millisecond of it, less than a session's own "
                     "spread: the same BF16 step took 10.95 ms in an earlier session. Lab 2's own 4-bit run shows the cost of unpacking "
                     "4-bit weights, and of 36 layers to the 1.7B's 28, more clearly: 8.9 ms where the line said 8.0. At eight users the lead shrank to 6%, 642 against "
                     "607 tokens/s. Each token still came faster, 11.1 ms against 12.6, because a decode step for eight users still "
                     "mostly reads weights on this card. Most of the rest went on prefill: reading a prompt is arithmetic, the 4B does "
                     "about 2.6 times as much per prompt token (3.63 against 1.41 billion parameters in its layers), and its first "
                     "token took 257 ms against 114. Quality: 20 of 20 answers right against the 1.7B's 19, but a perplexity 8.8% higher on the fixed text, "
                     "with the top token the same at 65% of positions. The two checks disagree, and neither is wrong: 20 questions and one "
                     "text tell a working model from a broken one, not two close ones apart. Nor can this lab say how much of the 4B's "
                     "perplexity is its 4 bits: its BF16 original, 7.5 GiB, doesn't fit beside Windows on an 8 GB card. The optional section measures 4 "
                     "bits on the 1.7B."),
                    bubbles=[MARLIN_BUBBLE]),
            ],
        },
        {
            "title": "Optional: the same 1.7B in 8 and 4 bits (a download)",
            "intro": (
                "The steps above can't say what 4 bits cost one model: the 4-bit model is a different, bigger one. Red Hat "
                "publishes Qwen3-1.7B itself in FP8 and in 4 bits (Apache-2.0), 2.7 and 2.0 GB. They'd go into Ubuntu's "
                "Hugging Face cache, which lives inside WSL's virtual disk on your Windows drive. Open their pages first, "
                "and download only if you have the room. Unlike the steps above, these weren't run on the RTX 3070 when "
                "this lab was written: predict, then see."
            ),
            "steps": [
                {
                    "id": "get",
                    "title": "Download the 1.7B's quantized copies (4.7 GB)",
                    "kind": "setup",
                    "optional": True,
                    "links": [
                        {"label": "FP8 copy on Hugging Face", "url": "https://huggingface.co/{{model_fp8}}"},
                        {"label": "4-bit copy on Hugging Face", "url": "https://huggingface.co/{{model_w4s}}"},
                    ],
                    "explain": "Each page shows the model's files, size and licence, and how it was made. This step checks the free space (on C: in Windows), then downloads both into the Hugging Face cache (~/.cache/huggingface/hub), where vLLM finds them by name. On Windows, that cache is inside WSL's virtual disk, a file on C: that grows as files arrive and doesn't shrink by itself when they're deleted. The last step of this section removes them again.",
                    "watch": "The free space (on C: in Windows), then one folder per model.",
                    "command": (PICK_DISK +
                                "FREE_GB=$(df --output=avail -BG \"$D\" | awk 'NR==2 {print $1+0}')\n"
                                "echo \"free on $W $FREE_GB GB\"\n"
                                "[ \"$FREE_GB\" -ge 10 ] || { echo \"less than 10 GB free on $W not downloading 4.7 GB\"; exit 1; }\n"
                                "export HF_HUB_DISABLE_TELEMETRY=1\n"
                                "~/.venvs/vllm/bin/hf download {{model_fp8}} --quiet\n"
                                "~/.venvs/vllm/bin/hf download {{model_w4s}} --quiet"),
                    "annotations": {**CHECK_ANN, **FREE_C_ANN,
                        "\"free on $W $FREE_GB GB\"": "Say how much room the drive has.",
                        "[": "test: is the condition inside the brackets true?",
                        "\"$FREE_GB\"": "The free space, in GB, from the line above.",
                        "-ge 10": "Greater than or equal to 10: at least 10 GB free, for 4.7 GB of models and room for Windows.",
                        "]": "The end of the test.",
                        "\"less than 10 GB free on $W not downloading 4.7 GB\"": "Said when there isn't room; the step then stops without downloading.",
                        "1": "Stop with exit code 1: the step shows as failed, and nothing was downloaded.",
                        "~/.venvs/vllm/bin/hf": "Hugging Face's command-line tool, from Lab 2's vLLM venv.",
                        "download": "Download a model's files into the Hugging Face cache (~/.cache/huggingface/hub). Run again, it only checks what's there.",
                    },
                    "bubbles": [
                        {"pattern": "free on (C:|your home disk):? (\\d+) GB", "kind": "info", "title": "{2} GB free on {1}", "text": "The models add 4.7 GB on this drive (in Windows, to WSL's disk on C:)."},
                        {"pattern": "less than 10 GB free", "kind": "warn", "title": "Not enough room", "text": "Nothing was downloaded. Free some space on that drive first, or skip this optional section."},
                        {"pattern": "snapshots/\\w+", "kind": "success", "once": False, "title": "A copy is in your cache", "text": "Two folders, one per model: the next two steps can start them offline."},
                    ],
                },
                variant_step(
                    "fp8ckpt", "FP8 checkpoint: one scale per channel", "{{model_fp8}}",
                    "Red Hat's FP8 copy, made with llm-compressor: one scale per output channel instead of one per matrix, and the same 2.0 GB per token as step 3. On your card vLLM runs it with the same weight-only Marlin kernel. Predict the speed: about step 3's, if the kernel is what made that slow. Its quality tells you whether step 3's result came from the FP8 format or from converting at load time.",
                    "On an RTX 30, the warning that your GPU has no native FP8 (vLLM then runs the weights through Marlin); on a newer card, the FP8 kernel it selects. Then the weights, ITL at one user and at eight, and the quality lines against step 2.",
                    "Compare with step 3. Same speed and much better quality: the format works on your card, and the conversion at load time is what failed. Both broken: the kernel is the problem on this card and vLLM version. A perplexity a few percent above BF16's, with most answers the same, is FP8's usual cost.",
                    ann=FP8_ANN, bubbles=[NO_FP8_BUBBLE], optional=True),
                variant_step(
                    "w4same", "4-bit 1.7B: what 4 bits cost the same model", "{{model_w4s}}",
                    "Red Hat's 4-bit copy: integers in groups of 64 weights, each group with its own scale and zero point, about 4.4 bits a weight going by the files' size. The embedding and output layer stay BF16. Predict the bytes per token (0.78 GB + 0.62 GB ≈ 1.4 GB) and ITL on your Lab 2 line at 1.4 GB. Then predict the quality cost: 16 values per weight instead of 65,536.",
                    "The kernel vLLM picks (Marlin again), the weights, ITL at one user and at eight, then the quality lines against step 2.",
                    "This is the same-model comparison the 4B step couldn't make: its perplexity change is what 4 bits cost the 1.7B. Set it beside the 4B's, which mixes the same kind of loss with a different, bigger model.",
                    bubbles=[MARLIN_BUBBLE], optional=True),
                {
                    "id": "rm",
                    "title": "Remove the quantized copies",
                    "kind": "setup",
                    "optional": True,
                    "links": [{"label": "WSL disk space (Microsoft)", "url": "https://learn.microsoft.com/en-us/windows/wsl/disk-space"}],
                    "explain": "Deletes both copies from Ubuntu's Hugging Face cache. Ubuntu gets the space back at once. Windows gets it back only when WSL's disk is compacted or set to sparse: Microsoft's page on WSL disk space, behind the button, explains both.",
                    "watch": "The two models removed, then the free space (on C: in Windows).",
                    "command": ("~/.venvs/vllm/bin/hf cache rm model/{{model_fp8}} model/{{model_w4s}} -y\n" + PICK_DISK +
                                "df --output=avail -BG \"$D\" | awk -v w=\"$W\" 'NR==2 {print \"free on \" w \" \" $1+0 \" GB\"}'"),
                    "annotations": {**FREE_C_ANN,
                        "~/.venvs/vllm/bin/hf": "Hugging Face's command-line tool, from Lab 2's vLLM venv.",
                        "cache": "hf cache: look after the local cache of downloaded models.",
                        "rm": "Remove the models named after it: all their files and folders in the cache.",
                        "-y": "Yes: don't ask for confirmation, since a lab step can't answer.",
                        "df": "Disk free: how much room a drive has.",
                        "-v": "Set an awk variable before reading:",
                        "w=\"$W\"": "w, the drive's name, for the sentence.",
                        "'NR==2 {print \"free on \" w \" \" $1+0 \" GB\"}'": "Take df's second line (the first is a header) and print the number of GB as a sentence.",
                    },
                    "bubbles": [
                        {"pattern": "free on C: (\\d+) GB", "kind": "info", "title": "{1} GB free on C:", "text": "If it didn't grow, WSL's disk still holds the space: compact it, or set it to sparse."},
                        {"pattern": "free on your home disk: (\\d+) GB", "kind": "info", "title": "{1} GB free on your home disk", "text": "The models' 4.7 GB are back."},
                    ],
                },
            ],
        },
        {
            "title": "Optional: the KV cache in 8 bits",
            "intro": "Weights are read once per step; the [[KV cache]] grows with every token of every request. Storing it in FP8 halves its size, so twice the tokens fit. That needs FP8 support in the attention kernels: on Ada (RTX 40), Hopper and Blackwell it works; on your Ampere card, see what happens.",
            "steps": [
                {
                    "id": "kv-fp8",
                    "title": "Try an FP8 KV cache",
                    "kind": "local",
                    "group": "gpu",
                    "optional": True,
                    "explain": "The BF16 model with [[--kv-cache-dtype]] fp8. Predict the KV cache size against step 2's: twice the tokens, in the same memory. On an RTX 3070 with vLLM 0.19.1, expect it not to start: the step shows why.",
                    "watch": "On an RTX 40 or newer: twice the tokens per GiB of cache, so 'GPU KV cache size' ÷ 'Available KV cache memory' about twice step 2's. On Ampere: the error that ends the start.",
                    "after": "On Ampere vLLM's attention backends have no FP8 KV path that runs without the CUDA compiler: FlashInfer would compile one at start-up (it needs nvcc), and Triton's needs E4M3, which Ampere's Triton can't generate. So the 3070 keeps its KV cache in 16 bits. On cards that support it, an FP8 KV cache is the cheapest way to fit more users, at a small cost in accuracy.",
                    "command": (self_serve("{{model}}", "{{max_len}}", " --kv-cache-dtype fp8", grep="Model loading took|Available KV cache memory|GPU KV cache size|Maximum concurrency").replace(
                                    "{ tail -25 {{run_dir}}/server.log; exit 1; }", "{ grep -E 'Error: ' {{run_dir}}/server.log | sort -u | tail -4; exit 1; }") +
                                "echo \"KV cache in FP8: started\""),
                    "annotations": {**UTIL_SELF, **SELF_ANN, **OFFLINE_ANN,
                                    "--kv-cache-dtype fp8": "Store the KV cache in 8-bit floats (E4M3), with a scale per layer.",
                                    "\"KV cache in FP8: started\"": "Printed only if the server came up.",
                                    "-E 'Error: '": "If the server dies, show its distinct error lines: the cause is there, above the long traceback.",
                                    "sort": "sort -u: sort the lines and keep one of each.",
                                    "-u": "Unique: drop repeated lines.",
                                    "-4": "tail -4: the last four of them."},
                    "bubbles": lab12_bubbles([SERVER_BUBBLES[i] for i in (0, 2, 5, 6, 7, 8, 9)]) + FREE_BUBBLES + [
                        {"pattern": "Could not find nvcc", "kind": "insight", "title": "FlashInfer needs the CUDA compiler",
                         "text": "vLLM picked FlashInfer for the FP8 KV cache, which compiles its kernels when the server starts. Ubuntu has the driver's runtime but not the CUDA toolkit, so there's no nvcc to compile with."},
                        {"pattern": "fp8e4nv not supported in this architecture", "kind": "insight", "title": "No E4M3 on Ampere",
                         "text": "Triton can't generate FP8 E4M3 code for compute capability 8.6. FP8 arrived with Ada (8.9) and Hopper (9.0)."},
                        {"pattern": "KV cache in FP8: started", "kind": "success", "title": "FP8 KV cache running",
                         "text": "Compare tokens per GiB of cache memory with step 2's: about twice as many. The token counts alone also follow the memory free at the start."},
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "w_fp8", "step": "fp8", "label": "FP8 weights in memory (GiB)", "metric": "log:weights_gib", "unit": "GiB",
         "hint": "(1.41 G × 1 byte + 0.31 G × 2 bytes) ÷ 1.074"},
        {"id": "itl_bf16", "step": "bf16", "label": "BF16 ITL p50, one user (ms)", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms",
         "hint": "your Lab 2 line at 3.44 GB (the test run's line: 1.25 ms + 3.44 GB ÷ 395 GB/s ≈ 10.0 ms); the floor alone is 3.44 GB ÷ {{bandwidth}} GB/s"},
        {"id": "itl_fp8", "step": "fp8", "label": "FP8 ITL p50, one user (ms)", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms",
         "hint": "your Lab 2 line at 2.03 GB (the test run's line says 6.4 ms)"},
        {"id": "itl_w4", "step": "w4", "label": "4-bit 4B ITL p50, one user (ms)", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms",
         "hint": "your Lab 2 line at 2.67 GB (the test run's line says 8.0 ms), plus a little for unpacking"},
        {"id": "ppl_w4", "step": "w4", "label": "4-bit 4B perplexity on the fixed text", "metric": "file:quality.txt:perplexity: ([\\d.]+)", "unit": "",
         "hint": "step 2's perplexity, then: lower for a bigger model, higher for coarser weights"},
    ],
    "values": {
        "w16": {"step": "bf16", "metric": "log:weights_gib"},
        "w8": {"step": "fp8", "metric": "log:weights_gib"},
        "w4": {"step": "w4", "metric": "log:weights_gib"},
        "kv16": {"step": "bf16", "metric": "log:kv_tokens"},
        "kv8": {"step": "fp8", "metric": "log:kv_tokens"},
        "itl16": {"step": "bf16", "metric": "sweep:at:1:inter_token_latency.p50"},
        "itl8": {"step": "fp8", "metric": "sweep:at:1:inter_token_latency.p50"},
        "itl4": {"step": "w4", "metric": "sweep:at:1:inter_token_latency.p50"},
        "tp16": {"step": "bf16", "metric": "sweep:at:8:output_token_throughput.avg"},
        "tp4": {"step": "w4", "metric": "sweep:at:8:output_token_throughput.avg"},
        "speed8": {"op": "ratio", "a": "itl16", "b": "itl8"},
        "speed4": {"op": "ratio", "a": "itl16", "b": "itl4"},
        "tgain4": {"op": "pct", "a": "tp4", "b": "tp16"},
        # The room FP8's weights free, in tokens: each token's KV cache is the BF16 run's cache memory ÷ its tokens.
        "kvg16": {"step": "bf16", "metric": "log:kv_gib"},
        "kvpt": {"op": "ratio", "a": "kvg16", "b": "kv16"},
        "kvkib": {"op": "mul", "a": "kvpt", "b": "k1048576"},
        "wfree8": {"op": "diff", "a": "w16", "b": "w8"},
        "kvfree8": {"op": "ratio", "a": "wfree8", "b": "kvpt"},
        "k1048576": {"const": 1048576},
        "pc8": {"step": "fp8", "metric": "file:quality.txt:perplexity change against the reference: ([-+][\\d.]+)%"},
        "pc4": {"step": "w4", "metric": "file:quality.txt:perplexity change against the reference: ([-+][\\d.]+)%"},
        "ok16": {"step": "bf16", "metric": "file:quality.txt:answers: (\\d+) of"},
        "ok8": {"step": "fp8", "metric": "file:quality.txt:answers: (\\d+) of"},
        "ok4": {"step": "w4", "metric": "file:quality.txt:answers: (\\d+) of"},
        # Broken (fewer than half BF16's answers right) or working: the summary says which.
        "okhalf": {"op": "mul", "a": "ok16", "b": "khalf"},
        "khalf": {"const": 0.5},
        "fp8say": {"op": "lt", "a": "ok8", "b": "okhalf",
                   "then": "but answered {=ok8:0} of 20 questions: on this card and vLLM version the conversion broke the model, and only the quality check showed it",
                   "else": "and answered {=ok8:0} of 20 questions against BF16's {=ok16:0}, its perplexity {=pc8:+0.0}% against BF16's"},
        "bw": {"param": "bandwidth"},
        "gb16": {"const": 3.44},
        "gb8": {"const": 2.03},
        "gb4": {"const": 2.67},
        "floor16": {"op": "ratio", "a": "gb16", "b": "bw"},
        "floor8": {"op": "ratio", "a": "gb8", "b": "bw"},
        "floor4": {"op": "ratio", "a": "gb4", "b": "bw"},
        "f16ms": {"op": "mul", "a": "floor16", "b": "k1000"},
        "f8ms": {"op": "mul", "a": "floor8", "b": "k1000"},
        "f4ms": {"op": "mul", "a": "floor4", "b": "k1000"},
        "k1000": {"const": 1000},
    },
    "report": [
        {"type": "tiles", "title": "What fewer bits bought",
         "sub": "One user's ITL against the BF16 1.7B's, and the 8-user throughput, on the same GPU.",
         "tiles": [
             {"label": "One user, FP8 1.7B", "value": "speed8", "fmt": "x0.00", "sub": "{=itl16:0.0} ms → {=itl8:0.0} ms per token (p50); check its quality below before trusting it"},
             {"label": "One user, 4-bit 4B", "value": "speed4", "fmt": "x0.00", "sub": "{=itl16:0.0} ms → {=itl4:0.0} ms per token, for 2.3 times the parameters"},
             {"label": "Eight users, 4-bit 4B", "value": "tgain4", "fmt": "+%0", "sub": "{=tp4:#,0} against {=tp16:#,0} output tokens/s"},
             {"label": "Memory FP8's weights gave back", "value": "wfree8", "fmt": "0.00", "unit": "GiB", "sub": "Room for about {=kvfree8:#,0} more tokens of KV cache, at {=kvkib:0} KiB each. The caches, {=kv8:#,0} against {=kv16:#,0} tokens, also differ by the memory free when each started: see the table."},
         ]},
        {"type": "compare", "title": "Bytes and speed",
         "sub": "The floor is the bytes read per token ÷ {{bandwidth}} GB/s: 3.44 GB for the BF16 1.7B, 2.03 for FP8 and 2.67 for the 4-bit 4B, embedding and output layer included. Above it: a fixed cost per step, reads slower than the peak (Lab 2's line measures both) and, for quantized weights, unpacking them. Free at start is the GPU memory free as the step began: more of it means a bigger KV cache, whatever the weights. The optional rows fill in if you ran those steps.",
         "rows": [{"label": "BF16 1.7B", "step": "bf16"}, {"label": "FP8 1.7B, made at load", "step": "fp8"}, {"label": "4-bit 4B (AWQ)", "step": "w4"},
                  {"label": "FP8 1.7B checkpoint (optional)", "step": "fp8ckpt"}, {"label": "4-bit 1.7B (optional)", "step": "w4same"}],
         "cols": [
             {"label": "Weights", "metric": "log:weights_gib", "unit": "GiB", "fmt": "0.00"},
             {"label": "KV cache", "metric": "log:kv_tokens", "unit": "tok", "fmt": "#,0"},
             {"label": "Free at start", "metric": "log:free_mib", "unit": "MiB", "fmt": "#,0"},
             {"label": "ITL p50, 1 user", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms", "fmt": "0.0"},
             {"label": "ITL p50, 8 users", "metric": "sweep:at:8:inter_token_latency.p50", "unit": "ms", "fmt": "0.0"},
             {"label": "Output tok/s, 8 users", "metric": "sweep:at:8:output_token_throughput.avg", "fmt": "#,0"},
         ],
         "bar": {"label": "ITL p50 at one user (ms): lower is better", "metric": "sweep:at:1:inter_token_latency.p50", "unit": "ms", "fmt": "0.0"}},
        {"type": "tiles", "title": "The floors you predicted",
         "sub": "Bytes per token ÷ {{bandwidth}} GB/s, with no overhead at all.",
         "tiles": [
             {"label": "BF16 1.7B floor", "value": "f16ms", "fmt": "0.0", "unit": "ms", "sub": "3.44 GB per token; measured {=itl16:0.0} ms"},
             {"label": "FP8 1.7B floor", "value": "f8ms", "fmt": "0.0", "unit": "ms", "sub": "2.03 GB per token; measured {=itl8:0.0} ms"},
             {"label": "4-bit 4B floor", "value": "f4ms", "fmt": "0.0", "unit": "ms", "sub": "2.67 GB per token; measured {=itl4:0.0} ms"},
         ]},
        {"type": "compare", "title": "What it did to quality",
         "sub": "Perplexity on the same fixed text, the share of positions where the top next token matches the BF16 1.7B's, and 20 short questions. For the same model, a rise is damage. For the 4B, a fall means a bigger model reads the text better, and its agreement only says how differently it predicts.",
         "rows": [{"label": "BF16 1.7B", "step": "bf16"}, {"label": "FP8 1.7B, made at load", "step": "fp8"}, {"label": "4-bit 4B (AWQ)", "step": "w4"},
                  {"label": "FP8 1.7B checkpoint (optional)", "step": "fp8ckpt"}, {"label": "4-bit 1.7B (optional)", "step": "w4same"}],
         "cols": [
             {"label": "Perplexity", "metric": "file:quality.txt:perplexity: ([\\d.]+)", "fmt": "#,0.000"},
             {"label": "Change", "metric": "file:quality.txt:perplexity change against the reference: ([-+][\\d.]+)%", "fmt": "+%#,0.00"},
             {"label": "Top token as the 1.7B's", "metric": "file:quality.txt:top-1 agreement with the reference: ([\\d.]+)%", "fmt": "%0.0"},
             {"label": "Answers right", "metric": "file:quality.txt:answers: (\\d+) of", "fmt": "0"},
             {"label": "Same as the 1.7B's", "metric": "file:quality.txt:answers identical to the reference: (\\d+) of", "fmt": "0"},
         ],
         "bar": {"label": "Answers right of 20: higher is better", "metric": "file:quality.txt:answers: (\\d+) of", "fmt": "0"}},
        {"type": "text", "title": "When the quality numbers look wrong",
         "text": ("A perplexity many times BF16's, a top-token agreement near zero, or answers that read as nonsense mean the "
                  "quantized model isn't working: the kernels or the checkpoint don't suit this card and vLLM version. That isn't what "
                  "quantization costs. Look at the answers in the run's quality.json, and at the token count: AIPerf counting more "
                  "tokens per answer than the server made is another sign. In testing, the FP8 that vLLM 0.19.1 made at load "
                  "(--quantization fp8) did exactly that on an RTX 3070. A perplexity a few percent off, as the 4-bit 4B's was, is a "
                  "real difference, but one text can't say whether it comes from the 4 bits or from the model.")},
    ],
    "say": ("\"On my {=gpu}, the 4-bit Qwen3-4B decoded one user's tokens in {=itl4:0.0} ms against {=itl16:0.0} ms for "
            "Qwen3-1.7B in BF16, {=speed4:0.00}× faster for 2.3 times the parameters, because it reads fewer bytes per token: "
            "{=w4:0.0} GiB of weights against {=w16:0.0}. At eight users its throughput lead was {=tgain4:+0}%: one read of the "
            "weights serves the whole batch, and the bigger model's prefill costs more. The FP8 that vLLM made at load took "
            "{=w8:0.0} GiB, room for about {=kvfree8:#,0} more tokens of KV cache, {=fp8say}. The 4B answered {=ok4:0} of 20 "
            "against the 1.7B's {=ok16:0}, with its perplexity {=pc4:+0.0}% against the 1.7B's: checks this small catch a "
            "broken model, not a close one.\""),
    "cannotConclude": [
        "The quality of a model on your task: one fixed text and 20 easy questions catch a broken quantization, not a 1% loss on code or reasoning. Real evaluations use thousands of questions (lm-eval-harness, for example).",
        "What 4 bits cost the 4B itself: its BF16 original, 7.5 GiB, doesn't fit beside Windows on an 8 GB card. The optional section measures that cost on the 1.7B instead.",
        "What an RTX 40 (Ada), Hopper or Blackwell GPU would show: FP8 there is also arithmetic, at about twice BF16's rate, and Blackwell adds NVFP4. The weight-only kernels here only save bytes.",
    ],
}

write(lab)
