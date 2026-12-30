"""Writes content/labs/lab7.json: Dynamo's mocker (simulated workers) behind the real frontend, round-robin versus KV-aware routing."""
from common import *

M = "{{model}}"
TRAP_MK = "'kill $MK 2>/dev/null; wait $MK 2>/dev/null || true'"
AWK_OVERLAP = ("'{ s += $2; n++ } END { if (n) printf \"cached on the chosen worker: %.0f blocks per request on average (%.0f tokens)\\n\", s / n, s / n * 64 }'")


def cluster(mode, blocks):
    return (
        "export HF_HUB_OFFLINE=1 HF_HUB_DISABLE_TELEMETRY=1 DYN_RESPONSE_PLANE=tcp\n"
        "rm -rf /tmp/dynamo_store_kv\n"
        f"~/.venvs/dynamo/bin/python -m dynamo.mocker --model-path {M} --discovery-backend file --num-workers {{{{workers}}}} --num-gpu-blocks-override {blocks} > {{{{run_dir}}}}/workers.log 2>&1 & MK=$!\n"
        "trap " + TRAP_MK + " EXIT\n"
        f"~/.venvs/dynamo/bin/python -m dynamo.frontend --http-port {{{{port}}}} --discovery-backend file --router-mode {mode} 2>&1 | tee {{{{run_dir}}}}/frontend.log | grep --line-buffered -v 'route request completed'"
    )


CLUSTER_ANN = {
    "HF_HUB_OFFLINE=1": "Don't contact Hugging Face: the mocker only needs the model's tokenizer, which Lab 2 downloaded.",
    "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry.",
    "DYN_RESPONSE_PLANE=tcp": "Dynamo's default way of streaming answers back to the frontend changes in version 2; this keeps today's (TCP) and silences the warning.",
    "rm": "Remove files.",
    "-rf /tmp/dynamo_store_kv": "Clear the file-based discovery folder, so the frontend doesn't find workers left behind by an earlier run.",
    "~/.venvs/dynamo/bin/python": "Dynamo's own venv.",
    "-m dynamo.mocker": "Dynamo's mock engine: no model weights and no GPU, but a real KV cache block table, real prefix matching, and simulated prefill and decode times. To the frontend it looks like a vLLM worker.",
    "-m dynamo.frontend": "Dynamo's real OpenAI-compatible frontend with its router: the same component that sits in front of a GPU fleet.",
    "--model-path {{model}}": "Which model to pretend to be. Only its tokenizer and config are read, so token counts and block hashes are real.",
    "--discovery-backend file": "How frontend and workers find each other: through files in /tmp. In a cluster this is etcd or Kubernetes; for one PC, a folder is enough.",
    "--num-workers {{workers}}": "Simulated workers in one process, like {{workers}} GPUs each running its own engine.",
    "--num-gpu-blocks-override {{blocks}}": "KV cache per worker, in blocks of 64 tokens: {{blocks}} × 64 tokens. Small on purpose, so a worker holds only a few prefixes.",
    "--num-gpu-blocks-override {{blocks_big}}": "KV cache per worker, in blocks of 64 tokens: {{blocks_big}} × 64 tokens, enough for every prefix on every worker.",
    "{{run_dir}}/workers.log": "The workers' log, saved with the run.",
    "2>&1": "Send error messages to the same place as normal output.",
    "&": "Run the workers in the background, so the next line can start the frontend.",
    "MK=$!": "$! is the process id of the workers just started; keep it to stop them at the end.",
    "trap": "When the step ends, however it ends, run the command in quotes.",
    TRAP_MK: "Stop the workers and wait until they've exited.",
    "EXIT": "Run the trap when the script exits, including when you press Stop.",
    "--http-port {{port}}": "Where the frontend listens: AIPerf sends its requests here.",
    "--router-mode round-robin": "Send each request to the next worker in turn, ignoring what's in their caches: what a plain load balancer does.",
    "--router-mode kv": "KV-aware routing: for each request, the router computes the hashes of its prompt's blocks, checks which worker already has the most of them cached (the workers publish what they store and evict), weighs that against how busy each worker is, and picks the cheapest.",
    "{{run_dir}}/frontend.log": "The frontend's full log, saved with the run. The benchmark step reads the routing decisions from it.",
    "--line-buffered": "Pass each line on as soon as it arrives, so you see it live.",
    "-v": "grep -v: keep the lines that don't match.",
    "'route request completed'": "The router logs one line per request. They go to frontend.log, but not to the screen, where they'd bury everything else.",
}

BENCH7 = (
    "LOG=$(ls -t {{run_dir}}/../../cluster-*/*/frontend.log | head -1)\n"
    "N0=$(awk 'END { print NR }' $LOG)\n"
    + bench(M, "--prefix-prompt-length {{prefix}} --num-prefix-prompts {{pool}} --isl {{new}} --osl {{osl}} --extra-inputs ignore_eos:true "
             "--concurrency {{users}} --request-count {{requests}} --warmup-request-count 16", gpu=False) + "\n"
    "awk -v n=$N0 'NR > n' $LOG | sed 's/\\x1b\\[[0-9;]*m//g' | grep 'route request completed' > {{run_dir}}/routes.log || true\n"
    "echo \"requests per worker:\"\n"
    "grep -o 'worker_id=[0-9]*' {{run_dir}}/routes.log | sort | uniq -c || true\n"
    "grep -o 'overlap_blocks=[0-9]*' {{run_dir}}/routes.log | awk -F '=' " + AWK_OVERLAP + " | tee {{run_dir}}/routing.txt || true"
)
BENCH7_ANN = {**{k: v for k, v in BENCH_ANN.items() if k != "--gpu-telemetry pynvml"}, "--no-gpu-telemetry": NO_GPU_ANN,
    "--url http://127.0.0.1:{{port}}": "Dynamo's frontend, which routes each request to one of the simulated workers.",
    "--prefix-prompt-length {{prefix}}": "Each prompt starts with a long shared prefix: an agent's system prompt and tools.",
    "--num-prefix-prompts {{pool}}": "{{pool}} different prefixes, like {{pool}} different agents; each request picks one at random.",
    "--isl {{new}}": "New tokens after the prefix, different for every request.",
    "--osl {{osl}}": "A short answer: this lab is about TTFT.",
    "--concurrency {{users}}": "Requests in flight at once, across all workers.",
    "--request-count {{requests}}": "Requests measured.",
    "--warmup-request-count 16": "Unmeasured requests first, so caches start filled the way they would in steady state.",
    "LOG=$(ls": "Find the newest frontend log: the cluster step that's running now.",
    "-t {{run_dir}}/../../cluster-*/*/frontend.log": "ls -t lists newest first. The path goes up from this run's folder to the lab's, then into the cluster steps' runs.",
    "N0=$(awk": "Count the log's lines before the benchmark starts, so the analysis below reads only this run's requests (its 16 warm-up requests included), not earlier runs against the same cluster.",
    "'END { print NR }'": "At the end of the file, print the number of lines read.",
    "$LOG)": "The frontend log found above.",
    "-v": "awk -v: set a variable before its program runs.",
    "n=$N0": "n: the line count from before the benchmark.",
    "'NR > n'": "Print only the lines after it: what the frontend logged since the benchmark began.",
    "-1)": "head -1: keep only the first, newest file.",
    "\"requests per worker:\"": "A heading for the counts below.",
    "-o 'worker_id=[0-9]*'": "grep -o prints only the matching part: which worker each request went to.",
    "$LOG": "The frontend log found above.",
    "sed": "The stream editor, here to clean the log.",
    "'s/\\x1b\\[[0-9;]*m//g'": "Delete the colour codes the frontend writes into its log even when it goes to a file. Between a name and its = they would stop grep from matching.",
    "|": "Pipe into the next command.",
    "grep": "Keep only the lines that match.",
    "'route request completed'": "The router's one line per request, with the worker it chose and how many of the prompt's blocks were already cached there. Other lines also mention workers, and would count requests several times.",
    ">": "Write the result to a file.",
    "{{run_dir}}/routes.log": "One clean line per routed request, saved with this run; the two greps below read it.",
    "sort": "Sort the worker ids, so uniq can count them.",
    "uniq": "uniq -c: count each distinct line, i.e. requests per worker.",
    "-c": "Count.",
    "||": "Continue even if grep found nothing.",
    "true": "A command that always succeeds.",
    "-o 'overlap_blocks=[0-9]*'": "The KV router logs how many of each prompt's blocks were already cached on the worker it chose. Round-robin doesn't look, so it logs nothing.",
    "-F '='": "awk -F '=': split each line at the =, so $2 is the number.",
    AWK_OVERLAP: "Average the cached blocks per request, and convert to tokens (64 per block).",
    "{{run_dir}}/routing.txt": "Save the line with the run; the report reads it.",
}

lab = {
    "id": "lab7",
    "number": 7,
    "status": "ready",
    "title": "Multi-GPU in simulation: Dynamo mocker, KV-aware routing",
    "tags": ["Free", "About 1 hour", "CPU only, in WSL"],
    "why": (
        "Lab 3 showed the limit of [[prefix caching]] on one server: it helps only while the prefixes in use fit in the cache. "
        "With several replicas the question becomes where each request goes. A plain load balancer ([[round-robin]]) spreads every "
        "prefix over every replica, so each one caches everything, evicts constantly and prefills the same prompts again and again. "
        "[[KV-aware routing]] sends each request to the replica that already holds its prefix.\n\n"
        "[[Dynamo]] ships a mocker: a fake engine with a real KV block table and simulated timings, behind Dynamo's real frontend and router. "
        "Four simulated GPUs run on your CPU, so you can measure what routing alone changes, with nothing else different."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model (tokenizer only)", "default": "Qwen/Qwen3-0.6B", "help": "The mocker reads only the tokenizer and config, so token counts and block hashes are real. Lab 2 downloaded it."},
        {"id": "dynamo_spec", "label": "Dynamo version", "default": "ai-dynamo==1.8.0", "help": "Pinned to the version this lab was tested with; its flags change between releases."},
        {"id": "port", "label": "Frontend port", "default": "8001", "help": "Not 8000, so it can't collide with a vLLM server left running from Labs 2 to 5 or 10 to 12."},
        {"id": "workers", "label": "Simulated workers", "default": "4", "help": "Like four GPUs, each with its own engine and KV cache."},
        {"id": "blocks", "label": "KV blocks per worker", "default": "256", "help": "256 × 64 tokens = 16,384 tokens per worker: room for about three 4,000-token prefixes plus the requests in flight."},
        {"id": "blocks_big", "label": "KV blocks per worker, steps 6 and 8", "default": "4096", "help": "4,096 × 64 = 262,144 tokens: every prefix fits on every worker."},
        {"id": "prefix", "label": "Shared prefix (tokens)", "default": "4000", "help": "Each agent's long, repeated system prompt."},
        {"id": "pool", "label": "Different prefixes", "default": "8", "help": "Eight agents: 8 × 4,000 = 32,000 tokens of prefixes, twice what one worker can hold, half of what four can hold together."},
        {"id": "new", "label": "New tokens per request", "default": "200", "help": "What changes from call to call."},
        {"id": "osl", "label": "Output tokens", "default": "100", "help": "Short answers, so TTFT dominates."},
        {"id": "users", "label": "Users at once", "default": "16", "help": "Requests in flight across the cluster: four per worker."},
        {"id": "requests", "label": "Requests per run", "default": "200", "help": "Enough for every prefix to come up many times."},
    ],
    "sections": [
        {
            "title": "Install Dynamo",
            "intro": "Dynamo goes into its own [[venv]], like vLLM in Lab 2. No GPU is involved anywhere in this lab: the workers are simulated, so you can run it while a vLLM server holds your GPU.",
            "steps": [
                {
                    "id": "dynamo",
                    "title": "Install Dynamo in its own venv",
                    "kind": "setup",
                    "explain": "About 1.7 GB: Dynamo's Rust runtime comes as a Python wheel, with the frontend, router and mocker inside. The last lines check the tokenizer is in your cache (the mocker runs offline) and print the mocker's version.",
                    "watch": "uv installing the packages, then the version.",
                    "command": (
                        "uv venv ~/.venvs/dynamo --python 3.12 --managed-python --allow-existing\n"
                        "uv pip install --python ~/.venvs/dynamo/bin/python \"{{dynamo_spec}}\"\n"
                        "export HF_HUB_DISABLE_TELEMETRY=1\n"
                        "HF_HUB_OFFLINE=1 ~/.venvs/dynamo/bin/hf download {{model}} --quiet 2>/dev/null || ~/.venvs/dynamo/bin/hf download {{model}} --quiet\n"
                        "~/.venvs/dynamo/bin/python -m dynamo.mocker --version"
                    ),
                    "annotations": {
                        "~/.venvs/dynamo": "Dynamo's own venv, next to Lab 2's ~/.venvs/vllm.",
                        "--managed-python": "uv's own build of Python 3.12, as for vLLM.",
                        "--allow-existing": "Rerunning the step keeps the venv.",
                        "~/.venvs/dynamo/bin/python": "The venv's Python.",
                        "\"{{dynamo_spec}}\"": "The Dynamo version from the parameters.",
                        "HF_HUB_DISABLE_TELEMETRY=1": "Hugging Face's client sends no telemetry.",
                        "~/.venvs/dynamo/bin/hf": "Hugging Face's CLI, installed with Dynamo.",
                        "download": "Make sure every file of the model's repo is in the cache. Already there from Lab 2? It only checks.",
                        "--quiet": "Print only the folder.",
                        "-m dynamo.mocker": "Run the mocker module…",
                        "--version": "…and only print its version.",
                    },
                    "bubbles": [
                        {"pattern": "Installed (\\d+) packages in (\\S+)", "kind": "success", "title": "{1} packages in {2}", "text": "Dynamo's runtime, frontend, router and mocker."},
                        {"pattern": "Dynamo Mocker (\\d+\\.\\d+\\.\\d+)", "kind": "success", "title": "Mocker {1}", "text": "Ready for step 2."},
                    ],
                },
            ],
        },
        {
            "title": "Round-robin: a plain load balancer",
            "intro": "Four simulated workers, each with room for about three of the eight prefixes. Round-robin hands requests out in turn, so every worker sees all eight prefixes, can't keep them all, and keeps evicting the ones it will need next.",
            "steps": [
                {
                    "id": "cluster-rr",
                    "title": "Start four workers and a round-robin frontend",
                    "kind": "service",
                    "group": "cluster",
                    "readyPattern": "Activating router",
                    "explain": "Two programs: the workers in the background, the frontend in front. The frontend finds the workers through the discovery folder and starts routing once it sees the model. Each worker's KV cache is {{blocks}} blocks of 64 tokens. Predict how many {{prefix}}-token prefixes fit on one worker.",
                    "watch": "'Creating mocker worker 1/4' to '4/4' in workers.log (not shown here), then the frontend's 'HTTP server listening' and 'Activating router'.",
                    "after": "Leave it running for step 3.",
                    "command": cluster("round-robin", "{{blocks}}"),
                    "annotations": CLUSTER_ANN,
                    "bubbles": [
                        {"pattern": "HTTP server listening address=([\\d.:]+)", "kind": "info", "title": "Frontend on {1}", "text": "OpenAI-compatible API; it has no model until workers register."},
                        {"pattern": "Activating router model_name=\"([^\"]+)\"", "kind": "success", "title": "Routing {1}", "text": "The frontend found the workers and is ready."},
                        {"pattern": "Address already in use", "kind": "error", "title": "Port taken", "text": "Something else listens on this port: another cluster step, or a server from another lab. Stop it, then start again."},
                    ],
                },
                {
                    "id": "bench-rr",
                    "title": "Agents through round-robin",
                    "kind": "local",
                    "target": "cluster-rr",
                    "where": "mock",
                    "aiperf": True,
                    "explain": "{{users}} requests in flight, each starting with one of {{pool}} prefixes. Predict mean TTFT: when a worker has the prefix cached it prefills only {{new}} tokens; when it doesn't, all {{prefix}} + {{new}}.",
                    "watch": "TTFT avg and p95 in the table, then the request counts: almost equal per worker, because round-robin doesn't look at anything else.",
                    "after": "The timings are simulated, so compare them with step 5's, not with real GPUs.",
                    "command": BENCH7,
                    "annotations": BENCH7_ANN,
                    "bubbles": [
                        {"pattern": "^\\s+(\\d+) worker_id=", "kind": "info", "once": False, "title": "{1} requests to one worker", "text": "Round-robin spreads requests evenly, whatever their prefix."},
                    ],
                },
            ],
        },
        {
            "title": "KV-aware routing",
            "intro": "The same workers, the same requests; only the router changes. **Stop step 2 first.** The KV router learns where each block is cached from the workers' events, so it can keep each agent's requests on the worker that already holds its prefix, while still spreading load.",
            "steps": [
                {
                    "id": "cluster-kv",
                    "title": "Start four workers and a KV-aware frontend",
                    "kind": "service",
                    "group": "cluster",
                    "readyPattern": "Activating router",
                    "explain": "Step 2's command with one flag changed: [[--router-mode]] kv. The workers restart too, so both runs start with empty caches.",
                    "watch": "The same start-up, plus the router connecting to each worker's KV events ('kv-events').",
                    "after": "Leave it running for step 5.",
                    "command": cluster("kv", "{{blocks}}"),
                    "annotations": CLUSTER_ANN,
                    "bubbles": [
                        {"pattern": "HTTP server listening address=([\\d.:]+)", "kind": "info", "title": "Frontend on {1}", "text": "Waiting for workers."},
                        {"pattern": "topic=\"kv-events\"", "kind": "insight", "title": "Listening to a worker's KV events", "text": "Each worker announces every block it stores or evicts. That's how the router knows what's cached where, without asking."},
                        {"pattern": "Activating router model_name=\"([^\"]+)\"", "kind": "success", "title": "KV routing for {1}", "text": "Ready."},
                    ],
                },
                {
                    "id": "bench-kv",
                    "title": "The same agents through the KV router",
                    "kind": "local",
                    "target": "cluster-kv",
                    "where": "mock",
                    "aiperf": True,
                    "explain": "Exactly step 3's command. Now the router logs, for every request, how many of its blocks were already on the chosen worker. A {{prefix}}-token prefix is about 62 blocks of 64 tokens.",
                    "watch": "TTFT avg and p95 against step 3's, then the cached blocks per request: close to the whole prefix means requests followed their prefix.",
                    "after": "Same hardware, same model, same requests: the router alone changed TTFT. The request counts are a little uneven now, because the router trades a bit of load balance for cache hits.",
                    "command": BENCH7,
                    "annotations": BENCH7_ANN,
                    "bubbles": [
                        {"pattern": "cached on the chosen worker: (\\d+) blocks per request on average \\((\\d+) tokens\\)", "kind": "insight", "title": "{1} blocks already cached per request",
                         "text": "About {2} prompt tokens per request didn't need prefill, because the router picked the worker that had them."},
                        {"pattern": "^\\s+(\\d+) worker_id=", "kind": "info", "once": False, "title": "{1} requests to one worker", "text": "Less even than round-robin: cache hits outweigh perfect balance."},
                    ],
                },
            ],
        },
        {
            "title": "Optional: when every cache is big",
            "intro": "Does round-robin catch up when caches are large enough to hold every prefix everywhere? Compare it with KV routing on the same big caches. **Stop step 4 first, and step 6 before step 8.** The mocker decodes faster when its cache is mostly empty (at the same light load: 5.9 ms per token with 4,096 blocks against 8.9 ms with 256), so compare these two runs with each other, not with steps 3 and 5.",
            "steps": [
                {
                    "id": "cluster-rr-big",
                    "title": "Round-robin with big caches",
                    "kind": "service",
                    "group": "cluster",
                    "optional": True,
                    "readyPattern": "Activating router",
                    "explain": "Step 2 with {{blocks_big}} blocks per worker: every prefix fits on every worker, eight times over.",
                    "watch": "The same start-up as step 2.",
                    "after": "Leave it running for step 7.",
                    "command": cluster("round-robin", "{{blocks_big}}"),
                    "annotations": CLUSTER_ANN,
                    "bubbles": [{"pattern": "Activating router model_name=\"([^\"]+)\"", "kind": "success", "title": "Routing {1}", "text": "Ready."}],
                },
                {
                    "id": "bench-rr-big",
                    "title": "Agents through round-robin, big caches",
                    "kind": "local",
                    "target": "cluster-rr-big",
                    "where": "mock",
                    "optional": True,
                    "aiperf": True,
                    "explain": "Step 3's command again. Predict: with room for everything, each worker misses each prefix only once.",
                    "watch": "TTFT and ITL: both lower than in steps 3 and 5, partly because the mocker decodes faster with big caches. Step 9 is the fair comparison.",
                    "after": "Stop step 6, then start step 8: the same big caches with KV routing.",
                    "command": BENCH7,
                    "annotations": BENCH7_ANN,
                },
                {
                    "id": "cluster-kv-big",
                    "title": "KV routing with big caches",
                    "kind": "service",
                    "group": "cluster",
                    "optional": True,
                    "readyPattern": "Activating router",
                    "explain": "Step 6 with --router-mode kv: the same {{blocks_big}} blocks per worker.",
                    "watch": "The same start-up as step 4.",
                    "after": "Leave it running for step 9.",
                    "command": cluster("kv", "{{blocks_big}}"),
                    "annotations": CLUSTER_ANN,
                    "bubbles": [{"pattern": "Activating router model_name=\"([^\"]+)\"", "kind": "success", "title": "Routing {1}", "text": "Ready."}],
                },
                {
                    "id": "bench-kv-big",
                    "title": "Agents through KV routing, big caches",
                    "kind": "local",
                    "target": "cluster-kv-big",
                    "where": "mock",
                    "optional": True,
                    "aiperf": True,
                    "explain": "Step 3's command again. Predict: close to step 7, since round-robin now misses each prefix only once per worker.",
                    "watch": "TTFT against step 7's, and the cached blocks per request.",
                    "after": "With room for everything, the two routers land close together: round-robin pays one miss per prefix per worker, then hits like KV routing. But it stores every prefix on every worker, four copies instead of one; KV routing gets the same hits with a quarter of the memory, which on real GPUs is memory left for more requests in flight.",
                    "command": BENCH7,
                    "annotations": BENCH7_ANN,
                    "bubbles": [
                        {"pattern": "cached on the chosen worker: (\\d+) blocks per request on average \\((\\d+) tokens\\)", "kind": "insight", "title": "{1} blocks already cached per request",
                         "text": "About {2} prompt tokens per request didn't need prefill, because the router picked the worker that had them."},
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "ttft_rr", "step": "bench-rr", "label": "TTFT avg, round-robin (ms)", "metric": "time_to_first_token.avg", "unit": "ms",
         "hint": "many requests miss and prefill 4,200 tokens"},
        {"id": "ttft_kv", "step": "bench-kv", "label": "TTFT avg, KV routing (ms)", "metric": "time_to_first_token.avg", "unit": "ms",
         "hint": "most requests prefill only 200 tokens"},
        {"id": "blocks_kv", "step": "bench-kv", "label": "Cached blocks per request, KV routing", "metric": "file:routing.txt:worker: (\\d+) blocks", "unit": "",
         "hint": "a 4,000-token prefix is 62 blocks"},
        {"id": "ttft_big", "step": "bench-rr-big", "label": "TTFT avg, round-robin with big caches (ms)", "metric": "time_to_first_token.avg", "unit": "ms",
         "hint": "compare it with step 9 (KV routing, same big caches), not step 5"},
        {"id": "ttft_kvbig", "step": "bench-kv-big", "label": "TTFT avg, KV routing with big caches (ms)", "metric": "time_to_first_token.avg", "unit": "ms",
         "hint": "close to step 7's?"},
    ],
    "values": {
        "rr": {"step": "bench-rr", "metric": "time_to_first_token.avg"},
        "kv": {"step": "bench-kv", "metric": "time_to_first_token.avg"},
        "rr95": {"step": "bench-rr", "metric": "time_to_first_token.p95"},
        "kv95": {"step": "bench-kv", "metric": "time_to_first_token.p95"},
        "gain": {"op": "ratio", "a": "rr", "b": "kv"},
        "gain95": {"op": "ratio", "a": "rr95", "b": "kv95"},
        "blocks": {"step": "bench-kv", "metric": "file:routing.txt:worker: (\\d+) blocks"},
        "tokens": {"step": "bench-kv", "metric": "file:routing.txt:\\((\\d+) tokens\\)"},
        "tput_rr": {"step": "bench-rr", "metric": "output_token_throughput.avg"},
        "tput_kv": {"step": "bench-kv", "metric": "output_token_throughput.avg"},
        "workers": {"param": "workers"},
        "rrbig": {"step": "bench-rr-big", "metric": "time_to_first_token.avg"},
        "kvbig": {"step": "bench-kv-big", "metric": "time_to_first_token.avg"},
        "pool": {"param": "pool"},
    },
    "report": [
        {"type": "tiles", "title": "What the router changed",
         "sub": "Same simulated workers and requests in steps 3 and 5; only --router-mode differs.",
         "tiles": [
             {"label": "Mean TTFT, round-robin ÷ KV", "value": "gain", "fmt": "x0.0", "sub": "{=rr:0} ms against {=kv:0} ms"},
             {"label": "p95 TTFT, round-robin ÷ KV", "value": "gain95", "fmt": "x0.0", "sub": "{=rr95:#,0} ms against {=kv95:#,0} ms: the slowest requests gain most"},
             {"label": "Cached per request (KV)", "value": "tokens", "fmt": "#,0", "unit": "tokens", "sub": "{=blocks:0} blocks of 64 tokens were already on the chosen worker, of about 66 per prompt"},
             {"label": "Output throughput", "value": "tput_kv", "fmt": "#,0", "unit": "tok/s", "sub": "KV routing; round-robin: {=tput_rr:#,0} tok/s"},
         ]},
        {"type": "compare", "title": "The runs side by side",
         "sub": "Simulated timings: compare the runs with each other, not with a real GPU. The mocker decodes faster with big caches, so compare the last two rows with each other only.",
         "rows": [{"label": "Round-robin", "step": "bench-rr"}, {"label": "KV-aware", "step": "bench-kv"}, {"label": "Round-robin, big caches", "step": "bench-rr-big"}, {"label": "KV-aware, big caches", "step": "bench-kv-big"}],
         "cols": [
             {"label": "TTFT avg", "metric": "time_to_first_token.avg", "unit": "ms", "fmt": "#,0"},
             {"label": "TTFT p50", "metric": "time_to_first_token.p50", "unit": "ms", "fmt": "#,0"},
             {"label": "TTFT p95", "metric": "time_to_first_token.p95", "unit": "ms", "fmt": "#,0"},
             {"label": "ITL p50", "metric": "inter_token_latency.p50", "unit": "ms", "fmt": "0.0"},
             {"label": "Output tok/s", "metric": "output_token_throughput.avg", "fmt": "#,0"},
         ],
         "bar": {"label": "Mean TTFT (ms): lower is better", "metric": "time_to_first_token.avg", "unit": "ms", "fmt": "#,0"}},
    ],
    "say": ("\"Prefix caching only pays across replicas if the router knows where the KV blocks live. I simulated {=workers:0} workers with Dynamo's mocker "
            "behind the real Dynamo frontend, with {=pool:0} agents sharing long prompts and caches too small to hold them all. KV-aware routing cut mean TTFT "
            "from {=rr:0} ms to {=kv:0} ms, {=gain:0.0}× better, and p95 by {=gain95:0.0}×, because each request reused about {=tokens:#,0} cached tokens on the worker it was sent to. "
            "With caches big enough for everything, round-robin caught up ({=rrbig:0} against {=kvbig:0} ms), but only by storing every prefix on every worker. "
            "That's the case for Dynamo's router in front of a NIM fleet.\""),
    "cannotConclude": [
        "Real latencies: the mocker's timings are a model of a GPU, not a measurement. What carries over is the mechanism, and the hit rates when the caches are as small relative to the prefixes; the milliseconds, and the size of the TTFT gap, depend on the simulated timings.",
        "Network and event costs: here everything runs on one machine, so KV events and routing decisions cost almost nothing.",
        "How much real traffic shares prefixes: AIPerf's eight identical prefixes are a best case; measure the overlap in the customer's own prompts first.",
    ],
}

write(lab)
