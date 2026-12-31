"""Writes content/labs/lab10.json: structured output on the RTX 3070 (Qwen3-1.7B in vLLM, JSON with and without a grammar)."""
import sys

from common import *

# The measured texts below come from the run in AFTER; the step texts say what to look for.
AFTER = {
    "xgr": (
        "Greedy, a 1.7B model may not need the help: in testing all 20 free answers parsed and matched the schema, and "
        "the grammar changed not one token (the same answers, the same fields right). It's insurance, and cheap: ITL rose "
        "1 to 3% in two runs, because the mask is computed on the CPU while the GPU runs the step. A new schema cost about "
        "2 ms. The first structured request after start-up cost about half a second, once per server; the first ever on "
        "this machine took several seconds (4.8 s in testing), one-time work that is then cached on disk. Sampled at "
        "temperature 1, one free answer in 20 came wrapped in a ```json code fence: valid JSON inside, but not as sent, so "
        "a strict parser rejects it. With the schema all 20 matched. And the cut-off test shows the limit: an answer "
        "stopped by max_tokens is cut mid-object, grammar or not."),
    "guid": (
        "Per token, llguidance and xgrammar cost the same within this lab's noise: 1 to 3% of ITL in two runs each, and "
        "which one came out ahead swapped between the runs. With 20 to 24 requests a run, differences that small can't be "
        "told apart. What clearly differs is when the work happens. llguidance compiled a new schema in no measurable time "
        "(0 ms in testing, against xgrammar's 2), because it works out each mask as it goes. Its first structured request "
        "after start-up took longer: 1.6 to 2 s, against xgrammar's 0.5. With many different schemas, llguidance's zero "
        "compile adds up; with a few reused ones, both cost the same once warm."),
    "outlines": (
        "Outlines built a new state machine for every new schema: about 0.85 s each in testing, against 2 ms for xgrammar "
        "and none for llguidance. Once built, its masks cost one user little (about 1%), but at eight users ITL rose 40 to "
        "50%: each sequence's mask is put together on the CPU, and the GPU waits for all of them before it can sample. "
        "That's why vLLM's default moved to xgrammar."),
    "small": (
        "The 0.6B model's step takes about 3.8 ms against the 1.7B's 9.4, so the same CPU work per mask is a bigger share "
        "of a shorter step: in testing ITL rose about 2% at one user and about 3% at eight. A new schema's compile and the "
        "first request cost about the same as with the 1.7B: both models share Qwen3's tokenizer, which the grammar is "
        "compiled against. It still wrote valid JSON greedily, 20 of 20, but got fewer fields right (48 of 60 against 51): "
        "a smaller model knows less, and a grammar can't add that."),
}

STRUCT_ANN = {
    "python3": "The lab venv's Python (the runner activates ~/.venvs/inferencelabs): the script needs only the standard library.",
    "tools/lab10/structured.py": "This lab's client: 20 order messages, each sent five ways (schema in the prompt only, response_format json_schema, a new schema every time, then free and with the schema sampled at temperature 1), at one user and at eight, with every answer checked.",
    "--port {{port}}": "The server this step started.",
    "--model {{model}}": "The model the server loaded: requests name it.",
    "--model {{model_small}}": "The smaller model this server loaded: requests name it.",
    "--users {{users}}": "The second concurrency level, after one user.",
    "--out {{run_dir}}": "Save structured.json, every answer with its times, in this run's folder.",
    "-a {{run_dir}}/structured.txt": "tee -a: show the lines and append them to structured.txt in the run's folder, where the report reads them.",
}

STRUCT_BUBBLES = [
    {"pattern": "free c1: (\\d+) requests · valid JSON (\\d+)/\\d+ \\((\\d+) with", "kind": "insight", "title": "Free: {2} of {1} parse as JSON",
     "text": "Only asked for JSON, the model wrote JSON that parses as sent {2} times; {3} parse once the code fences or words around them are cut away. A program reading tool calls usually can't guess."},
    {"pattern": "schema c1: (\\d+) requests · valid JSON (\\d+)/\\d+ .* matches the schema (\\d+)/", "kind": "success", "title": "With the schema: {2} of {1} parse, {3} match",
     "text": "The grammar masks every token that would break the schema, so the shape can't go wrong while the answer is allowed to finish."},
    {"pattern": "fields right (\\d+)/(\\d+)", "kind": "info", "once": False, "title": "{1} of {2} fields right",
     "text": "Priority, refund and total quantity, against the expected answers. A grammar fixes the shape, not the facts."},
    {"pattern": "cut-off test: max_tokens 20 with the schema -> finish_reason (\\w+), valid JSON: (\\w+)", "kind": "insight", "title": "Cut off: valid JSON {2}",
     "text": "finish_reason {1}: the answer stopped at max_tokens, mid-object. A grammar only promises the shape of an answer that finishes, so leave room."},
    {"pattern": "schema ITL change at 1 user: ([-+][\\d.]+)% · at (\\d+) users: ([-+][\\d.]+)%", "kind": "insight", "title": "Grammar per token: {1}% at 1 user, {3}% at {2}",
     "text": "The mask is computed on the CPU for every sequence at every step. Its cost shows as a change in ITL against the free answers."},
    {"pattern": "a new schema every request: TTFT p50 (\\d+) ms against (\\d+) ms cached \\(([-+]\\d+) ms\\)", "kind": "insight", "title": "A new schema: {3} ms",
     "text": "Each new schema is compiled into a grammar before its first token: {1} ms against {2} ms when the compiled grammar is cached. Reuse schemas: the cache is keyed by the schema's text."},
    {"pattern": "first request with a schema since the server started: TTFT (\\d+) ms", "kind": "insight", "title": "The first schema: {1} ms, once",
     "text": "The first structured request after start-up waits while the grammar engine sets itself up for this model's 151,000-token vocabulary. It happens once per server: warm it up with one structured request before real traffic arrives."},
    {"pattern": "sampled at temperature 1: matches the schema (\\d+)/(\\d+) free, (\\d+)/(\\d+) with it", "kind": "success", "title": "Sampled: {1} of {2} free, {3} of {4} with the schema",
     "text": "Greedy decoding follows the model's best guess, which here was already valid JSON. Sampling picks less likely tokens too, and some of them break the format. The mask applies before sampling, so with the schema every pick keeps the shape."},
    {"pattern": "structured output failed: (.*)", "kind": "error", "title": "A request failed",
     "text": "{1}"},
]


def struct_step(step_id, title, backend, explain, watch, optional=False, model="{{model}}"):
    st = {
        "id": step_id,
        "title": title,
        "kind": "local",
        "group": "gpu",
        "explain": explain,
        "watch": watch,
        "after": AFTER[step_id],
        "command": (self_serve(model, "{{max_len}}", f" --structured-outputs-config.backend {backend}")
                    + f"python3 tools/lab10/structured.py --port {{{{port}}}} --model {model} --users {{{{users}}}} --out {{{{run_dir}}}} | tee -a {{{{run_dir}}}}/structured.txt"),
        "annotations": {**UTIL_SELF, **SELF_ANN, **STRUCT_ANN,
                        f"--structured-outputs-config.backend {backend}": {
                            "xgrammar": "Compile schemas with xgrammar, vLLM's default engine (from CMU and the MLC team; NVIDIA's TensorRT-LLM and SGLang use it too).",
                            "guidance": "Compile schemas with llguidance, Microsoft's Rust engine behind the guidance library, which computes each mask on the fly instead of precomputing tables.",
                            "outlines": "Compile schemas with Outlines, which turns the schema into a regular expression and that into a state machine ahead of time.",
                        }[backend]},
        "bubbles": [SERVER_BUBBLES[i] for i in (0, 1, 2, 5, 6, 7, 8, 9)] + FREE_BUBBLES + STRUCT_BUBBLES,
    }
    if optional:
        st["optional"] = True
    return st


def keyed(step, label, key):
    return {"label": label, "step": step, "key": key}


lab = {
    "id": "lab10",
    "number": 10,
    "status": "ready",
    "title": "Structured output: what a schema costs",
    "tags": ["Free", "About 30 minutes", "Your RTX 3070, in WSL"],
    "why": (
        "Agents call tools by writing JSON: a function's name and its arguments. Asked for JSON, a small model usually "
        "writes it, and sometimes doesn't: a code fence around it, a missing field, a word where a number should be. "
        "[[Structured output]] removes the \"sometimes\". The server compiles a [[JSON schema]] into a grammar, and at "
        "every decode step it masks the tokens that would break it ([[constrained decoding]]).\n\n"
        "Here you measure both sides on 20 short order messages: how often each way gives JSON that parses and matches "
        "the schema, whether its contents are right, and what the grammar costs per token and per new schema. vLLM ships "
        "several grammar engines; you compare the two fast ones, [[xgrammar]] (vLLM's default) and [[llguidance]]. "
        "NIM, TensorRT-LLM and SGLang offer the same response_format, built on the same engines."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-1.7B",
         "help": "{{model.params}} parameters, {{model.weights_gb}} GB of weights. The default is Lab 2's bigger model, already in your cache. Qwen3's thinking mode is switched off per request, so answers start with the JSON."},
        {"id": "model_small", "label": "Smaller model (optional step)", "default": "Qwen/Qwen3-0.6B",
         "help": "{{model_small.params}} parameters, {{model_small.weights_gb}} GB of weights. The default is Lab 2's smaller model, also in your cache. The optional last step repeats step 2 with it."},
        {"id": "port", "label": "Server port", "default": "8000", "help": "Where vLLM listens inside WSL."},
        {"id": "headroom", "label": "Headroom for Windows (MiB)", "default": "512",
         "help": "GPU memory left free when vLLM starts, as in Lab 2: Windows draws your desktop on the same GPU."},
        {"id": "max_len", "label": "Max model length", "default": "2048",
         "help": "Each request is about 400 prompt tokens (the instructions and the schema) and at most 400 answer tokens."},
        {"id": "users", "label": "Second concurrency level", "default": "8",
         "help": "After one user, every kind of request runs again with this many at once: the grammar's work grows with the batch."},
    ],
    "sections": [
        {
            "title": "Ready",
            "intro": "This lab reuses Lab 2's [[vLLM]] venv and model. vLLM installed its grammar engines with it.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check vLLM, its grammar engines and the model",
                    "kind": "setup",
                    "explain": "Confirms Lab 2's vLLM install and the two grammar engines it brought, then makes sure {{model}}, and {{model_small}} for the optional last step, are in your cache (Lab 2 downloaded the defaults).",
                    "watch": "The vLLM version, the engines' versions, then the model's folder.",
                    "command": (CHECK_VLLM
                                + "~/.venvs/vllm/bin/python -c \"import importlib.metadata as m; print('xgrammar', m.version('xgrammar'), '· llguidance', m.version('llguidance'), '· outlines_core', m.version('outlines_core'))\"\n"
                                + "export HF_HUB_DISABLE_TELEMETRY=1\n"
                                + "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model}} --quiet\n"
                                + "HF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model_small}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model_small}} --quiet"),
                    "annotations": {**CHECK_ANN,
                                    "-c \"import importlib.metadata as m; print('xgrammar', m.version('xgrammar'), '· llguidance', m.version('llguidance'), '· outlines_core', m.version('outlines_core'))\"":
                                        "Print the installed versions of the three grammar engines vLLM can use."},
                    "bubbles": [
                        {"pattern": "vLLM (\\S+)", "kind": "success", "title": "vLLM {1}", "text": "Lab 2's install is there."},
                        {"pattern": "xgrammar (\\S+) · llguidance (\\S+)", "kind": "success", "title": "xgrammar {1}, llguidance {2}", "text": "vLLM's grammar engines, installed with it."},
                        {"pattern": "No vLLM venv yet", "kind": "error", "title": "Do Lab 2's install first", "text": "Lab 2's step 2 installs vLLM and its grammar engines."},
                        {"pattern": "snapshots/\\w+", "kind": "success", "title": "The model is in your cache", "text": "The servers below can start offline."},
                    ],
                },
            ],
        },
        {
            "title": "JSON with and without a grammar",
            "intro": (
                "Each step starts its own server with one grammar engine, sends every message five ways at one user and "
                "at eight, and stops the server. Greedy (temperature 0): the schema only in the prompt (free); the same "
                "prompt with response_format json_schema (schema: compiled once, then cached); a slightly different schema "
                "every time (fresh: compiled every time). Then sampled at temperature 1, free and with the schema. Predict "
                "first: how many of 20 free answers match the schema, greedy and sampled; how much the grammar slows each "
                "token; and what a new schema adds to the first token."
            ),
            "steps": [
                struct_step(
                    "xgr", "xgrammar: vLLM's default engine", "xgrammar",
                    "xgrammar compiles the schema into a pushdown automaton, and precomputes, for most of its states, which "
                    "of the vocabulary's 151,000 tokens are allowed. At each decode step vLLM's scheduler asks it for a "
                    "bitmask per sequence, and the GPU sets the forbidden tokens' [[logits]] to minus infinity before "
                    "sampling.",
                    "Free answers first: valid JSON, schema matches and fields right. Then the same with the schema, then "
                    "fresh schemas, each with TTFT and ITL. Then the cut-off test and the two summary lines."),
                struct_step(
                    "guid", "llguidance: masks computed on the fly", "guidance",
                    "llguidance takes the other approach: no big tables up front, a fast Rust parser that works out each "
                    "step's mask as it goes. Predict which engine compiles a new schema faster, and which adds less per token.",
                    "The same lines as step 2. Compare the fresh schemas' TTFT and the ITL changes with xgrammar's."),
            ],
        },
        {
            "title": "Optional: an older engine and a smaller model",
            "intro": "Outlines was the first widely used engine: it turns the schema into a regular expression, and that into a state machine over the vocabulary, all before the first token. Then the same measurements on a model whose steps are shorter, so the grammar's share shows.",
            "steps": [
                struct_step(
                    "outlines", "Outlines: a state machine built ahead of time", "outlines",
                    "Predict the fresh schemas' TTFT against the other two engines: building the state machine walks the "
                    "whole vocabulary.",
                    "The fresh-schema TTFT line above all, then the ITL change at eight users.",
                    optional=True),
                struct_step(
                    "small", "A smaller, faster model with xgrammar", "xgrammar",
                    "Step 2 again with the {{model_small.name}} model: {{model_small.weights_gb}} GB of weights against the {{model.name}}'s {{model.weights_gb}}. "
                    "With the defaults its decode step is about 2.5 times shorter, but the grammar's "
                    "CPU work per token stays the same: predict what happens to the ITL change.",
                    "The ITL change line, against step 2's, then the fields right.",
                    optional=True, model="{{model_small}}"),
            ],
        },
    ],
    "predictions": [
        {"id": "json_free", "step": "xgr", "label": "Free answers that parse as JSON (of 20)", "metric": "file:structured.txt:result free c1: json (\\d+)/", "unit": "",
         "hint": "The {{model.name}} ({{model.params}} parameters), a clear instruction, temperature 0"},
        {"id": "itl_change", "step": "xgr", "label": "ITL change with the schema, one user (%)", "metric": "file:structured.txt:result change: itl1 ([-+][\\d.]+)%", "unit": "%",
         "hint": "A CPU mask per step against the GPU step (about 9 ms for the default model on an RTX 3070)"},
        {"id": "compile_ms", "step": "xgr", "label": "What a new schema adds to TTFT (ms)", "metric": "file:structured.txt:result change: .*compile ([-+][\\d.]+) ms", "unit": "ms",
         "hint": "Compiling a small schema, once"},
        {"id": "hot_free", "step": "xgr", "label": "Sampled free answers that match the schema (of 20)", "metric": "file:structured.txt:result free hot c1: .*schema (\\d+)/", "unit": "",
         "hint": "Temperature 1, no top-k or top-p: every token in the vocabulary can be picked"},
        {"id": "first_ms", "step": "xgr", "label": "The first structured request after start-up (ms)", "metric": "file:structured.txt:result change: .*first ([\\d.]+) ms", "unit": "ms",
         "hint": "The engine prepares itself for the model's vocabulary (about 151,000 tokens for Qwen3), once"},
    ],
    "values": {
        "jf": {"step": "xgr", "metric": "file:structured.txt:result free c1: json (\\d+)/"},
        "js": {"step": "xgr", "metric": "file:structured.txt:result schema c1: json (\\d+)/"},
        "sf": {"step": "xgr", "metric": "file:structured.txt:result free c1: .*schema (\\d+)/"},
        "ss": {"step": "xgr", "metric": "file:structured.txt:result schema c1: .*schema (\\d+)/"},
        "rf": {"step": "xgr", "metric": "file:structured.txt:result free c1: .*fields (\\d+)/"},
        "rs": {"step": "xgr", "metric": "file:structured.txt:result schema c1: .*fields (\\d+)/"},
        "itl1": {"step": "xgr", "metric": "file:structured.txt:result change: itl1 ([-+][\\d.]+)%"},
        "itl8": {"step": "xgr", "metric": "file:structured.txt:result change: .*itl\\d+ ([-+][\\d.]+)%, compile"},
        "cx": {"step": "xgr", "metric": "file:structured.txt:result change: .*compile ([-+][\\d.]+) ms"},
        "cg": {"step": "guid", "metric": "file:structured.txt:result change: .*compile ([-+][\\d.]+) ms"},
        "gi1": {"step": "guid", "metric": "file:structured.txt:result change: itl1 ([-+][\\d.]+)%"},
        "fh": {"step": "xgr", "metric": "file:structured.txt:result free hot c1: .*schema (\\d+)/"},
        "sh": {"step": "xgr", "metric": "file:structured.txt:result schema hot c1: .*schema (\\d+)/"},
        "rfh": {"step": "xgr", "metric": "file:structured.txt:result free hot c1: .*fields (\\d+)/"},
        "rsh": {"step": "xgr", "metric": "file:structured.txt:result schema hot c1: .*fields (\\d+)/"},
        "first": {"step": "xgr", "metric": "file:structured.txt:result change: .*first ([\\d.]+) ms"},
        "firstg": {"step": "guid", "metric": "file:structured.txt:result change: .*first ([\\d.]+) ms"},
        "firsto": {"step": "outlines", "metric": "file:structured.txt:result change: .*first ([\\d.]+) ms"},
        "co": {"step": "outlines", "metric": "file:structured.txt:result change: .*compile ([-+][\\d.]+) ms"},
        "sfs": {"step": "small", "metric": "file:structured.txt:result free c1: .*schema (\\d+)/"},
        "fhs": {"step": "small", "metric": "file:structured.txt:result free hot c1: .*schema (\\d+)/"},
        "shs": {"step": "small", "metric": "file:structured.txt:result schema hot c1: .*schema (\\d+)/"},
        "tf": {"step": "xgr", "metric": "file:structured.txt:result free c1: .*tokens (\\d+)"},
        "ts": {"step": "xgr", "metric": "file:structured.txt:result schema c1: .*tokens (\\d+)"},
    },
    "report": [
        {"type": "tiles", "title": "What the schema bought",
         "sub": "The same 20 messages, the same model and prompt; only response_format changed. One user, xgrammar.",
         "tiles": [
             {"label": "Match the schema, sampled", "value": "sh", "fmt": "0", "sub": "of 20 with the schema; {=fh:0} of 20 without, at temperature 1"},
             {"label": "Match the schema, greedy", "value": "ss", "fmt": "0", "sub": "of 20 with the schema; {=sf:0} of 20 without"},
             {"label": "Fields right", "value": "rs", "fmt": "0", "sub": "of 60 with the schema; {=rf:0} of 60 without: the facts are the model's"},
             {"label": "ITL per token", "value": "itl1", "fmt": "+%0.0", "sub": "against the free answers at one user; {=itl8:+0.0}% at {{users}} users"},
         ]},
        {"type": "compare", "title": "What the grammar cost",
         "sub": "Per token: ITL with the cached schema against the free answers. Per schema: a new schema's TTFT against the cached one's. Once per server: the first structured request's TTFT.",
         "rows": [keyed("xgr", "xgrammar, {{model.name}}", "change"), keyed("guid", "llguidance, {{model.name}}", "change"),
                  keyed("outlines", "Outlines, {{model.name}}", "change"), keyed("small", "xgrammar, {{model_small.name}}", "change")],
         "cols": [
             {"label": "ITL, 1 user", "metric": "file:structured.txt:result {key}: itl1 ([-+][\\d.]+)%", "fmt": "+%0.0"},
             {"label": "ITL, {{users}} users", "metric": "file:structured.txt:result {key}: .*itl\\d+ ([-+][\\d.]+)%, compile", "fmt": "+%0.0"},
             {"label": "New schema", "metric": "file:structured.txt:result {key}: .*compile ([-+][\\d.]+) ms", "unit": "ms", "fmt": "+0"},
             {"label": "First request", "metric": "file:structured.txt:result {key}: .*first ([\\d.]+) ms", "unit": "ms", "fmt": "#,0"},
         ],
         "bar": {"label": "ITL change at {{users}} users: what the masks cost a batch", "metric": "file:structured.txt:result {key}: .*itl\\d+ ([-+][\\d.]+)%, compile", "fmt": "+%0.0"}},
        {"type": "compare", "title": "Every kind of request, xgrammar",
         "sub": "p50 times. Parse, Match and Fields right are counts: of 20 answers (60 fields) at one user, and at {{users}} users of the next multiple of {{users}} (24 answers and 72 fields at 8), because the first messages are sent again to keep every user busy. Fields right: priority, refund and total quantity, three per answer.",
         "rows": [keyed("xgr", "Free, 1 user", "free c1"), keyed("xgr", "Schema, 1 user", "schema c1"), keyed("xgr", "Fresh schema, 1 user", "fresh c1"),
                  keyed("xgr", "Free, sampled, 1 user", "free hot c1"), keyed("xgr", "Schema, sampled, 1 user", "schema hot c1"),
                  keyed("xgr", "Free, {{users}} users", "free c{{users}}"), keyed("xgr", "Schema, {{users}} users", "schema c{{users}}"),
                  keyed("xgr", "Fresh schema, {{users}} users", "fresh c{{users}}")],
         "cols": [
             {"label": "Parse", "metric": "file:structured.txt:result {key}: json (\\d+)/", "fmt": "0"},
             {"label": "Match", "metric": "file:structured.txt:result {key}: .*schema (\\d+)/", "fmt": "0"},
             {"label": "Fields right", "metric": "file:structured.txt:result {key}: .*fields (\\d+)/", "fmt": "0"},
             {"label": "TTFT", "metric": "file:structured.txt:result {key}: .*ttft ([\\d.]+) ms", "unit": "ms", "fmt": "0"},
             {"label": "ITL", "metric": "file:structured.txt:result {key}: .*itl ([\\d.]+) ms", "unit": "ms", "fmt": "0.00"},
             {"label": "Tokens", "metric": "file:structured.txt:result {key}: .*tokens (\\d+)", "fmt": "0"},
         ],
         "bar": {"label": "TTFT p50 (ms): a new schema pays its compile", "metric": "file:structured.txt:result {key}: .*ttft ([\\d.]+) ms", "unit": "ms", "fmt": "0"}},
        {"type": "text", "title": "Valid isn't right",
         "text": "A grammar guarantees the shape of an answer that finishes: every field present, every enum value allowed, every number a number. It doesn't make the values true. Count the fields right with and without the schema: the facts come from the model either way. And an answer cut off by max_tokens is cut off mid-object, grammar or not."},
    ],
    "say": ("\"On my {=gpu}, {{model}} already wrote valid JSON greedily: {=sf:0} of 20 free answers matched the schema. "
            "Sampled at temperature 1, {=fh:0} of 20 did; with response_format json_schema, {=sh:0} of 20, because the grammar "
            "masks every token that would break it before sampling. It cost {=itl1:+0.0}% ITL at one user and {=itl8:+0.0}% at "
            "{{users}}, and a new schema {=cx:+0} ms of TTFT with xgrammar ({=cg:+0} ms with llguidance). The first structured "
            "request after start-up took {=first:#,0} ms with xgrammar and {=firstg:#,0} ms with llguidance, so I'd warm the "
            "engine up before traffic arrives. The facts were the model's either way: {=rs:0} of 60 fields right with the "
            "schema, {=rf:0} without.\""),
    "cannotConclude": [
        "How a bigger model behaves: a 70B model writes valid JSON far more often unprompted, so the grammar buys less, and its slower steps hide the mask's cost better.",
        "The cost of large or deeply nested schemas: these are five fields. Compile time and per-step work grow with the grammar, and some schema features (patterns, long enums) cost much more.",
        "Whether constraining changes accuracy on harder tasks: forcing the format can help or hurt the model's reasoning, and 20 easy messages can't measure that.",
    ],
}

write(lab)
