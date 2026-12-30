"""Writes content/labs/lab6.json: multi-GPU sizing on paper with AIConfigurator (published as AISimulate), CPU only."""
from common import *

AIC = "~/.venvs/aic/bin/aiconfigurator"


def default(isl, osl, system="{{system}}"):
    return (f"timeout 300 {AIC} cli default --model-path {{{{model}}}} --total-gpus {{{{gpus}}}} --system {system} --backend {{{{backend}}}} "
            f"--isl {isl} --osl {osl} --ttft {{{{ttft}}}} --tpot {{{{tpot}}}} --save-dir {{{{run_dir}}}} --no-color")


ANN = {
    "timeout": "Stop the command if it runs longer than the limit after it. AIConfigurator fetches the model's config.json from Hugging Face first, and WSL's connection there sometimes hangs without an error.",
    "300": "Five minutes: a sizing run normally takes well under one.",
    AIC: "AIConfigurator's command, from its own venv. The package is now called AISimulate; the old command name still works in this version and prints a deprecation warning.",
    "cli": "The classic command set: support, default, recommend, estimate…",
    "default": "Compare aggregated against disaggregated serving: search every split of the GPU budget into workers, TP sizes and batch sizes, keep the configurations that meet both SLOs, and rank them by tokens/s/gpu.",
    "support": "Check that the model, GPU and engine are in AIConfigurator's database, for aggregated and disaggregated serving.",
    "recommend": "The reverse question: the fewest GPUs that sustain a target load within the SLOs.",
    "--model-path {{model}}": "The model, as a Hugging Face id. AIConfigurator downloads only its config.json (layers, heads, sizes, quantisation), so it needs an internet connection but no weights.",
    "--total-gpus {{gpus}}": "The GPU budget to fill: one 8-GPU node.",
    "--system {{system}}": "The GPU type whose measured kernel timings to use.",
    "--system {{system_old}}": "The older GPU, for comparison.",
    "--backend {{backend}}": "Whose kernels and scheduler to model: TensorRT-LLM here, one of the engines NIMs use.",
    "--isl 4000": "4,000 tokens in: an agent's long context.",
    "--osl 500": "500 tokens out: short answers or tool calls.",
    "--isl 500": "500 tokens in: a chat turn.",
    "--osl 2000": "2,000 tokens out: long answers.",
    "--ttft {{ttft}}": "TTFT target in ms. Configurations that miss it are dropped.",
    "--tpot {{tpot}}": "ITL target in ms (time per output token): 16.67 ms is 60 tokens a second per user.",
    "--save-dir {{run_dir}}": "Write the results into this run's folder: per mode a Pareto CSV, the top configurations, ready-made Dynamo deployment files, and a Pareto plot.",
    "--no-color": "Plain text, no colour codes.",
    "--target-request-rate {{rate}}": "The load to sustain, in requests per second.",
}

RESULT_BUBBLES = [
    {"pattern": "Best Experiment Chosen: (\\w+) at ([\\d.]+) tokens/s/gpu \\((\\w+) ([\\d.]+)x better than (\\w+)\\)", "kind": "insight",
     "title": "{1} wins: {2} tokens/s per GPU", "text": "{4}× the best {5} configuration, at the same SLOs. Look at the two tables below it for the layouts."},
    {"pattern": "Per-User Throughput: ([\\d.]+) tokens/s/user", "kind": "info", "title": "{1} tokens/s per user", "text": "Inside the {{tpot}} ms target, which is 60 tokens a second."},
    {"pattern": "^agg Top Configurations", "kind": "info", "title": "Aggregated layouts", "text": "Each row: replicas × GPUs per replica, and 'parallel' tells the TP size. bs is the batch each replica runs at."},
    {"pattern": "^disagg Top Configurations", "kind": "info", "title": "Disaggregated layouts", "text": "(p) columns are the prefill workers, (d) the decode workers: how many of each, and their TP size, per replica."},
    {"pattern": "not a valid HuggingFace model path|timed out|Connection reset", "kind": "error", "title": "Couldn't fetch the model's config", "text": "AIConfigurator downloads config.json from Hugging Face. The network hiccuped: run the step again. If a run sits with no output, it stops itself after 5 minutes (exit code 124); run it again."},
]

AGG_PAR = "(?<!dis)agg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|[^\\n]*?(tp\\d+pp\\d+)"
AGG_REP = "(?<!dis)agg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|(?:[^|\\n]*\\|){8}\\s*(\\d+)\\s*\\|"
DIS_P = "disagg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|[^\\n]*?(tp\\d+pp\\d+)"
DIS_D = "disagg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|[^\\n]*?tp\\d+pp\\d+[^\\n]*?(tp\\d+pp\\d+)"
DIS_PW = "disagg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|(?:[^|\\n]*\\|){10}\\s*(\\d+)\\s*\\|"
DIS_DW = "disagg Top Configurations[\\s\\S]*?\\n\\|\\s+1\\s+\\|(?:[^|\\n]*\\|){14}\\s*(\\d+)\\s*\\|"

lab = {
    "id": "lab6",
    "number": 6,
    "status": "ready",
    "title": "Multi-GPU on paper: AIConfigurator",
    "tags": ["Free", "About 45 minutes", "CPU only"],
    "why": (
        "Sizing a deployment is a search: how many GPUs per model copy ([[tensor parallelism]]), how many copies ([[replica]]s), "
        "prefill and decode together or apart ([[disaggregated serving]]), and at what batch size, so that both [[SLO]]s hold and cost is lowest. "
        "[[AIConfigurator]], NVIDIA's sizing tool, does that search from kernel timings measured on each GPU type, and predicts TTFT, ITL and throughput "
        "for every candidate in seconds, on a CPU.\n\n"
        "Here you size a 32B FP8 model on one 8-GPU H200 node for two workloads, an agent's and a chat's, and see the winner change. "
        "Then you ask the reverse question: the fewest GPUs for a target load. Lab 8 uses the same tool for the TP2-versus-replicas question."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "aic_spec", "label": "AIConfigurator version", "default": "aisimulate==0.13.0", "help": "AIConfigurator is published as AISimulate since 0.13. Pinned: version 0.14 is due to drop the aiconfigurator cli commands this lab uses."},
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-32B-FP8", "help": "A 32B dense model in FP8, about 32 GB of weights: it fits on one H200 (141 GB), so the question is how best to use eight."},
        {"id": "system", "label": "GPU system", "default": "h200_sxm", "help": "H200 SXM: 141 GB of HBM3e at 4.8 TB/s, NVLink between the eight GPUs of a node."},
        {"id": "system_old", "label": "Older GPU (step 5)", "default": "h100_sxm", "help": "H100 SXM: 80 GB at 3.35 TB/s."},
        {"id": "backend", "label": "Engine", "default": "trtllm", "help": "TensorRT-LLM. vllm and sglang are also modelled."},
        {"id": "gpus", "label": "GPU budget", "default": "8", "help": "One node."},
        {"id": "ttft", "label": "TTFT target (ms)", "default": "600"},
        {"id": "tpot", "label": "ITL target (ms)", "default": "16.67", "help": "Time per output token: 16.67 ms is 60 tokens a second per user."},
        {"id": "rate", "label": "Target load (req/s, step 6)", "default": "20"},
    ],
    "sections": [
        {
            "title": "Install and check",
            "intro": "AIConfigurator goes into its own [[venv]]. It needs no GPU: it reads measured kernel timings from a database shipped with the package.",
            "steps": [
                {
                    "id": "install",
                    "title": "Install AIConfigurator",
                    "kind": "setup",
                    "explain": "A few hundred MB: the tool plus its performance database (timings of GEMMs, attention, communication, measured per GPU type and engine version).",
                    "watch": "uv installing, then the version.",
                    "command": ("uv venv ~/.venvs/aic --python 3.12 --managed-python --allow-existing\n"
                                "uv pip install --python ~/.venvs/aic/bin/python \"{{aic_spec}}\"\n"
                                f"{AIC} version"),
                    "annotations": {**ANN,
                        "~/.venvs/aic": "AIConfigurator's own venv.",
                        "--managed-python": "uv's own Python 3.12, as for the other tools.",
                        "--allow-existing": "Rerunning keeps the venv.",
                        "--python ~/.venvs/aic/bin/python": "Install into that venv, using its Python.",
                        "\"{{aic_spec}}\"": "The pinned version from the parameters.",
                        "version": "Print the version.",
                    },
                    "bubbles": [{"pattern": "aiconfigurator (\\d+\\.\\d+\\.\\d+)", "kind": "success", "title": "AIConfigurator {1}", "text": "Ready."}],
                },
                {
                    "id": "support",
                    "title": "Is the model covered on this GPU?",
                    "kind": "local",
                    "explain": "AIConfigurator models architectures, not specific checkpoints: it reads the model's config (64 layers, 8 KV heads, FP8 weights…) and checks that the database has timings for those operations on this GPU and engine.",
                    "watch": "YES or NO for aggregated and disaggregated, and the version it checks. The sizing runs print the perf-DB version they simulate, which can differ.",
                    "command": f"timeout 300 {AIC} cli support --model-path {{{{model}}}} --system {{{{system}}}} --backend {{{{backend}}}}",
                    "annotations": ANN,
                    "bubbles": [
                        {"pattern": "is a deprecated compatibility command shipped by AISimulate ([\\d.]+)", "kind": "info", "title": "Deprecation warning: expected", "text": "The tool was renamed AISimulate in {1}; these classic commands still work and are due to go in 0.14. That's why the version is pinned."},
                        {"pattern": "Quant inference result: quant_algo=(\\w+)", "kind": "info", "title": "Weights: {1}", "text": "Read from the checkpoint's config: FP8 with per-block scales. The GEMM timings used are FP8 ones."},
                        {"pattern": "Loaded model config for ([^:]+): architecture=(\\w+), layers=(\\d+), n=(\\d+), n_kv=(\\d+)", "kind": "info", "title": "{2}: {3} layers, {5} KV heads", "text": "What AIConfigurator models: {4} attention heads, {5} of them for keys and values."},
                        {"pattern": "Aggregated Support:\\s+YES", "kind": "success", "title": "Aggregated: covered", "text": "Prefill and decode on the same GPUs."},
                        {"pattern": "Disaggregated Support:\\s+YES", "kind": "success", "title": "Disaggregated: covered", "text": "Separate prefill and decode workers."},
                        {"pattern": "Support:\\s+NO", "kind": "error", "title": "Not covered", "text": "Try another backend or GPU system."},
                        RESULT_BUBBLES[4],
                    ],
                },
            ],
        },
        {
            "title": "Two workloads, one node",
            "intro": "The same model, GPUs and SLOs; only the traffic differs. Long prompts with short answers make [[prefill]] heavy: in an [[aggregated serving]] setup, each big prefill shares the GPU's steps with everyone else's decoding and stretches their ITL. Short prompts with long answers are almost all [[decode]].",
            "steps": [
                {
                    "id": "agent",
                    "title": "Agent traffic: 4,000 in, 500 out",
                    "kind": "local",
                    "explain": "Predict the winner before you run: aggregated or disaggregated? And which TP size per worker, for a 32 GB model on GPUs with 141 GB each?",
                    "watch": "'Best Experiment Chosen', then the two tables. Rank 1 of each is the best layout of that kind.",
                    "after": "Read the winner's row: how many prefill workers and decode workers, and the TP size of each. The [[Pareto frontier]] in the report shows the whole trade-off, not just the winner.",
                    "command": default(4000, 500),
                    "annotations": ANN,
                    "bubbles": RESULT_BUBBLES,
                },
                {
                    "id": "chat",
                    "title": "Chat traffic: 500 in, 2,000 out",
                    "kind": "local",
                    "explain": "The same question for chat. Predict: does the winner change?",
                    "watch": "The winner and its margin against step 3's.",
                    "after": "With little prefill to isolate, disaggregation's benefit shrinks, while it still pays for moving every request's KV cache between workers, so with these versions and settings plain replicas come out ahead. Check that your own result above says the same.",
                    "command": default(500, 2000),
                    "annotations": ANN,
                    "bubbles": RESULT_BUBBLES,
                },
                {
                    "id": "older",
                    "title": "The agent workload on H100s",
                    "kind": "local",
                    "explain": "Step 3 on the previous generation. Predict tokens/s per GPU against the H200's: the H100 has 70% of the bandwidth and 57% of the memory.",
                    "watch": "tokens/s/gpu against step 3's.",
                    "after": "Compare the ratio with the bandwidth ratio, 4.8 ÷ 3.35 = 1.43×. The H100 and H200 share the same chip and the same compute, and prefill is compute-bound, so on prefill-heavy agent traffic the gap is smaller than bandwidth alone suggests.",
                    "command": default(4000, 500, "{{system_old}}"),
                    "annotations": ANN,
                    "bubbles": RESULT_BUBBLES,
                },
            ],
        },
        {
            "title": "The reverse question: how many GPUs?",
            "intro": "Customers ask it this way round: we expect this much traffic, what do we need?",
            "steps": [
                {
                    "id": "recommend",
                    "title": "Fewest GPUs for 20 requests a second",
                    "kind": "local",
                    "explain": "Same model, the agent workload and the same SLOs, now with a target load instead of a budget. AIConfigurator scales the best layouts out until they sustain {{rate}} requests a second.",
                    "watch": "'agg GPUs needed' and 'disagg GPUs needed'.",
                    "after": "This is the number you'd put in a proposal, with its assumptions: traffic shape, SLOs, engine version. Then you benchmark the top candidate before anyone buys anything.",
                    "command": f"timeout 300 {AIC} cli recommend --model-path {{{{model}}}} --system {{{{system}}}} --backend {{{{backend}}}} --isl 4000 --osl 500 --ttft {{{{ttft}}}} --tpot {{{{tpot}}}} --target-request-rate {{{{rate}}}} --no-color",
                    "annotations": ANN,
                    "bubbles": [
                        {"pattern": "(?<!dis)agg GPUs needed: (\\d+) \\(replicas: (\\d+)\\)", "kind": "insight", "title": "Aggregated: {1} GPUs", "text": "{2} replicas."},
                        {"pattern": "disagg GPUs needed: (\\d+) \\(replicas: (\\d+)\\)", "kind": "insight", "title": "Disaggregated: {1} GPUs", "text": "{2} replicas of the prefill-plus-decode unit."},
                        {"pattern": "Best Experiment Chosen: (\\w+)$", "kind": "success", "title": "{1} needs fewer GPUs", "text": "For this traffic and these SLOs."},
                        RESULT_BUBBLES[4],
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "win_agent", "step": "agent", "label": "Agent traffic: how much better is the winner (×)", "metric": "out:Best Experiment Chosen: \\w+ at [\\d.]+ tokens/s/gpu \\(\\w+ ([\\d.]+)x", "unit": "×",
         "hint": "and which one wins: agg or disagg?"},
        {"id": "win_chat", "step": "chat", "label": "Chat traffic: how much better is the winner (×)", "metric": "out:Best Experiment Chosen: \\w+ at [\\d.]+ tokens/s/gpu \\(\\w+ ([\\d.]+)x", "unit": "×",
         "hint": "does the winner change?"},
        {"id": "gpu_older", "step": "older", "label": "H100: best tokens/s per GPU", "metric": "out:Best Experiment Chosen: \\w+ at ([\\d.]+) tokens/s/gpu", "unit": "tok/s",
         "hint": "H200's × 0.7 if it were all bandwidth"},
        {"id": "rec_gpus", "step": "recommend", "label": "Fewest GPUs for the target load", "metric": "out:disagg GPUs needed: (\\d+)", "unit": "GPUs",
         "hint": "disaggregated"},
    ],
    "values": {
        "a_win": {"step": "agent", "text": "out:Best Experiment Chosen: (\\w+)"},
        "a_x": {"step": "agent", "metric": "out:Best Experiment Chosen: \\w+ at [\\d.]+ tokens/s/gpu \\(\\w+ ([\\d.]+)x"},
        "a_tps": {"step": "agent", "metric": "out:Best Experiment Chosen: \\w+ at ([\\d.]+) tokens/s/gpu"},
        "a_dp": {"step": "agent", "text": "out:" + DIS_P},
        "a_dd": {"step": "agent", "text": "out:" + DIS_D},
        "a_pw": {"step": "agent", "metric": "out:" + DIS_PW},
        "a_dw": {"step": "agent", "metric": "out:" + DIS_DW},
        "c_win": {"step": "chat", "text": "out:Best Experiment Chosen: (\\w+)"},
        "c_x": {"step": "chat", "metric": "out:Best Experiment Chosen: \\w+ at [\\d.]+ tokens/s/gpu \\(\\w+ ([\\d.]+)x"},
        "c_par": {"step": "chat", "text": "out:" + AGG_PAR},
        "c_rep": {"step": "chat", "metric": "out:" + AGG_REP},
        "o_tps": {"step": "older", "metric": "out:Best Experiment Chosen: \\w+ at ([\\d.]+) tokens/s/gpu"},
        "gen": {"op": "ratio", "a": "a_tps", "b": "o_tps"},
        "r_agg": {"step": "recommend", "metric": "out:(?<!dis)agg GPUs needed: (\\d+)"},
        "r_dis": {"step": "recommend", "metric": "out:disagg GPUs needed: (\\d+)"},
        "rate": {"param": "rate"},
    },
    "report": [
        {"type": "tiles", "title": "The answers",
         "sub": "All predicted by AIConfigurator from measured kernel timings; nothing ran on a GPU.",
         "tiles": [
             {"label": "Agent traffic", "value": "a_win", "sub": "{=a_x:0.00}× the other mode, {=a_tps:#,0} tokens/s per GPU"},
             {"label": "Chat traffic", "value": "c_win", "sub": "{=c_x:0.00}× the other mode; best layout {=c_rep:0} × {=c_par}"},
             {"label": "H200 over H100, per GPU", "value": "gen", "fmt": "x0.00", "sub": "agent traffic: {=a_tps:#,0} against {=o_tps:#,0} tokens/s per GPU"},
             {"label": "GPUs for {=rate:0} req/s", "value": "r_dis", "fmt": "0", "sub": "disaggregated; aggregated needs {=r_agg:0}"},
         ]},
        {"type": "compare", "title": "The three sizing runs",
         "sub": "Rank 1 of each run. 'Disagg layout': prefill workers × their TP, then decode workers × their TP, per replica.",
         "rows": [{"label": "Agent, H200", "step": "agent"}, {"label": "Chat, H200", "step": "chat"}, {"label": "Agent, H100", "step": "older"}],
         "cols": [
             {"label": "Winner", "text": "out:Best Experiment Chosen: (\\w+)"},
             {"label": "Margin", "metric": "out:Best Experiment Chosen: \\w+ at [\\d.]+ tokens/s/gpu \\(\\w+ ([\\d.]+)x", "fmt": "x0.00"},
             {"label": "tokens/s/gpu", "metric": "out:Best Experiment Chosen: \\w+ at ([\\d.]+) tokens/s/gpu", "fmt": "#,0"},
             {"label": "TTFT", "metric": "out:- TTFT: ([\\d.]+)ms", "unit": "ms", "fmt": "#,0"},
             {"label": "ITL", "metric": "out:- TPOT: ([\\d.]+)ms", "unit": "ms", "fmt": "0.0"},
             {"label": "Best agg", "text": "out:" + AGG_PAR},
             {"label": "Disagg prefill", "text": "out:" + DIS_P},
             {"label": "Disagg decode", "text": "out:" + DIS_D},
         ],
         "bar": {"label": "Best tokens/s per GPU at the SLOs", "metric": "out:Best Experiment Chosen: \\w+ at ([\\d.]+) tokens/s/gpu", "fmt": "#,0"}},
        {"type": "csv", "title": "The trade-off, agent traffic", "text": "Agent traffic on H200: cost against speed",
         "sub": "Each point is a configuration on the Pareto frontier: up is cheaper per token, right is faster per user. Your ITL target is 60 tokens/s per user.",
         "series": [{"label": "aggregated", "step": "agent", "file": "**/agg/pareto.csv"}, {"label": "disaggregated", "step": "agent", "file": "**/disagg/pareto.csv"}],
         "x": "tokens/s/user", "y": "tokens/s/gpu", "xTitle": "tokens/s per user", "yTitle": "tokens/s per GPU"},
        {"type": "csv", "title": "The trade-off, chat traffic", "text": "Chat traffic on H200: cost against speed",
         "sub": "The same picture for chat: the aggregated curve now lies above.",
         "series": [{"label": "aggregated", "step": "chat", "file": "**/agg/pareto.csv"}, {"label": "disaggregated", "step": "chat", "file": "**/disagg/pareto.csv"}],
         "x": "tokens/s/user", "y": "tokens/s/gpu", "xTitle": "tokens/s per user", "yTitle": "tokens/s per GPU"},
    ],
    "say": ("\"Before buying or renting GPUs I'd run AIConfigurator with the customer's real input and output lengths and SLOs. "
            "For a 32B FP8 model on an 8-GPU H200 node, agent traffic, 4,000 tokens in and 500 out, came out {=a_win}, {=a_x:0.00}× better per GPU, "
            "prefill on {=a_pw:0} × {=a_dp} workers and decode on {=a_dw:0} × {=a_dd}; chat traffic came out {=c_win}, {=c_rep:0} replicas at {=c_par}. "
            "For {=rate:0} requests a second it needs {=r_dis:0} GPUs disaggregated against {=r_agg:0} aggregated. "
            "Then I'd benchmark the top candidate, because a model is only a starting point.\""),
    "cannotConclude": [
        "That the predictions hold to the percent: they come from kernel timings on one engine version. Benchmark the top two candidates before committing.",
        "Anything about your RTX 3070: AIConfigurator has data-centre GPUs only (H100, H200, B200, GB200, A100, L40S, L4, A30).",
        "Real traffic: fixed input and output lengths, no prefix reuse and no bursts. Real agents share prefixes (Labs 3 and 7), which changes the prefill load.",
    ],
}

write(lab)
