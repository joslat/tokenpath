"""Writes content/labs/lab3.json: prefix caching on the RTX 3070 (Qwen3-0.6B in vLLM, AIPerf's shared-prefix prompts)."""
from common import *

M = "{{model}}"
HITS_FN = ("hits() { curl -s http://127.0.0.1:{{port}}/metrics | awk "
           "'/^vllm:prefix_cache_hits_total/ { h += $2 } /^vllm:prefix_cache_queries_total/ { q += $2 } END { printf \"%d %d\", h, q }'; }\n")
AWK_RATE = ("'BEGIN { if (q > 0) printf \"prefix cache: %d of %d prompt tokens came from the cache (%.1f%%)\\n\", h, q, 100 * h / q; "
            "else print \"prefix cache: no lookups (caching is off)\" }'")


def prefix_bench(pool):
    return (HITS_FN +
            "read H0 Q0 <<< \"$(hits)\"\n" +
            bench(M, f"--prefix-prompt-length {{{{prefix}}}} --num-prefix-prompts {pool} --isl {{{{new}}}} --osl {{{{osl}}}} --extra-inputs ignore_eos:true "
                     "--concurrency {{users}} --request-count {{requests}} --warmup-request-count 8") + "\n"
            "read H1 Q1 <<< \"$(hits)\"\n"
            "awk -v h=$((H1-H0)) -v q=$((Q1-Q0)) " + AWK_RATE + " | tee {{run_dir}}/hits.txt")


BENCH3_ANN = {**BENCH_ANN,
    HITS_FN.split(" {")[0]: "Define a small shell function, hits, used before and after the benchmark.",
    "-s": "curl -s: silent, no progress bar.",
    "http://127.0.0.1:{{port}}/metrics": "vLLM's Prometheus counters. Two of them count prompt tokens: looked up in the prefix cache (queries) and found there (hits).",
    "'/^vllm:prefix_cache_hits_total/ { h += $2 } /^vllm:prefix_cache_queries_total/ { q += $2 } END { printf \"%d %d\", h, q }'":
        "Add up the two counters' values (the second field of each line) and print them as two whole numbers.",
    "read": "Read the two numbers into variables: before the run (H0, Q0) and after it (H1, Q1).",
    "H0": "Prompt tokens found in the cache so far.", "Q0": "Prompt tokens looked up so far.",
    "H1": "The same counters after the run.", "Q1": "The same counters after the run.",
    "}": "The end of the function.",
    "<<<": "A here-string: feed the text that follows to read's input.",
    "\"$(hits)\"": "Run the hits function and use its output, quoted so both numbers arrive together.",
    "--prefix-prompt-length {{prefix}}": "Each prompt starts with a long prefix of this many tokens, like an agent's system prompt with its tool definitions.",
    "--isl {{new}}": "After the prefix, this many new tokens per request: the user's turn, different every time.",
    "--osl {{osl}}": "A short answer, so the run is mostly about prefill and TTFT.",
    "--concurrency {{users}}": "Requests in flight at once, like several agents sharing one server.",
    "--request-count {{requests}}": "Requests measured in total.",
    "--warmup-request-count 8": "Eight unmeasured requests first: they put the prefix into the cache and warm up vLLM's kernels.",
    "-v": "awk: set a variable before its program runs.",
    "h=$((H1-H0))": "Hits during this run: $(( )) is bash arithmetic.",
    "q=$((Q1-Q0))": "Lookups during this run.",
    AWK_RATE: "Print the share of prompt tokens served from the cache during this run, warm-up included.",
    "{{run_dir}}/hits.txt": "Save the line with the run; the report reads the hit rate from it.",
}

lab = {
    "id": "lab3",
    "number": 3,
    "status": "ready",
    "title": "Prefix caching for agents",
    "tags": ["Free", "About 40 minutes", "Your RTX 3070, in WSL"],
    "why": (
        "Agents send the same long beginning with every call: a system prompt, tool definitions, the conversation so far. "
        "[[Prefix caching]] keeps the [[KV cache]] of that beginning on the GPU, so the next request that starts the same way "
        "skips its [[prefill]] and only computes the new tokens. Here you measure what that buys in [[TTFT]] and throughput, "
        "then see its limit: the cache only helps while the prefixes you reuse fit in it.\n\n"
        "This lab was first written for a rented GPU and Llama 3.1 8B with a 6,000-token prefix. Here it runs on your RTX 3070 "
        "with Qwen3-0.6B (the default model) and a 4,000-token prefix: same mechanism, numbers sized for 8 GB. It reuses Lab 2's vLLM install."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "model", "label": "Model", "default": "Qwen/Qwen3-0.6B", "help": "{{model.params}} parameters: {{model.weights_gb}} GB of weights, and {{model.kv_kib}} KiB of KV cache per token. What the weights leave of your budget goes to the KV cache, which this lab needs for long prompts. The default is Lab 2's small model, already in your cache."},
        {"id": "port", "label": "Server port", "default": "8000", "help": "Where vLLM listens inside WSL."},
        {"id": "headroom", "label": "Headroom for Windows (MiB)", "default": "1024",
         "help": "GPU memory left free when vLLM starts. Twice Lab 2's: in testing, long prompts with only 512 MiB to spare ran into stalls of 20–30 seconds when Windows needed GPU memory at the same moment."},
        {"id": "max_len", "label": "Max model length", "default": "6144", "help": "Room for a 4,000-token prefix, the new tokens and the answer."},
        {"id": "prefix", "label": "Shared prefix (tokens)", "default": "4000", "help": "The long, repeated beginning of every prompt: an agent's system prompt and tools."},
        {"id": "new", "label": "New tokens per request", "default": "400", "help": "What changes from call to call: the user's message or a tool result."},
        {"id": "osl", "label": "Output tokens", "default": "100", "help": "Short answers, so TTFT is a large part of each request."},
        {"id": "users", "label": "Users at once", "default": "4", "help": "Concurrency: requests in flight at the same time."},
        {"id": "requests", "label": "Requests per run", "default": "40", "help": "Measured requests per run, after the warm-up."},
        {"id": "pool", "label": "Different prefixes (step 4)", "default": "16",
         "help": "Step 4 picks each request's prefix at random from this many. Pick about twice what fits in the KV cache (step 2's start-up log gives its size), or every prefix stays cached and step 4 shows nothing. On an 8 GB card with the default model, 16 × 4,000 = 64,000 prefix tokens is enough; a bigger card's plan raises it."},
    ],
    "sections": [
        {
            "title": "Ready",
            "intro": "This lab reuses Lab 2's [[vLLM]] venv and model. The check makes sure both are there, and downloads anything missing, because the servers below start offline.",
            "steps": [
                {
                    "id": "check",
                    "title": "Check vLLM and the model",
                    "kind": "setup",
                    "explain": "Confirms Lab 2's vLLM install, then asks Hugging Face for the model. If it's complete in your cache, nothing downloads. The servers in this lab then start with [[HF_HUB_OFFLINE]], so they never wait on the network.",
                    "watch": "The vLLM version and the model's folder.",
                    "command": CHECK_VLLM + "export HF_HUB_DISABLE_TELEMETRY=1\nHF_HUB_OFFLINE=1 ~/.venvs/vllm/bin/hf download {{model}} --quiet 2>/dev/null || ~/.venvs/vllm/bin/hf download {{model}} --quiet",
                    "annotations": {**CHECK_ANN},
                    "bubbles": [
                        {"pattern": "vLLM (\\S+)", "kind": "success", "title": "vLLM {1}", "text": "Lab 2's install is there."},
                        {"pattern": "No vLLM venv yet", "kind": "error", "title": "Do Lab 2's install first", "text": "Lab 2's step 2 installs vLLM. This step then downloads the model itself."},
                        {"pattern": "snapshots/\\w+", "kind": "success", "title": "Model complete in your cache", "text": "The servers can start offline."},
                    ],
                },
            ],
        },
        {
            "title": "With prefix caching",
            "intro": "vLLM caches prefixes by default. It splits each prompt into blocks of 16 tokens and identifies each block by a hash of all the tokens up to its end, so two prompts share a block only if everything before it is identical. When a new request arrives, vLLM looks up its blocks from the start; every block it finds is KV it doesn't have to compute. All requests here start with the same {{prefix}} tokens, so after the first, only the {{new}} new tokens need [[prefill]].",
            "steps": [
                {
                    "id": "serve-cache",
                    "title": "Start vLLM (prefix caching on, the default)",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "The same start-up as Lab 2, with room for long prompts. Predict how many {{prefix}}-token prefixes fit in the KV cache it reports: KV tokens ÷ {{prefix}}. The {{model.name}} stores {{model.kv_kib}} KiB per token, so each prefix takes {{prefix}} × {{model.kv_kib}} KiB.",
                    "watch": "KV cache size, then 'Application startup complete'. While the next steps run, vLLM prints a summary line every 10 seconds with its prefix cache hit rate.",
                    "after": "Leave it running for steps 3 and 4.",
                    "command": serve(M, "{{max_len}}"),
                    "annotations": {**UTIL_ANN, "--max-model-len {{max_len}}": "Longest request vLLM accepts: prefix + new tokens + answer must fit."},
                    "bubbles": SERVER_BUBBLES + [STATS_BUBBLE],
                },
                {
                    "id": "shared-cache",
                    "title": "Agents sharing one prefix",
                    "kind": "local",
                    "target": "serve-cache",
                    "aiperf": True,
                    "explain": "{{users}} users at a time, every prompt = the same {{prefix}}-token prefix + {{new}} new tokens. The counters before and after the run give the share of prompt tokens found in the cache. Predict it: each request looks up {{prefix}} + {{new}} tokens and should find the prefix.",
                    "watch": "TTFT p50 in the table, then the last line: how many prompt tokens came from the cache.",
                    "after": "Most of each prompt was already computed: prefill only did the new tokens. Hold that TTFT against step 6's, where the same requests run without the cache.",
                    "command": prefix_bench(1),
                    "annotations": {**BENCH3_ANN, "--num-prefix-prompts 1": "One prefix for every request: the best case, like many calls of one agent."},
                    "bubbles": [
                        {"pattern": "prefix cache: (\\d+) of (\\d+) prompt tokens came from the cache \\(([\\d.]+)%\\)", "kind": "insight", "title": "{3}% of prompt tokens came from the cache",
                         "text": "{1} of {2} prompt tokens were found in the cache, warm-up included. The rest were prefilled: the new tokens of each request, and the prefix once."},
                    ],
                },
                {
                    "id": "many",
                    "title": "Many different prefixes: when the cache is too small",
                    "kind": "local",
                    "target": "serve-cache",
                    "aiperf": True,
                    "explain": "The same load, but each request picks one of {{pool}} different prefixes at random, like many different agents on one server. {{pool}} × {{prefix}} tokens is more than the KV cache holds, so vLLM has to evict prefixes (the least recently used first) to make room. Predict the hit rate: if about N prefixes fit, a random pick finds its prefix roughly N ÷ {{pool}} of the time. Expect less than that: the counter counts every prompt token, and each request's {{new}} new tokens are never cached, so even a perfect hit is {{prefix}} ÷ ({{prefix}} + {{new}}); the first use of each prefix is a miss; and the requests in flight hold their own new and output tokens (their prefixes stay shared, so a new request can still hit them). In the test runs the rate came out at about half the estimate, more than these reasons explain: treat it as a ceiling, not a forecast.",
                    "watch": "TTFT p50 rising towards step 6's, and a much lower cache share in the last line.",
                    "after": "One server's cache is a working set: it helps only while the prefixes in use fit. Across several servers, sending each request to whichever has a free slot (round-robin) spreads every prefix everywhere and makes this worse; sending it to the server that already holds its prefix is what KV-aware routing does. Lab 7 simulates exactly that.",
                    "command": prefix_bench("{{pool}}"),
                    "annotations": {**BENCH3_ANN, "--num-prefix-prompts {{pool}}": "A pool of different prefixes; each request picks one at random."},
                    "bubbles": [
                        {"pattern": "prefix cache: (\\d+) of (\\d+) prompt tokens came from the cache \\(([\\d.]+)%\\)", "kind": "insight", "title": "Only {3}% from the cache",
                         "text": "With {{pool}} prefixes competing for room, most requests found their prefix evicted and prefilled it again."},
                    ],
                },
            ],
        },
        {
            "title": "Without prefix caching",
            "intro": "Change one thing: restart the server with caching off. **Stop step 2 first**; only one server fits on your GPU. Every request now prefills its whole prompt, prefix included.",
            "steps": [
                {
                    "id": "serve-nocache",
                    "title": "Start vLLM with prefix caching off",
                    "kind": "service",
                    "group": "gpu",
                    "readyPattern": "Application startup complete",
                    "explain": "The same server with [[--no-enable-prefix-caching]]. The KV cache is the same size; it just isn't reused across requests any more.",
                    "watch": "The same KV cache size as step 2. The 10-second summary lines now show a prefix cache hit rate of 0%.",
                    "after": "Leave it running for step 6.",
                    "command": serve(M, "{{max_len}}", " --no-enable-prefix-caching"),
                    "annotations": {**UTIL_ANN, "--max-model-len {{max_len}}": "The same as step 2.",
                                    "--no-enable-prefix-caching": "Turn prefix caching off: each request's KV is computed from scratch and freed when it finishes."},
                    "bubbles": SERVER_BUBBLES + [STATS_BUBBLE],
                },
                {
                    "id": "shared-nocache",
                    "title": "The same agents, no cache",
                    "kind": "local",
                    "target": "serve-nocache",
                    "aiperf": True,
                    "explain": "Exactly step 3's command. Predict TTFT: every request now prefills {{prefix}} + {{new}} tokens, and {{users}} of them arrive together.",
                    "watch": "TTFT p50 against step 3's, and 'no lookups' in the last line.",
                    "after": "The Report tab puts the three runs side by side. The ratio of TTFTs is what caching bought on this workload; the throughput difference is prefill that no longer steals GPU time from decoding.",
                    "command": prefix_bench(1),
                    "annotations": {**BENCH3_ANN, "--num-prefix-prompts 1": "The same single prefix as step 3."},
                    "bubbles": [
                        {"pattern": "no lookups \\(caching is off\\)", "kind": "insight", "title": "No cache lookups", "text": "Every prompt token was prefilled, the prefix every time."},
                    ],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "fit", "step": "serve-cache", "label": "Prefixes that fit in the KV cache", "metric": "log:kv_tokens/prefix@shared-cache", "unit": "",
         "hint": "KV tokens ÷ 4,000"},
        {"id": "hit_one", "step": "shared-cache", "label": "Prompt tokens from the cache (%)", "metric": "file:hits.txt:\\(([\\d.]+)%\\)", "unit": "%",
         "hint": "prefix ÷ (prefix + new) ≈ 4,000 ÷ 4,400"},
        {"id": "ttft_cache", "step": "shared-cache", "label": "TTFT p50 with the cache (ms)", "metric": "time_to_first_token.p50", "unit": "ms",
         "hint": "prefill of 400 tokens, 4 at a time"},
        {"id": "hit_many", "step": "many", "label": "Prompt tokens from the cache, {{pool}} prefixes (%)", "metric": "file:hits.txt:\\(([\\d.]+)%\\)", "unit": "%",
         "hint": "KV cache ÷ prefix size = prefixes that fit; ÷ {{pool}}, × 91% (the new tokens never hit) is the ceiling. In this 48-request run expect about half of it: the test runs measured 27% with about 9 prefixes fitting, 20% with about 6"},
        {"id": "ttft_nocache", "step": "shared-nocache", "label": "TTFT p50 without the cache (ms)", "metric": "time_to_first_token.p50", "unit": "ms",
         "hint": "prefill of 4,400 tokens, 4 at a time"},
    ],
    "values": {
        "ttft_c": {"step": "shared-cache", "metric": "time_to_first_token.p50"},
        "ttft_nc": {"step": "shared-nocache", "metric": "time_to_first_token.p50"},
        "ttft_many": {"step": "many", "metric": "time_to_first_token.p50"},
        "speedup": {"op": "ratio", "a": "ttft_nc", "b": "ttft_c"},
        "tput_c": {"step": "shared-cache", "metric": "output_token_throughput.avg"},
        "tput_nc": {"step": "shared-nocache", "metric": "output_token_throughput.avg"},
        "tput_gain": {"op": "pct", "a": "tput_c", "b": "tput_nc"},
        "hit1": {"step": "shared-cache", "metric": "file:hits.txt:\\(([\\d.]+)%\\)"},
        "hitN": {"step": "many", "metric": "file:hits.txt:\\(([\\d.]+)%\\)"},
        "kv": {"step": "serve-cache", "metric": "log:kv_tokens"},
        "prefix": {"param": "prefix", "step": "shared-cache"},
        "new": {"param": "new", "step": "shared-cache"},
        "pool": {"param": "pool", "step": "many"},
        "users": {"param": "users", "step": "shared-cache"},
        "osl": {"param": "osl", "step": "shared-cache"},
        "fit": {"op": "ratio", "a": "kv", "b": "prefix"},
    },
    "report": [
        {"type": "tiles", "title": "What caching bought",
         "sub": "Same model, same GPU, same requests: only the cache changed between steps 3 and 6.",
         "tiles": [
             {"label": "TTFT, cache versus none", "value": "speedup", "fmt": "x0.0", "sub": "{=ttft_nc:0} ms without ÷ {=ttft_c:0} ms with (p50)"},
             {"label": "Prompt tokens from the cache", "value": "hit1", "fmt": "%0", "sub": "one shared prefix (step 3), warm-up included"},
             {"label": "Throughput, cache versus none", "value": "tput_gain", "fmt": "+%0", "sub": "{=tput_c:0} against {=tput_nc:0} output tokens/s"},
             {"label": "Prefixes that fit", "value": "fit", "fmt": "0.0", "sub": "{=kv:#,0} KV tokens ÷ {=prefix:#,0} tokens per prefix"},
         ]},
        {"type": "compare", "title": "Three runs side by side",
         "sub": "TTFT is where the cache shows most. ITL improves too: without the cache, long prefills share each engine step with decoding.",
         "rows": [{"label": "One prefix, cache on", "step": "shared-cache"}, {"label": "Many prefixes, cache on", "step": "many"}, {"label": "One prefix, cache off", "step": "shared-nocache"}],
         "cols": [
             {"label": "TTFT p50", "metric": "time_to_first_token.p50", "unit": "ms", "fmt": "#,0"},
             {"label": "TTFT p95", "metric": "time_to_first_token.p95", "unit": "ms", "fmt": "#,0"},
             {"label": "ITL p50", "metric": "inter_token_latency.p50", "unit": "ms", "fmt": "0.0"},
             {"label": "Output tok/s", "metric": "output_token_throughput.avg", "fmt": "#,0"},
             {"label": "From the cache", "metric": "file:hits.txt:\\(([\\d.]+)%\\)", "fmt": "%0"},
         ],
         "bar": {"label": "TTFT p50 (ms): lower is better", "metric": "time_to_first_token.p50", "unit": "ms", "fmt": "#,0"}},
        {"type": "text", "title": "If a run shows seconds-long outliers",
         "text": "A TTFT p95 of many seconds while p50 is small means a few requests stalled. In testing that happened when Windows needed GPU memory while vLLM was running: the driver pauses the GPU to make room. Open the step's run on the Run tab: if the slow requests arrived together, rerun the step with more headroom and fewer apps open."},
        {"type": "share", "title": "Share your card's result",
         "sub": "The card and driver Setup read, the vLLM version, the model, the settings and the numbers above. No names, paths or keys.",
         "share": {
             "model": "model", "engineStep": "check", "server": "serve-cache",
             # Each measurement against the server it's about: the cached numbers with the cache on, the rest off.
             "served": {"shared-cache": "serve-cache", "many": "serve-cache", "shared-nocache": "serve-nocache"},
             "settings": [
                 {"key": "prefixTokens", "value": "prefix", "label": "Shared prefix", "unit": "tokens"},
                 {"key": "newTokens", "value": "new", "label": "New tokens per request", "unit": "tokens"},
                 {"key": "outputTokens", "value": "osl", "label": "Output tokens", "unit": "tokens"},
                 {"key": "users", "value": "users", "label": "Users at once"},
                 {"key": "prefixPool", "value": "pool", "label": "Different prefixes (step 4)"},
             ],
             "results": [
                 {"key": "kvTokens", "value": "kv", "label": "KV cache", "unit": "tokens", "fmt": "#,0"},
                 {"key": "prefixesFit", "value": "fit", "label": "Prefixes that fit", "fmt": "0.0", "column": False},
                 {"key": "ttftCachedMs", "value": "ttft_c", "label": "TTFT p50, cache on", "unit": "ms", "fmt": "#,0", "column": False},
                 {"key": "ttftUncachedMs", "value": "ttft_nc", "label": "TTFT p50, cache off", "unit": "ms", "fmt": "#,0", "column": False},
                 {"key": "ttftSpeedup", "value": "speedup", "label": "TTFT speed-up", "fmt": "x0.0"},
                 {"key": "hitRateOnePrefixPct", "value": "hit1", "label": "From the cache, one prefix", "fmt": "%0"},
                 {"key": "hitRateManyPct", "value": "hitN", "label": "From the cache, many prefixes", "fmt": "%0"},
                 {"key": "throughputGainPct", "value": "tput_gain", "label": "Throughput, cache versus none", "fmt": "+%0"},
             ],
             "summary": "With the cache on, first tokens came {=speedup:0.0}× faster; with {=pool:0} prefixes competing for room for about {=fit:0.0}, {=hitN:0}% of prompt tokens still came from the cache. Saved to community/results/lab3, it joins a table of prefix caching, card by card."}},
    ],
    "say": ("\"With one shared {=prefix:#,0}-token prefix, prefix caching cut median TTFT from {=ttft_nc:0} ms to {=ttft_c:0} ms on my {=gpu}, "
            "{=speedup:0.0}× faster, because only the {=new:0} new tokens were prefilled: {=hit1:0}% of prompt tokens came from the cache. "
            "With {=pool:0} different prefixes the hit rate fell to {=hitN:0}%, because only about {=fit:0.0} prefixes fit in the KV cache at once. "
            "So the cache is a working set, and across replicas it only pays if the router sends each request to the replica that already holds its prefix, "
            "which is what Dynamo's KV-aware router does.\""),
    "cannotConclude": [
        "Speed-ups for real agent traffic: AIPerf's prefixes are synthetic and identical to the token, while real prompts drift (timestamps, retrieved documents), which breaks the match from the first difference onward.",
        "What a big GPU would show: an H100 prefills far faster, so the absolute gain shrinks, while its larger KV cache holds many more prefixes.",
        "Multi-replica behaviour: one server here. How routing changes hit rates across replicas is Lab 7's question.",
    ],
}

write(lab)
