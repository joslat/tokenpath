"""Writes content/labs/lab9.json: the Kubernetes way on a CPU-only kind cluster. The mock LLM server stands in for a NIM;
the NIM Operator runs for real and shows what a NIMService becomes, and why it waits for a GPU node."""
from common import *

AWK_SPLIT = ("'NR == FNR { b[$1] = $2; next } { d = $2 - b[$1]; n[$1] = d; t += d } "
             "END { for (p in n) { s = 100 * n[p] / t; printf \"%s %d requests (%.0f%%)\\n\", p, n[p], s; if (s > m) m = s; k++ } "
             "printf \"busiest pod: %.0f%% of requests; an even split would be %.0f%%\\n\", m, 100 / k }'")


def bench9():
    return ("bash tools/pod_requests.sh > {{run_dir}}/before.txt\n"
            "aiperf profile --model mock-llm --url http://127.0.0.1:{{port}} --endpoint-type chat --streaming --tokenizer builtin "
            "--isl 500 --osl 100 --extra-inputs ignore_eos:true --concurrency {{users}} --request-count {{requests}} --warmup-request-count 16 "
            "--no-gpu-telemetry --ui simple --artifact-dir {{run_dir}}\n"
            "bash tools/pod_requests.sh > {{run_dir}}/after.txt\n"
            "awk " + AWK_SPLIT + " {{run_dir}}/before.txt {{run_dir}}/after.txt | tee {{run_dir}}/pods.txt")


# The mock answers without a GPU, so this benchmark keeps --no-gpu-telemetry (no GPU readings to record).
BENCH9_ANN = {**{k: v for k, v in BENCH_ANN.items() if k != "--gpu-telemetry pynvml"},
    "--no-gpu-telemetry": "Record no GPU readings: the mock server answers without a GPU.",
    "bash": "Run a shell script.",
    "tools/pod_requests.sh": "A five-line script in the repo: for every pod of the Deployment, kubectl exec runs a one-line Python inside the container that reads the mock server's /metrics, and prints the pod's name and its request counter. Open it to read it.",
    "{{run_dir}}/before.txt": "Each pod's request count before the benchmark.",
    "{{run_dir}}/after.txt": "And after it: the difference is what this run sent to each pod.",
    "--model mock-llm": "The mock server's model name.",
    "--url http://127.0.0.1:{{port}}": "The cluster's NodePort, mapped to WSL by kind: requests go through the Service, which picks a pod for each new connection.",
    "--tokenizer builtin": "AIPerf's own tokenizer, as in Lab 1's calibration: the mock server doesn't care which.",
    "--isl 500": "500 tokens in.",
    "--osl 100": "100 tokens out.",
    "--concurrency {{users}}": "{{users}} requests in flight across all pods.",
    "--request-count {{requests}}": "Requests measured.",
    "--warmup-request-count 16": "Unmeasured requests first.",
    "awk": "Text processing: here, compute each pod's share.",
    AWK_SPLIT: "Read before.txt, then after.txt; per pod, subtract to get this run's requests, then print each pod's count and share, and the busiest pod's share against an even split.",
    "{{run_dir}}/pods.txt": "Save the split with the run; the report reads it.",
}
POD_BUBBLES = [
    {"pattern": "busiest pod: (\\d+)% of requests; an even split would be (\\d+)%", "kind": "insight", "title": "Busiest pod: {1}% (even: {2}%)",
     "text": "A Service balances connections, not requests: AIPerf keeps {{users}} connections open, each tied to the pod it first landed on."},
    {"pattern": "^(mock-llm-\\S+) (\\d+) requests \\((\\d+)%\\)", "kind": "info", "once": False, "title": "{2} requests to one pod", "text": "{3}% of this run."},
]

lab = {
    "id": "lab9",
    "number": 9,
    "status": "ready",
    "title": "The cloud-native way: Kubernetes, CPU only",
    "tags": ["Free", "About 1 hour 30 minutes", "Docker Desktop, no GPU in the cluster"],
    "why": (
        "Customers in the cloud run NIM on [[Kubernetes]]: the [[GPU Operator]] makes GPU nodes usable, the [[NIM Operator]] turns a short NIMService into a "
        "Deployment, a Service, storage for the weights and, when scaling is on, an autoscaler, and requests reach replicas through a Service or a smarter router.\n\n"
        "The original lab does this on a rented GPU node. Here the whole cluster runs on your PC in Docker with [[kind]], and without a GPU: "
        "the mock LLM server from Lab 1 stands in for a NIM, so you can deploy it, scale it and benchmark it the cloud-native way. "
        "The NIM Operator itself runs for real, and you'll see exactly what a NIMService becomes and why it waits for a GPU node. "
        "That turns 'I've read about Kubernetes' into 'I've done it'."
    ),
    "rateLimitRpm": 0,
    "params": [
        {"id": "kind_version", "label": "kind version", "default": "v0.33.0", "help": "Checked against its published SHA-256 before it's installed."},
        {"id": "helm_version", "label": "Helm version", "default": "v4.3.3", "help": "Helm 4. Checked against its published SHA-256."},
        {"id": "kubectl_version", "label": "kubectl version", "default": "v1.37.0", "help": "Installed only when no kubectl is found (on Linux; Docker Desktop brings one on Windows). Checked against its published SHA-256. Keep it within one minor version of kind's node, v1.37."},
        {"id": "cluster", "label": "Cluster name", "default": "inferencelabs"},
        {"id": "port", "label": "Cluster port in WSL", "default": "8090", "help": "Set in content/k8s/kind.yaml: change it there too."},
        {"id": "users", "label": "Users at once", "default": "16"},
        {"id": "requests", "label": "Requests per run", "default": "160"},
        {"id": "gpu_operator_version", "label": "GPU Operator chart", "default": "v26.7.3"},
        {"id": "nim_operator_version", "label": "NIM Operator chart", "default": "3.1.4"},
    ],
    "sections": [
        {
            "title": "A cluster on your PC",
            "intro": "kind runs a whole Kubernetes node as one Docker container. It needs Docker Desktop (Setup checks it, and so does Lab 5's station 3) and about 1 GB of disk for the node image, on C: where Docker keeps its data.",
            "steps": [
                {
                    "id": "tools",
                    "title": "Install kind and Helm (and kubectl if missing)",
                    "kind": "setup",
                    "explain": "Single-file programs into ~/.local/bin, each downloaded into a private temporary folder (removed when the step ends) and checked against its published SHA-256 before it's installed. On Windows, kubectl comes with Docker Desktop's WSL integration (while Docker Desktop runs); on Linux, the step installs it too when none is found.",
                    "watch": "'OK' after each checksum, then three versions.",
                    "command": (
                        "mkdir -p ~/.local/bin\n"
                        "T=$(mktemp -d); trap 'rm -rf -- \"$T\"' EXIT\n"
                        "test -x ~/.local/bin/kind || { curl -fsSL --retry 3 --connect-timeout 20 -o \"$T/kind\" https://kind.sigs.k8s.io/dl/{{kind_version}}/kind-linux-amd64 && "
                        "curl -fsSL --retry 3 --connect-timeout 20 https://kind.sigs.k8s.io/dl/{{kind_version}}/kind-linux-amd64.sha256sum | awk '{ print $1 \"  kind\" }' | (cd \"$T\" && sha256sum -c) && "
                        "install -m 755 \"$T/kind\" ~/.local/bin/kind; }\n"
                        "test -x ~/.local/bin/helm || { curl -fsSL --retry 3 --connect-timeout 20 -o \"$T/helm.tgz\" https://get.helm.sh/helm-{{helm_version}}-linux-amd64.tar.gz && "
                        "curl -fsSL --retry 3 --connect-timeout 20 https://get.helm.sh/helm-{{helm_version}}-linux-amd64.tar.gz.sha256sum | awk '{ print $1 \"  helm.tgz\" }' | (cd \"$T\" && sha256sum -c) && "
                        "tar -xzf \"$T/helm.tgz\" -C \"$T\" linux-amd64/helm && install -m 755 \"$T/linux-amd64/helm\" ~/.local/bin/helm; }\n"
                        "command -v kubectl >/dev/null || grep -qi microsoft /proc/version || { curl -fsSL --retry 3 --connect-timeout 20 -o \"$T/kubectl\" https://dl.k8s.io/release/{{kubectl_version}}/bin/linux/amd64/kubectl && "
                        "curl -fsSL --retry 3 --connect-timeout 20 https://dl.k8s.io/release/{{kubectl_version}}/bin/linux/amd64/kubectl.sha256 | awk '{ print $1 \"  kubectl\" }' | (cd \"$T\" && sha256sum -c) && "
                        "install -m 755 \"$T/kubectl\" ~/.local/bin/kubectl; }\n"
                        "kind version\n"
                        "helm version --short\n"
                        "kubectl version --client"),
                    "annotations": {
                        "mkdir": "Make a folder.",
                        "-p ~/.local/bin": "-p: no error if it exists. ~/.local/bin is on the app's PATH, like uv's.",
                        "T=$(mktemp": "Make a fresh, private temporary folder for the downloads…",
                        "-d)": "…(-d: a folder) and keep its name in T.",
                        "trap": "When the step ends, however it ends (EXIT), run…",
                        "'rm -rf -- \"$T\"'": "…this: remove the temporary folder and every download in it.",
                        "EXIT": "The step's end, whether it finished or stopped at an error.",
                        "test": "Check a condition.",
                        "-x ~/.local/bin/kind": "Is kind installed already? Then skip the braces.",
                        "-x ~/.local/bin/helm": "Is Helm installed already?",
                        "||": "Run what follows only if the test failed.",
                        "curl": "Download.",
                        "-o \"$T/kind\"": "Save the download in the temporary folder.",
                        "https://kind.sigs.k8s.io/dl/{{kind_version}}/kind-linux-amd64": "kind's official download for Linux on x86-64.",
                        "-fsSL": "-f fail on HTTP errors, -s silent, -S but show errors, -L follow redirects.",
                        "--retry 3": "Try again up to three times if a download fails: WSL's connections to GitHub, where kind's link leads, sometimes reset.",
                        "--connect-timeout 20": "Give up on a connection attempt after 20 seconds, then retry, instead of waiting minutes.",
                        "https://kind.sigs.k8s.io/dl/{{kind_version}}/kind-linux-amd64.sha256sum": "Download the SHA-256 the kind project publishes for that file, and pass it on.",
                        "awk": "Rewrite the checksum line to name the file we downloaded.",
                        "'{ print $1 \"  kind\" }'": "Print the hash, two spaces, and the file's name in the temporary folder: the format sha256sum -c reads.",
                        "'{ print $1 \"  helm.tgz\" }'": "The same for Helm's archive.",
                        "'{ print $1 \"  kubectl\" }'": "The same for kubectl.",
                        "(cd": "In a subshell, go into…",
                        "\"$T\"": "…the temporary folder,",
                        "sha256sum": "Compute SHA-256 hashes.",
                        "-c)": "…and check there: hash the named file and compare. Prints OK, or fails and stops the install.",
                        "&&": "Run the next command only if the previous one succeeded.",
                        "install": "Copy a file and set its permissions in one go.",
                        "-m 755": "Executable by you, readable by everyone.",
                        "\"$T/kind\"": "The checked download.",
                        "~/.local/bin/kind": "Where it goes.",
                        "-o \"$T/helm.tgz\"": "Save the download in the temporary folder.",
                        "https://get.helm.sh/helm-{{helm_version}}-linux-amd64.tar.gz": "Helm's official release archive.",
                        "https://get.helm.sh/helm-{{helm_version}}-linux-amd64.tar.gz.sha256sum": "Download Helm's published SHA-256 for that archive.",
                        "tar": "Unpack an archive.",
                        "-xzf \"$T/helm.tgz\"": "-x extract, -z it's gzipped, -f from this file.",
                        "-C \"$T\"": "Into the temporary folder.",
                        "linux-amd64/helm": "Only the helm program from the archive.",
                        "\"$T/linux-amd64/helm\"": "The unpacked program.",
                        "~/.local/bin/helm": "Where it goes.",
                        "command": "Ask the shell about a command…",
                        "-v": "…whether the command after it (kubectl) is on the PATH: Docker Desktop's, or one you installed. If it is, the rest of the line is skipped.",
                        ">/dev/null": "Don't print where it was found.",
                        "grep": "Search text: here, is this WSL?",
                        "-qi microsoft": "Quietly, in any case: does the kernel's version string name Microsoft? In WSL, kubectl comes from Docker Desktop, so nothing is downloaded: start Docker Desktop instead.",
                        "/proc/version": "The running kernel's version string.",
                        "-o \"$T/kubectl\"": "Save the download in the temporary folder.",
                        "https://dl.k8s.io/release/{{kubectl_version}}/bin/linux/amd64/kubectl": "Kubernetes' official kubectl for Linux on x86-64.",
                        "https://dl.k8s.io/release/{{kubectl_version}}/bin/linux/amd64/kubectl.sha256": "Its published SHA-256 (the hash alone).",
                        "\"$T/kubectl\"": "The checked download.",
                        "~/.local/bin/kubectl": "Where it goes.",
                        "kind": "kind's command.",
                        "version": "Print the version.",
                        "helm": "Helm's command.",
                        "--short": "Just the version number.",
                        "kubectl": "Kubernetes' command-line client.",
                        "--client": "Only kubectl's own version: there's no cluster yet.",
                    },
                    "bubbles": [
                        {"pattern": "^(kind|helm\\.tgz|kubectl): OK", "kind": "success", "title": "Checksum OK: {1}", "text": "The file is byte for byte what the project published."},
                        {"pattern": "FAILED", "kind": "error", "title": "Checksum mismatch", "text": "The download isn't what was published. Nothing was installed; run the step again."},
                        {"pattern": "kind (v[\\d.]+)", "kind": "info", "title": "kind {1}", "text": "Ready."},
                        {"pattern": "^v4\\.[\\d.]+", "kind": "info", "title": "Helm 4", "text": "Ready."},
                        {"pattern": "Client Version: (v[\\d.]+)", "kind": "info", "title": "kubectl {1}", "text": "Ready: Docker Desktop's on Windows, or the one this step installed."},
                        {"pattern": "kubectl: command not found", "kind": "error", "title": "No kubectl", "text": "On Windows, start Docker Desktop with its WSL integration on for Ubuntu (Settings, Resources, WSL integration): it brings kubectl. With Docker Engine inside WSL instead, install kubectl yourself (kubernetes.io, Install kubectl on Linux). On Linux, its download above failed. Then run again."},
                    ],
                },
                {
                    "id": "cluster",
                    "title": "Create the cluster",
                    "kind": "setup",
                    "explain": "One Kubernetes node in a Docker container, with the cluster's port 30080 mapped to 127.0.0.1:{{port}} in WSL (content/k8s/kind.yaml). The first time, Docker pulls the node image, about 1 GB.",
                    "watch": "kind's checklist, then the node Ready.",
                    "after": "kubectl now talks to this cluster: kind set the context kind-{{cluster}} in ~/.kube/config.",
                    "command": ("mkdir -p ~/.kube\n"
                                "C=$(kubectl config current-context 2>/dev/null || true)\n"
                                "[ \"$C\" = kind-{{cluster}} ] || echo \"$C\" > ~/.kube/il-prev-context\n"
                                "kind get clusters 2>/dev/null | grep -x {{cluster}} > /dev/null || kind create cluster --name {{cluster}} --config content/k8s/kind.yaml --wait 180s\n"
                                "kubectl config use-context kind-{{cluster}}\n"
                                "kubectl get nodes -o wide"),
                    "annotations": {
                        "kind": "kind's command.",
                        "get": "List.",
                        "clusters": "kind clusters on this machine.",
                        "2>/dev/null": "Hide the message when there are none.",
                        "-x {{cluster}}": "grep -x: the whole line must match. Is there a cluster with exactly this name? Then skip creating it.",
                        ">": "Discard grep's output; only whether it found the name matters.",
                        "/dev/null": "Nowhere. (Not grep -q: it stops at the first match, and under the app's pipefail that can fail the line while kind is still writing.)",
                        "mkdir": "Make a folder.",
                        "-p ~/.kube": "kubectl's settings folder, if it doesn't exist yet.",
                        "C=$(kubectl": "Remember which cluster kubectl talks to now, so step 13 can switch back after deleting this one.",
                        "current-context": "The context in use (empty if none).",
                        "true)": "No context is fine too.",
                        "[": "Test a condition.",
                        "\"$C\"": "The current context…",
                        "=": "…is…",
                        "]": "End of the test.",
                        "echo": "Print.",
                        "~/.kube/il-prev-context": "A note of the previous context, unless it's already this lab's cluster (a rerun).",
                        "||": "Create it only if it doesn't exist.",
                        "create": "Create.",
                        "cluster": "A cluster.",
                        "--name {{cluster}}": "Its name.",
                        "--config content/k8s/kind.yaml": "One control-plane node, with the port mapping that makes the cluster reachable from WSL.",
                        "--wait 180s": "Wait until the node is Ready.",
                        "kubectl": "Kubernetes' client.",
                        "config": "Change kubectl's settings.",
                        "use-context": "Talk to this cluster from now on.",
                        "kind-{{cluster}}": "The context kind created.",
                        "nodes": "The cluster's machines: here one container.",
                        "-o wide": "More columns: its IP, OS and kernel (your WSL kernel: the node is a container, not a VM).",
                    },
                    "bubbles": [
                        {"pattern": "Ensuring node image \\(([^)]+)\\)", "kind": "info", "title": "Node image {1}", "text": "Pulled once, about 1 GB."},
                        {"pattern": "Ready after (\\S+)", "kind": "success", "title": "Control plane ready in {1}", "text": "API server, scheduler, controllers and etcd, all in one container."},
                        {"pattern": "Switched to context \"([^\"]+)\"", "kind": "info", "title": "kubectl → {1}", "text": "Every kubectl command now goes to this cluster."},
                        {"pattern": "\\s(v1\\.\\d+\\.\\d+)\\s", "kind": "info", "title": "Kubernetes {1}", "text": "The node's version."},
                        {"pattern": "address already in use", "kind": "error", "title": "Port {{port}} taken", "text": "Something on your PC uses it. Change hostPort in content/k8s/kind.yaml and the port parameter."},
                        {"pattern": "Cannot connect to the Docker daemon", "kind": "error", "title": "Docker isn't running", "text": "Start Docker Desktop, then run again."},
                    ],
                },
                {
                    "id": "deploy",
                    "title": "Deploy the mock server",
                    "kind": "local",
                    "explain": "Read content/k8s/mock-llm.yaml first: a Deployment of 2 replicas with a readiness probe on /health, and a NodePort Service in front. The server's code goes in as a ConfigMap, so the image is plain python:3.12-slim.",
                    "watch": "The rollout reaching 2 of 2, then both pods Ready and both IPs in the Service's endpoints.",
                    "after": "The endpoints list is what the Service balances across. A pod appears there only once its readiness probe passes: a NIM's passes only once its model is loaded.",
                    "command": ("kubectl create configmap mock-llm --from-file=tools/mock_llm_server.py --dry-run=client -o yaml | kubectl apply -f -\n"
                                "kubectl apply -f content/k8s/mock-llm.yaml\n"
                                "kubectl rollout status deployment/mock-llm --timeout=180s\n"
                                "kubectl get pods -o wide\n"
                                "kubectl get endpointslices -l kubernetes.io/service-name=mock-llm"),
                    "annotations": {
                        "kubectl": "Kubernetes' client.",
                        "create": "Create an object.",
                        "configmap": "A ConfigMap: files or settings that pods mount.",
                        "mock-llm": "Its name.",
                        "--from-file tools/mock_llm_server.py": "Put the mock server's source file in it.",
                        "--dry-run client": "Don't create anything yet, only build the object…",
                        "-o yaml": "…and print it as YAML.",
                        "|": "Pipe it into the next command.",
                        "apply": "Make the cluster match the given YAML: create, or update what changed. Rerunning is safe.",
                        "-f": "-f: the YAML to apply.",
                        "-": "- means: read it from the pipe.",
                        "content/k8s/mock-llm.yaml": "The Deployment and the Service, in the repo.",
                        "rollout": "Watch a Deployment's update.",
                        "status": "Wait until every replica is updated and ready.",
                        "deployment/mock-llm": "This Deployment.",
                        "--timeout 180s": "Give up after 3 minutes: the first time, the node pulls python:3.12-slim.",
                        "get": "List.",
                        "pods": "The running containers' pods.",
                        "-o wide": "With their IPs and node.",
                        "endpointslices": "The pod IPs a Service currently sends traffic to.",
                        "-l kubernetes.io/service-name=mock-llm": "Only those of the mock-llm Service.",
                    },
                    "bubbles": [
                        {"pattern": "deployment.apps/mock-llm (created|configured|unchanged)", "kind": "info", "title": "Deployment {1}", "text": "The Deployment controller now creates a ReplicaSet, which creates the pods."},
                        {"pattern": "successfully rolled out", "kind": "success", "title": "Rolled out", "text": "Every replica passed its readiness probe."},
                        {"pattern": "(\\d+\\.\\d+\\.\\d+\\.\\d+,\\d+\\.\\d+\\.\\d+\\.\\d+\\S*)", "kind": "insight", "title": "Endpoints: {1}", "text": "The pods the Service balances across."},
                        {"pattern": "ImagePullBackOff|ErrImagePull", "kind": "error", "title": "Image pull failed", "text": "The node couldn't pull python:3.12-slim. Check your connection, then run again."},
                    ],
                },
                {
                    "id": "smoke",
                    "title": "Call it through the Service",
                    "kind": "local",
                    "explain": "The same OpenAI API as every server in these labs, now behind Kubernetes: WSL → kind's port mapping → NodePort → the Service → a pod.",
                    "watch": "A model list and an 8-token answer of mock words.",
                    "command": ("curl -s http://127.0.0.1:{{port}}/v1/models; echo\n"
                                "curl -s http://127.0.0.1:{{port}}/v1/chat/completions -H 'Content-Type: application/json' "
                                "-d '{\"model\":\"mock-llm\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}],\"max_tokens\":8}'"),
                    "annotations": {
                        "curl": "Send an HTTP request.",
                        "-s": "Silent: no progress bar.",
                        ";": "Then, on the same line…",
                        "echo": "…print a line break, so the next answer starts on its own line.",
                        "http://127.0.0.1:{{port}}/v1/models": "Which models this endpoint serves.",
                        "http://127.0.0.1:{{port}}/v1/chat/completions": "The chat endpoint.",
                        "-H 'Content-Type: application/json'": "The body is JSON.",
                        "-d '{\"model\":\"mock-llm\",\"messages\":[{\"role\":\"user\",\"content\":\"hi\"}],\"max_tokens\":8}'": "One message, at most 8 tokens back.",
                    },
                    "bubbles": [
                        {"pattern": "\"id\": \"mock-llm\"", "kind": "success", "title": "The Service answers", "text": "Through four hops, in a few milliseconds."},
                        {"pattern": "\"completion_tokens\": (\\d+)", "kind": "info", "title": "{1} tokens back", "text": "Mock words, real API."},
                        {"pattern": "Connection refused|Failed to connect", "kind": "error", "title": "Nothing listening", "text": "Is the cluster running (step 2), with the port mapping from content/k8s/kind.yaml?"},
                    ],
                },
                {
                    "id": "bench2",
                    "aiperf": True,
                    "title": "Benchmark 2 replicas",
                    "kind": "local",
                    "where": "mock",
                    "explain": "Each mock replica behaves like one GPU: 8 ms per token alone, 8% slower for each extra request in its batch. With {{users}} users over 2 pods, predict ITL: 8 ms × (1 + 0.08 × 7) ≈ 12.5 ms.",
                    "watch": "AIPerf's results, then how many requests each pod got.",
                    "command": bench9(),
                    "annotations": BENCH9_ANN,
                    "bubbles": POD_BUBBLES,
                },
                {
                    "id": "scale",
                    "title": "Scale to 4 replicas",
                    "kind": "local",
                    "explain": "One command: Kubernetes starts two more pods, waits for their readiness probes, then adds them to the Service. This is what an autoscaler (an [[HPA]]) does for you, on a metric.",
                    "watch": "3 of 4, then 4 of 4.",
                    "after": "An autoscaler would scale on queue depth or latency, not GPU utilisation: a GPU looks busy whether latency is fine or terrible. And a NIM replica takes minutes to pull its image and weights, so scale before you need it.",
                    "command": ("kubectl scale deployment/mock-llm --replicas=4\n"
                                "kubectl rollout status deployment/mock-llm --timeout=120s\n"
                                "kubectl get pods -o wide"),
                    "annotations": {
                        "kubectl": "Kubernetes' client.",
                        "scale": "Change the replica count.",
                        "deployment/mock-llm": "This Deployment.",
                        "--replicas 4": "Four pods: four 'GPUs'.",
                        "rollout": "Watch the change.",
                        "status": "Wait until all four are ready.",
                        "--timeout 120s": "Give up after 2 minutes.",
                        "get": "List.",
                        "pods": "The pods.",
                        "-o wide": "With their IPs.",
                    },
                    "bubbles": [
                        {"pattern": "deployment.apps/mock-llm scaled", "kind": "info", "title": "Scaled", "text": "Two new pods are starting; they get traffic only once ready."},
                        {"pattern": "successfully rolled out", "kind": "success", "title": "4 replicas ready", "text": "Now benchmark again."},
                    ],
                },
                {
                    "id": "bench4",
                    "aiperf": True,
                    "title": "Benchmark 4 replicas",
                    "kind": "local",
                    "where": "mock",
                    "explain": "The same benchmark. If the split were even, 4 users per pod: 8 ms × (1 + 0.08 × 3) ≈ 9.9 ms. Predict the busiest pod's share too: an even split is 25%.",
                    "watch": "The per-pod split.",
                    "after": "The split is uneven, and ITL lands above 9.9 ms: the busiest pod sets the pace for its users. A Service picks a pod per connection, and AIPerf, like most clients, reuses its connections. That's why LLM serving puts a router in front that balances per request on load and cache (Dynamo's KV-aware router, which Lab 7 simulates, or the Gateway API Inference Extension).",
                    "command": bench9(),
                    "annotations": BENCH9_ANN,
                    "bubbles": POD_BUBBLES,
                },
            ],
        },
        {
            "title": "NVIDIA's operators",
            "intro": "On a GPU cluster, two Helm charts do the heavy lifting. You render the [[GPU Operator]] to read what it would install, and install the [[NIM Operator]] for real: it's only a controller, so it runs without a GPU.",
            "steps": [
                {
                    "id": "helm-repo",
                    "title": "Add NVIDIA's Helm repository",
                    "kind": "setup",
                    "explain": "NVIDIA publishes its charts on NGC. Adding the repository downloads its index: every chart and version.",
                    "watch": "The two charts with their versions.",
                    "command": ("export GODEBUG=tlsmlkem=0\n"
                                "timeout 120 helm repo add nvidia https://helm.ngc.nvidia.com/nvidia --force-update || { echo \"helm stopped (exit $?): no answer from NGC in time\"; exit 1; }\n"
                                "timeout 120 helm repo update nvidia || { echo \"helm stopped (exit $?): no answer from NGC in time\"; exit 1; }\n"
                                "helm search repo nvidia/gpu-operator\n"
                                "helm search repo nvidia/k8s-nim-operator"),
                    "annotations": {
                        "timeout": "Give up after the given seconds instead of hanging.",
                        "120": "Two minutes.",
                        "export": "Set for this step's commands.",
                        "GODEBUG=tlsmlkem=0": "Helm is written in Go, whose TLS handshake now offers a post-quantum key exchange by default. That makes the first packet too big for networks that drop large packets, WSL's on this PC included, and Helm then hangs. This turns it off for Helm.",
                        "\"helm stopped (exit $?): no answer from NGC in time\"": "Said when helm fails or the timeout ends it ($? is its exit code; 124 means the time ran out).",
                        "1": "exit 1: the step fails, with the reason above.",
                        "helm": "Helm, Kubernetes' package manager.",
                        "repo": "Manage chart repositories.",
                        "add": "Add one.",
                        "nvidia": "The name to refer to it by: nvidia/<chart>.",
                        "https://helm.ngc.nvidia.com/nvidia": "NVIDIA's public chart repository on NGC.",
                        "--force-update": "Rerunning is safe.",
                        "update": "Download the latest index.",
                        "search": "Find charts.",
                        "nvidia/gpu-operator": "The GPU Operator chart.",
                        "nvidia/k8s-nim-operator": "The NIM Operator chart.",
                    },
                    "bubbles": [
                        {"pattern": "\"nvidia\" has been added", "kind": "success", "title": "Repository added", "text": "Charts are now nvidia/<name>."},
                        {"pattern": "nvidia/gpu-operator\\s+(v?[\\d.]+)", "kind": "info", "title": "GPU Operator {1}", "text": "The latest chart."},
                        {"pattern": "nvidia/k8s-nim-operator\\s+(v?[\\d.]+)", "kind": "info", "title": "NIM Operator {1}", "text": "The latest chart."},
                        {"pattern": "(?i)failed to (fetch|update)|context deadline|connection reset|helm stopped", "kind": "error", "title": "Couldn't reach NGC",
                         "text": "Run it again. If Helm keeps hanging while curl works, WSL's network is dropping large packets: wsl --shutdown in PowerShell often fixes it; see the app's notes."},
                    ],
                },
                {
                    "id": "gpu-op",
                    "title": "Read what the GPU Operator installs",
                    "kind": "local",
                    "explain": "helm template renders a chart's manifests without installing anything. Installing it here would only wait for a GPU node that never comes.",
                    "watch": "The object kinds, then the components the ClusterPolicy manages.",
                    "after": "The operator itself is a Deployment. The ClusterPolicy tells it what to run on every GPU node, each as a DaemonSet: the driver, the container toolkit, the device plugin (which advertises nvidia.com/gpu to the scheduler), DCGM and its exporter for monitoring, GPU feature discovery, the MIG manager, and validators.",
                    "command": ("export GODEBUG=tlsmlkem=0\n"
                                "timeout 300 helm template gpu-operator nvidia/gpu-operator --version {{gpu_operator_version}} -n gpu-operator > {{run_dir}}/gpu-operator.yaml || { echo \"helm stopped (exit $?): no answer from NGC in time\"; exit 1; }\n"
                                "grep -E '^kind:' {{run_dir}}/gpu-operator.yaml | sort | uniq -c\n"
                                "echo 'ClusterPolicy components:'\n"
                                "grep -oE '^  (driver|toolkit|devicePlugin|dcgm|dcgmExporter|gfd|migManager|nodeStatusExporter|validator|gdrcopy|cdi):' {{run_dir}}/gpu-operator.yaml | tr -d ' :' | tr '\\n' ' '"),
                    "annotations": {
                        "timeout": "Give up after the given seconds.",
                        "300": "Five minutes: it downloads the chart first.",
                        "GODEBUG=tlsmlkem=0": "Keeps Helm's TLS handshake small enough for WSL's network, as in step 8.",
                        "\"helm stopped (exit $?): no answer from NGC in time\"": "Said when helm fails or the timeout ends it (exit code 124).",
                        "helm": "Helm.",
                        "template": "Render the chart's manifests locally and print them; install nothing.",
                        "gpu-operator": "The release name.",
                        "nvidia/gpu-operator": "The chart.",
                        "--version": "The chart version: pinned to the one this lab was tested with.",
                        "-n gpu-operator": "The namespace it would go into.",
                        ">": "Save to a file.",
                        "{{run_dir}}/gpu-operator.yaml": "The rendered manifests, saved with the run: open it to read them all.",
                        "||": "If Helm failed (no network, say), stop here.",
                        "1": "exit 1: the step fails.",
                        "grep": "Search lines.",
                        "-E '^kind:'": "Lines that start a manifest's kind.",
                        "sort": "Sort them.",
                        "uniq": "uniq -c: count each kind.",
                        "-c": "Count.",
                        "|": "Pipe into the next command.",
                        "echo": "Print a heading.",
                        "'ClusterPolicy components:'": "The heading.",
                        "-oE '^  (driver|toolkit|devicePlugin|dcgm|dcgmExporter|gfd|migManager|nodeStatusExporter|validator|gdrcopy|cdi):'": "The ClusterPolicy's top-level sections, one per component the operator manages.",
                        "tr": "Translate characters.",
                        "-d ' :'": "Delete spaces and colons.",
                        "'\\n'": "Every line break…",
                        "' '": "…becomes a space: one line.",
                    },
                    "bubbles": [
                        {"pattern": "(\\d+) kind: ClusterPolicy", "kind": "insight", "title": "One ClusterPolicy", "text": "The operator's whole configuration: what to run on GPU nodes, and how."},
                        {"pattern": "(\\d+) kind: Deployment", "kind": "info", "title": "{1} Deployments", "text": "The operator, and Node Feature Discovery, which labels nodes that have NVIDIA GPUs."},
                        {"pattern": "driver toolkit devicePlugin", "kind": "success", "title": "Driver, toolkit, device plugin…", "text": "Everything a bare node needs to run GPU containers, installed and upgraded by the operator."},
                    ],
                },
                {
                    "id": "nim-op",
                    "title": "Install the NIM Operator",
                    "kind": "local",
                    "explain": "A real install: the operator is a controller pod that watches for NIMService and NIMCache objects. It needs no GPU itself.",
                    "watch": "STATUS: deployed, the operator pod Running, then the resource types it added and the fields of a NIMService.",
                    "after": "Those fields are the NIM Operator's whole interface: image, authSecret, storage (a PVC or a NIMCache), replicas, resources, expose, scale (an HPA) and the probes.",
                    "command": ("export GODEBUG=tlsmlkem=0\n"
                                "timeout 600 helm upgrade --install nim-operator nvidia/k8s-nim-operator --version {{nim_operator_version}} -n nim-operator --create-namespace --wait --timeout 8m || { echo \"helm stopped (exit $?): no answer from NGC in time\"; exit 1; }\n"
                                "kubectl get pods -n nim-operator\n"
                                "kubectl api-resources --api-group=apps.nvidia.com\n"
                                "kubectl explain nimservice.spec | sed -n '/FIELDS:/,$p' | grep -E '^  [a-zA-Z]+' | cut -c1-60"),
                    "annotations": {
                        "GODEBUG=tlsmlkem=0": "Keeps Helm's TLS handshake small enough for WSL's network, as in step 8.",
                        "\"helm stopped (exit $?): no answer from NGC in time\"": "Said when helm fails or the timeout ends it (exit code 124).",
                        "timeout": "Give up after the given seconds.",
                        "600": "Ten minutes.",
                        "helm": "Helm.",
                        "upgrade": "Install or upgrade a release…",
                        "--install nim-operator": "…installing it if it isn't there, as a release named nim-operator. Rerunning is safe.",
                        "nvidia/k8s-nim-operator": "The chart.",
                        "--version": "The chart version: pinned to the one this lab was tested with.",
                        "-n nim-operator": "Its namespace.",
                        "--create-namespace": "Create the namespace if needed.",
                        "--wait": "Wait until its pods are ready.",
                        "--timeout 8m": "Helm's own limit for that wait.",
                        "||": "If the install failed, stop here.",
                        "1": "exit 1: the step fails.",
                        "kubectl": "Kubernetes' client.",
                        "get": "List.",
                        "pods": "Pods.",
                        "api-resources": "The kinds of object this cluster understands.",
                        "--api-group apps.nvidia.com": "Only the ones the NIM Operator added.",
                        "explain": "Kubernetes' built-in documentation of any object's fields, from the cluster itself.",
                        "nimservice.spec": "What you can set on a NIMService.",
                        "|": "Pipe into the next command.",
                        "sed": "Stream editor.",
                        "-n '/FIELDS:/,$p'": "Print only from the FIELDS: line to the end.",
                        "grep": "Search lines.",
                        "-E '^  [a-zA-Z]+'": "Only the top-level field names.",
                        "cut": "Cut lines.",
                        "-c1-60": "The first 60 characters.",
                    },
                    "bubbles": [
                        {"pattern": "STATUS: deployed", "kind": "success", "title": "NIM Operator deployed", "text": "Its controller now watches for NIMService and NIMCache objects."},
                        {"pattern": "nimservices\\s+apps\\.nvidia\\.com/(\\S+)", "kind": "insight", "title": "NIMService, {1}", "text": "A new kind of object Kubernetes now accepts: one per NIM deployment."},
                        {"pattern": "nimcaches\\s+apps\\.nvidia\\.com", "kind": "info", "title": "NIMCache", "text": "Pre-downloads a model's weights to a volume, so new replicas start in seconds instead of re-downloading."},
                        {"pattern": "^  scale\\s", "kind": "info", "title": "scale: autoscaling", "text": "An HPA between min and max replicas, on the metrics you choose."},
                    ],
                },
                {
                    "id": "nimservice",
                    "title": "Apply a NIMService, and see it wait",
                    "kind": "local",
                    "explain": "Read content/k8s/nimservice.yaml: 30 lines for a NIM with storage, a Service and autoscaling settings. Predict what happens on a cluster with no GPU.",
                    "watch": "What the operator created, and the scheduler's reason.",
                    "after": "The operator did its job: a Deployment, a Service and a PVC. The pod stays Pending because it asks for nvidia.com/gpu and no node advertises any. On a GPU node, the GPU Operator's device plugin is what makes that resource appear. Delete it with kubectl delete -f content/k8s/nimservice.yaml.",
                    "command": ("kubectl apply -f content/k8s/nimservice.yaml\n"
                                "sleep 20\n"
                                "kubectl get nimservice,deployment,pods,pvc,service -l app.kubernetes.io/name=llama-8b\n"
                                "kubectl get events --field-selector reason=FailedScheduling | tail -3 | cut -c1-200"),
                    "annotations": {
                        "kubectl": "Kubernetes' client.",
                        "apply": "Create or update from YAML.",
                        "-f": "-f: the YAML to apply.",
                        "content/k8s/nimservice.yaml": "The NIMService, in the repo.",
                        "sleep": "Wait…",
                        "20": "…20 seconds, for the operator and the scheduler to act.",
                        "get": "List.",
                        "nimservice,deployment,pods,pvc,service": "Several kinds at once: the NIMService and everything made from it.",
                        "-l app.kubernetes.io/name=llama-8b": "The label the operator puts on what it creates.",
                        "events": "The cluster's recent events.",
                        "--field-selector reason=FailedScheduling": "Only the scheduler's 'can't place this pod' events.",
                        "|": "Pipe into the next command.",
                        "tail": "The last lines.",
                        "-3": "Three.",
                        "cut": "Cut lines.",
                        "-c1-200": "The first 200 characters.",
                    },
                    "bubbles": [
                        {"pattern": "nimservice\\.apps\\.nvidia\\.com/llama-8b (created|configured|unchanged)", "kind": "info", "title": "NIMService {1}", "text": "Now the operator reconciles it."},
                        {"pattern": "deployment\\.apps/llama-8b", "kind": "success", "title": "The operator made a Deployment", "text": "Plus a Service and a PVC, from the 30 lines you applied."},
                        {"pattern": "Insufficient nvidia\\.com/gpu", "kind": "insight", "title": "Pending: no nvidia.com/gpu", "text": "Kubernetes schedules GPUs as a resource. Without the GPU Operator's device plugin on a GPU node, no node has any."},
                    ],
                },
            ],
        },
        {
            "title": "Benchmark from inside the cluster",
            "intro": "In production you benchmark from inside the cluster, next to the servers, so the numbers include no laptop and no VPN. AIPerf has a Kubernetes mode for that.",
            "steps": [
                {
                    "id": "aiperf-kube",
                    "title": "Preflight and generate an in-cluster benchmark",
                    "kind": "local",
                    "explain": "Preflight checks what an in-cluster run needs. Generate writes the manifests for the same benchmark as step 5, aimed at the Service's in-cluster address.",
                    "watch": "Preflight's checklist, then the kinds of object in the generated manifests.",
                    "after": "To run it, you'd install the JobSet controller preflight asks for, then aiperf kube profile with the same options. The point here is what it is: a JobSet of AIPerf pods (nvcr.io/nvidia/aiperf) talking to the Service's DNS name, mock-llm.default.svc.cluster.local.",
                    "command": ("aiperf kube preflight --namespace default 2>&1 | grep -E '✓|✗|!|⊘' | cut -c1-120 || true\n"
                                "aiperf kube generate --no-operator --namespace default --model mock-llm --url http://mock-llm.default.svc.cluster.local "
                                "--endpoint-type chat --streaming --tokenizer builtin --isl 500 --osl 100 --concurrency {{users}} --request-count {{requests}} > {{run_dir}}/aiperf-job.yaml\n"
                                "grep -E '^kind:|image:' {{run_dir}}/aiperf-job.yaml | sort | uniq -c"),
                    "annotations": {
                        "aiperf": "AIPerf.",
                        "kube": "Its Kubernetes commands.",
                        "preflight": "Check the cluster can run an AIPerf benchmark: connectivity, permissions, required controllers, resources, DNS.",
                        "--namespace default": "Where the benchmark would run, next to the mock server.",
                        "2>&1": "Include messages sent to stderr.",
                        "|": "Pipe into the next command.",
                        "grep": "Search lines.",
                        "-E '✓|✗|!|⊘'": "Only the result lines: passed, failed, warning, skipped.",
                        "cut": "Cut lines.",
                        "-c1-120": "The first 120 characters.",
                        "||": "Continue even if preflight reports failures.",
                        "true": "A command that always succeeds.",
                        "generate": "Write the Kubernetes manifests for a benchmark, without running it.",
                        "--no-operator": "Plain manifests (RBAC, a ConfigMap, a JobSet) rather than a custom resource for AIPerf's operator.",
                        "--model mock-llm": "The model name.",
                        "--url http://mock-llm.default.svc.cluster.local": "The Service's DNS name inside the cluster: service.namespace.svc.cluster.local.",
                        "--endpoint-type chat": "OpenAI chat completions.",
                        "--streaming": "Stream tokens, to measure TTFT and ITL.",
                        "--tokenizer builtin": "AIPerf's own tokenizer.",
                        "--isl 500": "500 tokens in.",
                        "--osl 100": "100 tokens out.",
                        "--concurrency {{users}}": "{{users}} at once.",
                        "--request-count {{requests}}": "Requests measured.",
                        ">": "Save to a file.",
                        "{{run_dir}}/aiperf-job.yaml": "The generated manifests, saved with the run.",
                        "-E '^kind:|image:'": "The kinds of object and the images they'd run.",
                        "sort": "Sort.",
                        "uniq": "uniq -c: count each line.",
                        "-c": "Count.",
                    },
                    "bubbles": [
                        {"pattern": "✗ (JobSet [A-Za-z]+)", "kind": "warn", "title": "Missing: {1}", "text": "AIPerf runs a benchmark as a JobSet; the controller is one kubectl apply away, from the kubernetes-sigs/jobset releases."},
                        {"pattern": "✓ DNS Resolution", "kind": "success", "title": "Cluster DNS works", "text": "Pods can reach Services by name."},
                        {"pattern": "kind: JobSet", "kind": "insight", "title": "A JobSet of AIPerf pods", "text": "One controller and workers, scheduled next to the servers."},
                        {"pattern": "image: (nvcr\\.io/nvidia/aiperf:\\S+)", "kind": "info", "title": "{1}", "text": "AIPerf's container image on NGC."},
                    ],
                },
            ],
        },
        {
            "title": "Clean up",
            "intro": "The cluster is one Docker container; deleting it frees its memory and disk.",
            "steps": [
                {
                    "id": "delete",
                    "title": "Delete the cluster",
                    "kind": "local",
                    "optional": True,
                    "explain": "Removes the node container and everything in it, then points kubectl back at the cluster it used before step 2, if there was one. kind and Helm stay installed; step 2 recreates the cluster in about a minute.",
                    "watch": "'Deleted nodes', then which context kubectl uses now.",
                    "command": ("kind delete cluster --name {{cluster}}\n"
                                "P=$(cat ~/.kube/il-prev-context 2>/dev/null || true)\n"
                                "if [ -n \"$P\" ]; then kubectl config use-context \"$P\"; else echo 'No earlier kubectl context to go back to.'; fi\n"
                                "rm -f ~/.kube/il-prev-context"),
                    "annotations": {
                        "P=$(cat": "Read the context step 2 noted down.",
                        "~/.kube/il-prev-context": "Step 2's note of the context kubectl used before.",
                        "2>/dev/null": "No note is fine.",
                        "||": "If there's no note,",
                        "true)": "carry on with an empty value.",
                        "if": "If…",
                        "[": "Test a condition:",
                        "-n \"$P\"": "is there a previous context?",
                        "]": "End of the test.",
                        "then": "Then:",
                        "kubectl": "Kubernetes' client.",
                        "config": "kubectl's settings.",
                        "use-context": "Switch back to it.",
                        "\"$P\"": "The previous context.",
                        "else": "Otherwise:",
                        "echo": "Print.",
                        "'No earlier kubectl context to go back to.'": "kubectl had no context before this lab.",
                        "fi": "End of the if.",
                        "rm": "Remove a file.",
                        "-f": "No error if it's gone.",
                        "kind": "kind's command.",
                        "delete": "Delete.",
                        "cluster": "A cluster.",
                        "--name {{cluster}}": "This one.",
                    },
                    "bubbles": [{"pattern": "Deleted nodes", "kind": "success", "title": "Cluster deleted", "text": "Docker freed its container."}],
                },
            ],
        },
    ],
    "predictions": [
        {"id": "itl2", "step": "bench2", "label": "ITL p50 with 2 replicas (ms)", "metric": "inter_token_latency.p50", "unit": "ms", "hint": "8 × (1 + 0.08 × 7)"},
        {"id": "itl4", "step": "bench4", "label": "ITL p50 with 4 replicas (ms)", "metric": "inter_token_latency.p50", "unit": "ms", "hint": "8 × (1 + 0.08 × 3) if the split is even"},
        {"id": "busy4", "step": "bench4", "label": "Busiest pod's share with 4 replicas (%)", "metric": "file:pods.txt:busiest pod: (\\d+)%", "unit": "%", "hint": "even is 25%"},
    ],
    "values": {
        "t2": {"step": "bench2", "metric": "output_token_throughput.avg"},
        "t4": {"step": "bench4", "metric": "output_token_throughput.avg"},
        "tx": {"op": "ratio", "a": "t4", "b": "t2"},
        "i2": {"step": "bench2", "metric": "inter_token_latency.p50"},
        "i4": {"step": "bench4", "metric": "inter_token_latency.p50"},
        "b2": {"step": "bench2", "metric": "file:pods.txt:busiest pod: (\\d+)%"},
        "b4": {"step": "bench4", "metric": "file:pods.txt:busiest pod: (\\d+)%"},
        "even4": {"const": 25},
        "pending": {"step": "nimservice", "text": "out:(Insufficient nvidia\\.com/gpu)"},
        "dep": {"step": "nimservice", "text": "out:(deployment\\.apps/[\\w.-]+)"},
    },
    "report": [
        {"type": "tiles", "title": "What scaling out did",
         "sub": "The mock server stands in for a NIM, one replica per 'GPU'. The pattern is real; the speeds are the mock's.",
         "tiles": [
             {"label": "Throughput, 4 replicas ÷ 2", "value": "tx", "fmt": "x0.00", "sub": "{=t2:#,0} → {=t4:#,0} tokens/s; twice the pods"},
             {"label": "ITL p50", "value": "i4", "fmt": "0.0", "unit": "ms", "sub": "from {=i2:0.0} ms with 2 replicas"},
             {"label": "Busiest pod, 4 replicas", "value": "b4", "fmt": "0", "unit": "%", "sub": "of the requests; an even split is 25%. With 2 replicas: {=b2:0}%"},
             {"label": "The NIMService", "value": "pending", "sub": "why its pod stayed Pending on a cluster with no GPU node"},
         ]},
        {"type": "compare", "title": "2 replicas against 4",
         "sub": "The same AIPerf benchmark through the Service, {{users}} users.",
         "rows": [{"label": "2 replicas", "step": "bench2"}, {"label": "4 replicas", "step": "bench4"}],
         "cols": [
             {"label": "TTFT p50", "metric": "time_to_first_token.p50", "unit": "ms", "fmt": "0.0"},
             {"label": "ITL p50", "metric": "inter_token_latency.p50", "unit": "ms", "fmt": "0.00"},
             {"label": "tokens/s", "metric": "output_token_throughput.avg", "fmt": "#,0"},
             {"label": "requests/s", "metric": "request_throughput.avg", "fmt": "0.00"},
             {"label": "busiest pod", "metric": "file:pods.txt:busiest pod: (\\d+)%", "unit": "%", "fmt": "0"},
         ],
         "bar": {"label": "Output tokens/s", "metric": "output_token_throughput.avg", "fmt": "#,0"}},
        {"type": "text", "title": "What you'd scale on",
         "text": ("Not GPU utilisation: a GPU looks busy whether latency is fine or terrible. Scale on what the SLO is about: requests waiting "
                  "(vLLM's num_requests_waiting, a NIM's equivalent), or TTFT and ITL against their targets. Expect a new replica to take minutes "
                  "to become ready (pulling the image and the weights), which is why a NIMCache pre-downloads models and why you keep headroom instead of scaling at the last moment.")},
    ],
    "say": ("\"I've deployed the cloud-native pattern end to end on a local kind cluster: a Deployment with readiness probes behind a Service, scaled from 2 to 4 replicas "
            "and benchmarked with AIPerf: {=tx:0.00}× the throughput. The split across pods was uneven, the busiest got {=b4:0}% against an even 25%, because a Service "
            "balances connections, not requests; that's the case for a load-aware router like Dynamo's in front of a NIM fleet. I installed the NIM Operator and applied a NIMService: "
            "it created {=dep}, whose pod stayed Pending with '{=pending}': on a real cluster the GPU Operator's device plugin advertises that resource. "
            "I'd scale on queue depth or TTFT, not GPU utilisation, and pre-cache weights with NIMCache.\""),
    "cannotConclude": [
        "Anything about GPU scheduling, MIG or time-slicing in practice: there's no GPU in this cluster.",
        "A NIM's start-up time: pulling a NIM image and its weights takes minutes; the mock starts in a second.",
        "Production networking: one node, no ingress, no network policies, no multi-node traffic.",
    ],
}

write(lab)
