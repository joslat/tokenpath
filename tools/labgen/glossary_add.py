"""Adds the terms, flags and words that Labs 3 to 9 use to content/glossary.json (existing keys are updated in place)."""
import json, os
from common import ROOT

TERMS = {
    # Lab 3
    "prefix caching": "vLLM keeps the KV cache of prompts it has seen, in blocks of 16 tokens, each identified by a hash of all tokens up to its end. A new request that starts with the same tokens reuses those blocks and skips their prefill. On by default in vLLM; blocks are evicted least recently used first when room runs out.",
    "HF_HUB_OFFLINE": "An environment variable for Hugging Face's client: use only what's in the local cache and never contact the Hub. Starts are faster and can't hang on the network, but anything not downloaded yet fails.",
    "--no-enable-prefix-caching": "vLLM: turn prefix caching off. Each request computes its KV from scratch and frees it when it finishes.",
    "eviction": "Making room in a full cache by throwing something out. vLLM evicts the least recently used prefix blocks first, so a prefix that isn't reused soon gets recomputed next time.",
    # Lab 7
    "round-robin": "Hand requests to replicas in turn, ignoring what each has cached or how busy it is. What a plain load balancer does.",
    "KV-aware routing": "Route each request to the replica that already holds most of its prompt in the KV cache, balanced against how loaded each replica is. Needs the router to know what every replica caches: in Dynamo, the workers publish an event for every block they store or evict.",
    "Dynamo": "NVIDIA's open-source distributed inference framework. It sits around engines like vLLM, SGLang and TensorRT-LLM: an OpenAI-compatible frontend, a KV-aware router, disaggregated prefill and decode, KV cache offloading (KVBM), fast KV transfer (NIXL) and a planner that scales workers on load.",
    "--router-mode": "Dynamo frontend: how requests are routed. round-robin and random ignore caches; kv uses KV-aware routing; least-loaded picks the worker with the fewest active requests.",
    "mocker": "Dynamo's mock engine: no weights and no GPU, but a real KV block table, real prefix matching and eviction, and simulated prefill and decode times. Behind the real frontend it behaves like a fleet of vLLM workers.",
    # Lab 4
    "speculative decoding": "A small, fast drafter guesses the next few tokens; the big model checks all of them in one forward pass and keeps the longest correct run, plus one token of its own. When guesses are often right, each expensive pass yields several tokens. The output is exactly what the big model alone would produce.",
    "EAGLE-3": "A speculative decoding drafter that is a single small transformer layer on top of the target model's own hidden states (from several of its layers), trained to predict the target's next tokens. Much cheaper than a separate draft model and usually more accurate.",
    "acceptance rate": "The share of drafted tokens the target model accepts. Mean acceptance length is tokens produced per target pass: 1 + accepted drafts per step. It depends on the text: high for code and predictable answers, low for free-form or high-temperature sampling.",
    "temperature": "How random sampling is. 0 means always the most likely token (greedy); higher values spread the choice over less likely tokens. Qwen3's own defaults sample at 0.6, which makes drafts harder to guess.",
    "n-gram speculation": "Speculative decoding with no drafter model: look for the last few generated tokens earlier in the prompt and propose what followed them there. Free, and very good when the answer copies from the prompt (code edits, RAG quotes), useless otherwise.",
    "--speculative-config": "vLLM: turn on speculative decoding, as JSON: the method (eagle3, ngram, draft_model ...), the drafter model, and num_speculative_tokens, how many tokens to guess per step.",
    # Lab 5
    "NIM": "NVIDIA Inference Microservice: a container with an optimised engine (TensorRT-LLM, vLLM or SGLang), the model's profiles and an OpenAI-compatible API. At start it inspects the GPUs and picks a profile (precision, parallelism) that fits, or refuses.",
    "NIM profile": "One pre-built way to run a model in a NIM: engine, precision (bf16, fp8 ...), tensor parallelism (tp1, tp2 ...), and the GPUs it fits. list-model-profiles shows which ones your hardware can run.",
    "NGC": "NVIDIA GPU Cloud: NVIDIA's catalogue of containers, models and Helm charts, served from the registry nvcr.io. Logging Docker in with your API key lets it pull NIMs.",
    "Docker": "Runs software in containers: a packaged filesystem with everything a program needs. On Windows, Docker Desktop runs the containers in its own WSL distribution and passes the GPU through.",
    "NVIDIA Container Toolkit": "The piece that lets a container use the host's NVIDIA GPU (--gpus all). Docker Desktop with the WSL 2 backend includes it.",
    # Lab 6 / 8
    "AIConfigurator": "NVIDIA's sizing tool, now published as AISimulate. From kernel timings measured on each GPU type it predicts TTFT, ITL and throughput for a model, and searches tensor parallelism, replicas and aggregated versus disaggregated serving for the best layout under your SLOs. No GPU needed.",
    "tensor parallelism": "Split every layer's matrices across several GPUs (TP2, TP4 ...): each GPU holds and reads a fraction of the weights per token, so ITL can drop, but the GPUs must combine partial results (all-reduce) twice per layer.",
    "replica": "A complete, independent copy of the model serving its own requests. More replicas add throughput, not speed per user.",
    "disaggregated serving": "Prefill and decode on separate GPUs (workers), with the KV cache moved from one to the other. Prefill bursts then can't stall decoding, and each side can be sized and parallelised for its own job.",
    "aggregated serving": "Prefill and decode on the same GPUs, interleaved by the engine's scheduler: the usual setup.",
    "Pareto frontier": "The configurations no other configuration beats on both axes at once: here, tokens per second per GPU (cost) against tokens per second per user (speed). Everything below the line is dominated.",
    "tokens/s/gpu": "Total output tokens per second divided by the GPUs used: the cost side of a configuration.",
    "tokens/s/user": "Output tokens per second one user sees, 1000 ÷ ITL: the speed side.",
    "all-reduce": "Every GPU contributes a partial result and every GPU receives the sum. Tensor parallelism needs two per layer, so its cost depends on the link between the GPUs.",
    "NVLink": "NVIDIA's direct GPU-to-GPU link, around 10× the bandwidth of PCIe on data-centre GPUs. It's what keeps tensor parallelism's all-reduces cheap.",
    "TPOT": "Time per output token: AIConfigurator's and NIM's name for ITL.",
    # Lab 9
    "Kubernetes": "Runs containers across a cluster of machines: you declare what should run (a Deployment with N replicas, a Service in front), it keeps it so, restarting and rescheduling as needed.",
    "kind": "Kubernetes in Docker: a whole cluster in containers on your PC, for learning and testing.",
    "Helm": "Kubernetes' package manager: a chart bundles the manifests of an application with its settings. NVIDIA ships the GPU Operator, the NIM Operator and Dynamo as Helm charts.",
    "GPU Operator": "Installs everything a Kubernetes node needs to run GPU work: the driver, the container toolkit, the device plugin that advertises nvidia.com/gpu, and monitoring (DCGM).",
    "NIM Operator": "Kubernetes operator for NIMs: a NIMCache pre-downloads a model's weights to a volume, a NIMService runs the NIM with replicas, autoscaling and a Service in front.",
    "HPA": "Horizontal Pod Autoscaler: Kubernetes adds or removes replicas to keep a metric near a target. For LLM serving, scale on queue depth or latency, not CPU or GPU utilisation.",
    "readiness probe": "A check Kubernetes runs on each pod; until it passes, the Service sends it no traffic. For an LLM server: answer /health only once the model is loaded.",
}

FLAGS = {
    "--prefix-prompt-length": "AIPerf: tokens in each shared prefix prepended to the prompts.",
    "--num-prefix-prompts": "AIPerf: how many different prefixes to generate; each request picks one at random.",
    "--prompt-corpus": "AIPerf: what synthetic prompts are made of: sonnet (Shakespeare, the default), coding (code, shell output, JSON, diffs) or random.",
    "--speculative-config": "vLLM: speculative decoding settings, as JSON.",
    "--router-mode": "Dynamo: how the frontend routes requests (round-robin, kv, least-loaded ...).",
    "--discovery-backend": "Dynamo: how components find each other: file, etcd or kubernetes.",
    "--num-workers": "Dynamo mocker: simulated workers in one process.",
    "--num-gpu-blocks-override": "Dynamo mocker: KV cache size per worker, in blocks.",
    "--http-port": "Dynamo frontend: the HTTP port.",
    "--model-path": "The model, as a Hugging Face id or a folder.",
    "--system": "AIConfigurator: the GPU system to size for, e.g. h100_sxm, h200_sxm, b200_sxm, l40s.",
    "--backend": "AIConfigurator: the engine whose kernels to model: trtllm, vllm or sglang.",
    "--total-gpus": "AIConfigurator: the GPU budget to fill.",
    "--ttft": "AIConfigurator: the TTFT target in ms.",
    "--tpot": "AIConfigurator: the time-per-output-token target in ms (16.67 ms = 60 tokens/s per user).",
    "--save-dir": "AIConfigurator: where to write the results and generated configs.",
    "--gpus": "docker: which GPUs the container may use; all for every GPU.",
    "--rm": "docker: delete the container when it exits.",
}

WORDS = {
    "hits()": "Define a shell function called hits.",
    "sort": "Sort lines.",
    "uniq": "Collapse repeated lines; -c counts them.",
    "ls": "List files.",
    "rm": "Remove files.",
    "test": "Check a condition; fails if it's false.",
    "read": "Read a line of input into variables.",
    "docker": "Docker's command-line client.",
    "curl": "Send an HTTP request.",
    "kubectl": "Kubernetes' command-line client.",
    "helm": "Helm, Kubernetes' package manager.",
    "kind": "kind: Kubernetes clusters in Docker containers.",
    "uv": "uv: a fast Python package and environment manager.",
}

p = os.path.join(ROOT, "content", "glossary.json")
g = json.load(open(p, encoding="utf-8"))
for k, v in TERMS.items():
    if k not in g["terms"]:
        g["terms"][k] = {"title": k, "text": v}
for k, v in FLAGS.items():
    g["flags"].setdefault(k, v)
for k, v in WORDS.items():
    g["words"].setdefault(k, v)
json.dump(g, open(p, "w", encoding="utf-8"), ensure_ascii=False, indent=2)
print("glossary:", len(g["terms"]), "terms,", len(g["flags"]), "flags,", len(g["words"]), "words")
