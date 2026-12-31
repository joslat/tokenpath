"""Lab 5 as nine stations, one layer of the stack at a time (the "Lab 5: your own NIM" workbook).

Each section is a station: the layers it touches, the fundamental behind it, what you should see, a quiz question, and a
prompt for an IDE agent that would walk you through the same station. make_lab5.py builds the verified steps; apply()
regroups them into stations and adds the four steps the workbook has that the first version lacked."""

BW_LINE = "'BEGIN { printf \"%.0f\", mhz * 2 * bits / 8 / 1000 }')"

GPU5 = {
    "id": "gpu5",
    "title": "Your GPU's two numbers: memory and bandwidth",
    "kind": "setup",
    "explain": "Before any software, the hardware budget. Memory decides which models fit; [[memory bandwidth]] decides how fast each token can be. Predict first: how long does one decode step take, at least, for {{model}}? Divide its weight bytes by the bandwidth.",
    "watch": "Free memory, the bandwidth worked out from the memory clock, then the model's real weight size and its decode floor.",
    "after": "Keep two numbers: the bandwidth, and the floor. In station 7 you'll compare the floor with the ITL of one streamed request. Expect 1.5 to 2.5 times the floor: real reads fall short of the peak bandwidth, and each step pays about 1 ms of fixed costs (kernel launches, the scheduler, sampling). Note the file-size trap too: the file is bigger than what the GPU holds, because the output layer is stored twice and used once.",
    "command": (
        "nvidia-smi --query-gpu=name,memory.total,memory.used,driver_version --format=csv | tee {{run_dir}}/gpu.csv\n"
        "MHZ=$(nvidia-smi --query-gpu=clocks.max.memory --format=csv,noheader,nounits)\n"
        "BW=$(awk -v mhz=$MHZ -v bits={{bus_bits}} " + BW_LINE + "\n"
        "echo \"memory bandwidth: $BW GB/s, from $MHZ MHz x 2 transfers x {{bus_bits}}-bit bus / 8\"\n"
        "python3 content/lab5/weights.py {{model}} $BW | tee {{run_dir}}/floor.txt"
    ),
    "annotations": {
        "--query-gpu name,memory.total,memory.used,driver_version": "The card, its memory (total, and in use right now) and the driver version.",
        "--format csv": "Comma-separated, with a header line.",
        "tee": "Show the output here and also save it with the run.",
        "{{run_dir}}/gpu.csv": "Saved with this run.",
        "MHZ=$(nvidia-smi": "Capture the maximum memory clock (MHz) in a variable.",
        "--query-gpu clocks.max.memory": "The memory clock: the bandwidth follows from it.",
        "BW=$(awk": "Work out the bandwidth with awk, a small calculator language, and keep it in a variable.",
        "-v": "awk: set a variable before its program runs.",
        "mhz=$MHZ": "The memory clock nvidia-smi just reported.",
        "bits={{bus_bits}}": "The memory bus width in bits. nvidia-smi doesn't report it: it's on the spec sheet, and it's the parameter above.",
        BW_LINE: "GDDR6 moves two transfers per reported clock on every pin of the bus. ÷ 8 bits per byte, ÷ 1,000 for GB/s. On a 3070: 7,001 × 2 × 256 ÷ 8 ÷ 1,000 = 448 GB/s.",
        "\"memory bandwidth: $BW GB/s, from $MHZ MHz x 2 transfers x {{bus_bits}}-bit bus / 8\"": "The bandwidth, and how it was worked out.",
        "content/lab5/weights.py": "A short script in the repo. It reads the safetensors file headers (8 bytes of length, then JSON listing every tensor's type and shape) and counts the parameters without loading a single weight. Then it divides the bytes by the bandwidth.",
        "$BW": "The bandwidth from the line above.",
        "{{run_dir}}/floor.txt": "Saved with this run.",
    },
    "bubbles": [
        {"pattern": "NVIDIA GeForce (RTX \\d+\\w*), (\\d+) MiB, (\\d+) MiB, ([\\d.]+)", "kind": "info", "title": "{1}: {3} of {2} MiB in use", "text": "Driver {4}. Windows and its apps hold that memory; vLLM can only use what's free when it starts."},
        {"pattern": "memory bandwidth: (\\d+) GB/s", "kind": "insight", "title": "{1} GB/s: your speed limit", "text": "Decode at one user reads every weight once per token, so no model can go faster than its bytes ÷ {1} GB/s."},
        {"pattern": "lm_head\\.weight is in the file too \\(([\\d.]+) GB\\)", "kind": "insight", "title": "{1} GB in the file, not in the GPU", "text": "Small models tie the output layer to the embedding matrix: one matrix used twice. The file stores both copies; the engine keeps one. Divide the file size by the bandwidth and you'd overestimate the floor."},
        {"pattern": "parameters: ([\\d.]+) B, weights in GPU memory: ([\\d.]+) GB", "kind": "metric", "title": "{1} B parameters, {2} GB", "text": "Parameters × 2 bytes in BF16. Station 6's log says what vLLM actually loaded: compare."},
        {"pattern": "decode floor: [\\d.]+ GB / \\d+ GB/s = ([\\d.]+) ms per token, at most (\\d+) tokens/s", "kind": "metric", "title": "Floor: {1} ms per token", "text": "At most {2} tokens/s for one user. Write it down: station 7 measures the real thing."},
        {"pattern": "weights not downloaded yet", "kind": "info", "title": "Model not downloaded yet", "text": "Station 6 downloads it. Run this step again afterwards for the exact floor."},
    ],
}

WSL = {
    "id": "wsl",
    "title": "Is this WSL 2, sharing the Windows driver, or native Linux?",
    "kind": "setup",
    "explain": "NIM and vLLM are Linux software. WSL 2 runs a real Linux kernel beside Windows, and the Windows NVIDIA driver is shared into it: its files appear in Ubuntu under /usr/lib/wsl/lib. So you never install a Linux GPU driver inside WSL. On a Linux machine it's the other way round: NVIDIA's Linux driver serves the GPU directly. Predict first: in WSL, how many Linux NVIDIA driver packages should Ubuntu have?",
    "watch": "In WSL: a kernel name ending in WSL2, the driver's files from Windows, the virtual GPU device, and zero Linux driver packages. On Linux: the GPU's devices and the Linux driver's version.",
    "after": "WSL 1 had no Linux kernel and no GPU. WSL 2's kernel reaches the GPU through a virtual device, /dev/dxg, which the Windows driver serves, and CUDA in Ubuntu uses the libcuda you just saw, mounted from Windows. A Linux driver package would replace those files with ones that look for a physical GPU, and CUDA in WSL would break.",
    "command": (
        "uname -r\n"
        "if grep -q WSL2 /proc/version; then\n"
        "  echo WSL2\n"
        "  ls /usr/lib/wsl/lib | awk 'NR <= 8'\n"
        "  ls -l /dev/dxg\n"
        "  { dpkg -l 'nvidia-driver-*' 2>/dev/null || true; } | awk '/^ii/ { n++ } END { print n + 0, \"Linux NVIDIA driver packages installed (should be 0)\" }'\n"
        "elif grep -qi microsoft /proc/version; then\n"
        "  echo 'not WSL 2: GPU passthrough needs WSL 2'\n"
        "  exit 1\n"
        "else\n"
        "  echo 'native Linux: the Linux NVIDIA driver serves the GPU'\n"
        "  ls -l /dev/nvidia0 /dev/nvidiactl\n"
        "  nvidia-smi --query-gpu=driver_version --format=csv,noheader | sed 's/^/Linux NVIDIA driver /'\n"
        "fi"
    ),
    "annotations": {
        "uname": "Print system information.",
        "-r": "The kernel release. WSL 2's ends in microsoft-standard-WSL2.",
        "if": "Run the block below only when the test after it succeeds.",
        "-q WSL2": "Quietly: only say whether the kernel's version string contains WSL2, a WSL 2 kernel.",
        "/proc/version": "The running kernel's version string.",
        "then": "Start of the WSL 2 block.",
        "WSL2": "Say it's WSL 2.",
        "elif": "Otherwise, if the next test succeeds…",
        "-qi microsoft": "Quietly, in any case: Microsoft's name without WSL2 means WSL 1.",
        "'not WSL 2: GPU passthrough needs WSL 2'": "Shown only on WSL 1.",
        "1": "exit 1: the step fails, since on WSL 1 the GPU can't reach Linux.",
        "else": "Otherwise: a Linux machine, not WSL.",
        "'native Linux: the Linux NVIDIA driver serves the GPU'": "Shown on a Linux machine.",
        "-l /dev/nvidia0": "List the GPU's device files in long format, made by NVIDIA's kernel module: the first GPU…",
        "/dev/nvidiactl": "…and the driver's control device.",
        "--query-gpu driver_version": "Ask only for the driver's version.",
        "--format csv,noheader": "Plain values, no header line.",
        "sed": "Stream editor: edits each line as it passes.",
        "'s/^/Linux NVIDIA driver /'": "Put \"Linux NVIDIA driver\" in front of the version.",
        "fi": "End of the if.",
        "/usr/lib/wsl/lib": "The Windows driver's Linux files, mounted into Ubuntu by WSL: libcuda, libnvidia-ml, nvidia-smi.",
        "'NR <= 8'": "Show the first 8 lines. awk still reads them all, so ls is never cut off mid-write.",
        "-l /dev/dxg": "List the virtual GPU device of WSL 2, in long format: CUDA in Ubuntu reaches the Windows driver through it. The c at the start means a character device.",
        "{": "Group commands, so their combined output goes through one pipe.",
        "dpkg": "Debian's package tool.",
        "-l 'nvidia-driver-*'": "List any Linux NVIDIA driver package.",
        "2>/dev/null": "Hide the 'no packages found' message.",
        "true": "Succeed anyway: no packages is the good answer.",
        "}": "End of the group.",
        "'/^ii/ { n++ } END { print n + 0, \"Linux NVIDIA driver packages installed (should be 0)\" }'": "Count the lines that start with ii (installed), then print the count.",
    },
    "bubbles": [
        {"pattern": "microsoft-standard-WSL2", "kind": "success", "title": "WSL 2", "text": "A real Linux kernel, with the GPU passed through by the Windows driver."},
        {"pattern": "not WSL 2", "kind": "error", "title": "WSL 1", "text": "Convert it in PowerShell: wsl --set-version Ubuntu-24.04 2."},
        {"pattern": "libcuda\\.so", "kind": "insight", "title": "CUDA's driver library, from Windows", "text": "This libcuda is the Windows driver's, mounted in by WSL. Nothing to install in Ubuntu."},
        {"pattern": "/dev/dxg", "kind": "info", "title": "The WSL GPU device", "text": "CUDA calls in Ubuntu go through /dev/dxg to the Windows driver."},
        {"pattern": "^0 Linux NVIDIA driver packages", "kind": "success", "title": "No Linux driver: correct", "text": "Exactly as it should be in WSL."},
        {"pattern": "^[1-9]\\d* Linux NVIDIA driver packages", "kind": "warn", "title": "A Linux NVIDIA driver is installed", "text": "It can break CUDA in WSL. Remove it with apt only if you know it was installed by mistake."},
        {"pattern": "^native Linux", "kind": "success", "title": "Native Linux", "text": "No virtual machine: the Linux NVIDIA driver serves the GPU, and CUDA reaches it through /dev/nvidia*."},
        {"pattern": "^Linux NVIDIA driver ([\\d.]+)", "kind": "info", "title": "Driver {1}", "text": "Its version caps the CUDA version containers can use: a NIM that needs CUDA 13 wants a recent one."},
    ],
}

ACCESS = {
    "id": "access",
    "title": "Check the keys, without printing them",
    "kind": "setup",
    "explain": "NIM images live in NVIDIA's registry, nvcr.io, and models come from Hugging Face. The app passes your Windows keys into WSL as NGC_API_KEY and HF_TOKEN. This step proves they're there and that Hugging Face accepts the token, without the values ever appearing: the token reaches curl through stdin, not the command line. This lab's model, Qwen, is public, so the Hugging Face token is optional here; gated models need it.",
    "watch": "The NGC key's length (about 70), then the Hugging Face token's: 200 if you've set one, or 'not set', which is fine for this lab.",
    "after": "401 means the key itself was refused: wrong or expired, so make a new one. 403 means the key is fine but lacks permission for that thing, such as a gated model whose access is still pending. The NVIDIA key is checked for real by docker login in the next step, and by the Setup page's online check.",
    "command": (
        "echo \"NGC_API_KEY: ${#NGC_API_KEY} characters, HF_TOKEN: ${#HF_TOKEN} characters\"\n"
        "if [ -n \"$HF_TOKEN\" ]; then\n"
        "  printf 'header = \"Authorization: Bearer %s\"\\n' \"$HF_TOKEN\" | curl -s -o /dev/null -w 'Hugging Face token: %{http_code}\\n' -K - https://huggingface.co/api/whoami-v2\n"
        "else echo 'Hugging Face token: not set (fine for this lab)'; fi"
    ),
    "annotations": {
        "\"NGC_API_KEY: ${#NGC_API_KEY} characters, HF_TOKEN: ${#HF_TOKEN} characters\"": "${#VAR} is the length of a variable: the keys themselves never appear.",
        "printf": "Print. It's built into bash, so the token never shows up in a process list.",
        "'header = \"Authorization: Bearer %s\"\\n'": "One line of curl configuration: an Authorization header, with the token put where %s is.",
        "\"$HF_TOKEN\"": "Your Hugging Face token, from the environment.",
        "-o /dev/null": "Throw the answer away: only the status code matters.",
        "-w 'Hugging Face token: %{http_code}\\n'": "After the request, print just the HTTP status code.",
        "-s": "Silent: no progress bar.",
        "-K": "Read more curl options from a file.",
        "-": "The file is stdin, where the header line is waiting.",
        "https://huggingface.co/api/whoami-v2": "Hugging Face's who-am-I endpoint: 200 if the token is valid.",
        "if": "Run the check only when there's a token to check.",
        "[": "The start of a test: [ ... ] is true or false.",
        "-n": "True if the string isn't empty: the token is set.",
        "]": "The end of the test.",
        "then": "What runs when the test is true: the Hugging Face check.",
        "else": "What runs when it's false: no token, which this lab doesn't need.",
        "'Hugging Face token: not set (fine for this lab)'": "The line printed instead when no token is set.",
        "fi": "The end of the if.",
    },
    "bubbles": [
        {"pattern": "NGC_API_KEY: (\\d+) characters, HF_TOKEN: (\\d+) characters", "kind": "success", "title": "Keys: {1} and {2} characters", "text": "NGC_API_KEY must be non-zero, around 70. HF_TOKEN is optional in this lab (Qwen is public): about 37 if you set one."},
        {"pattern": "Hugging Face token: not set", "kind": "info", "title": "No Hugging Face token", "text": "Fine here: this lab's model is public. Gated models, such as Llama, need one."},
        {"pattern": "NGC_API_KEY: 0 characters", "kind": "error", "title": "No NGC key", "text": "Open the Setup page: the app passes your Windows NVIDIA_API_KEY as NGC_API_KEY."},
        {"pattern": "Hugging Face token: 200", "kind": "success", "title": "Hugging Face accepts the token", "text": "200: valid."},
        {"pattern": "Hugging Face token: 401", "kind": "error", "title": "Token refused", "text": "401: wrong or expired. This lab doesn't need it, but gated models do: make a new read token and update the Windows variable."},
        {"pattern": "Hugging Face token: 000", "kind": "error", "title": "No answer from Hugging Face", "text": "A network problem from WSL, not the token. Try again, or run wsl --shutdown once."},
    ],
}

STREAM = {
    "id": "stream",
    "title": "Time the first token, then every token",
    "kind": "local",
    "explain": "The same API, now streaming: the server sends each piece of text as soon as it exists. A short script in the repo times every piece, so you can see the two phases apart. Predict first: how long until the first token, and how long between the others?",
    "watch": "The first piece's time (TTFT), then the steady gap between pieces (ITL).",
    "after": "Between the request and the first token, the server tokenises the prompt, waits for a slot, runs the prefill over all prompt tokens at once, and one decode step: that's TTFT. Every token after it is one decode step: that's ITL. Compare the ITL with station 1's floor: the gap is reads below peak bandwidth plus fixed costs per step; Lab 2's two-model line separates the two. A longer prompt makes TTFT longer and barely changes ITL. Open content/lab5/stream.py to read its 67 lines.",
    "command": "python3 content/lab5/stream.py http://127.0.0.1:{{port}} {{model}}",
    "annotations": {
        "content/lab5/stream.py": "A short script in the repo: one streamed request, timed piece by piece. Open it to read it.",
        "http://127.0.0.1:{{port}}": "Your server, NIM's or vLLM's.",
    },
    "bubbles": [
        {"pattern": "TTFT ([\\d.]+) ms", "kind": "metric", "title": "TTFT {1} ms", "text": "Queue + prefill + the first decode step, plus HTTP."},
        {"pattern": "ITL ([\\d.]+) ms on average over (\\d+) tokens", "kind": "metric", "title": "ITL {1} ms", "text": "One decode step each, over {2} tokens. Compare it with station 1's floor."},
        {"pattern": "(?i)No server answered|Connection refused|URLError", "kind": "error", "title": "No server", "text": "Start a server in station 6 first."},
        {"pattern": "^text: ", "kind": "insight", "title": "Fast is not right", "text": "A 0.6B model writes fluent text that is often wrong: read its answer about the KV cache critically. This step times tokens; it doesn't grade them. Quality is a separate test."},
    ],
}

STACK = [
    {"id": "aiperf", "name": "AIPerf", "desc": "load generator: sends requests, times every token"},
    {"id": "api", "name": "OpenAI API :{{port}}", "desc": "/v1/chat/completions, streaming"},
    {"id": "nim", "name": "NIM container", "desc": "checks the GPU, picks a profile, health"},
    {"id": "eng", "name": "vLLM engine", "desc": "continuous batching, KV cache"},
    {"id": "dock", "name": "Docker + GPU toolkit", "desc": "passes the GPU into containers"},
    {"id": "wsl", "name": "WSL2 Ubuntu", "desc": "a real Linux kernel inside Windows"},
    {"id": "win", "name": "Windows + NVIDIA driver", "desc": "one driver serves Windows and WSL"},
    {"id": "gpu", "name": "GPU memory", "desc": "weights + KV cache + activations"},
]

COACH = (
    "You are \"Coach Kernel\", my lab coach for Lab 5: a NIM on my own PC, benchmarked with AIPerf. I'm a performance engineer learning how LLM "
    "inference works. I learn by doing, so teaching matters more than speed, and I want to enjoy it.\n\n"
    "Machine: Windows with an NVIDIA GPU (the lab was tested on an RTX 3070, 8 GB, 448 GB/s; station 1 works out mine). We use WSL2 (Ubuntu 24.04) and Docker Desktop. If your shell is PowerShell, run Linux "
    "commands with: wsl -d Ubuntu-24.04 -- bash -lc \"<command>\"\n\n"
    "How you teach, at EVERY station:\n"
    "1. Open with one line on where we are: \"Station N of 9, layer X of the stack\". Draw a small ASCII stack (GPU at the bottom, AIPerf on top) and mark the layer we touch.\n"
    "2. Teach the fundamental behind the step in plain words, 5 to 8 lines. Tie it to prefill vs decode, the KV cache, memory bandwidth or batching whenever it fits.\n"
    "3. Ask me to PREDICT one number or outcome before we run anything. Wait for my guess.\n"
    "4. Show the exact command and explain each flag in one line.\n"
    "5. Wait for my \"go\" before you install anything, download a model or image, or use a key.\n"
    "6. Run it. Walk me through the output and point at the one or two lines that matter. Compare with my prediction and explain the gap.\n"
    "7. Ask me one quiz question about the fundamental, the kind a colleague might ask. Wait for my answer, then give a short model answer.\n"
    "8. Give me the one sentence that sums up this step, with our numbers.\n"
    "9. Append the step, my prediction, the measured numbers and that sentence to lab5-results.md in this folder.\n\n"
    "Your style: warm, upbeat and a little nerdy; one short joke per station at most, never when something is failing. Short messages, tables for numbers. "
    "Celebrate each finished station with one line and a running score.\n\n"
    "Hard rules:\n"
    "- Never ask me to paste an API key or token into this chat. My keys are already in the environment as NVIDIA_API_KEY, NGC_API_KEY and HF_TOKEN. "
    "You may print a key's length, or check it works with curl -s -o /dev/null -w '%{http_code}', but never print, echo, cat or log its value, and never "
    "put it on a command line: pipe it on stdin.\n"
    "- Never use sudo, change drivers or uninstall anything without asking me first.\n"
    "- If something fails, stop joking, explain the likely cause, and propose one fix at a time.\n"
    "- When I say \"station N\", do that station. End it with \"Station N done\".\n\n"
    "Start now: introduce yourself in three lines, show the 9 stations as a checklist, and ask if I'm ready for station 1."
)


def station(title, layers, intro, steps, fundamental, see, highlight, fix, quiz, prompt):
    return {"title": title, "layers": layers, "intro": intro, "steps": steps,
            "fundamental": {"title": fundamental[0], "text": fundamental[1]}, "see": see, "highlight": highlight,
            "fix": fix, "quiz": {"q": quiz[0], "a": quiz[1]}, "prompt": prompt}


def apply(lab):
    S = {st["id"]: st for sec in lab["sections"] for st in sec["steps"]}

    S["smoke"]["title"] = "One request, not streamed"
    S["smoke"]["explain"] = ("NIM and vLLM speak the OpenAI API, so any framework that talks to OpenAI talks to this. First one plain request: "
                             "the answer arrives all at once, with its token counts.")

    lab["title"] = "Your own NIM, one layer at a time"
    lab["tags"] = ["Free", "About 2 hours the first time", "Windows + WSL2 + Docker Desktop + an RTX card", "Nine stations"]
    lab["why"] = (
        "You'll stack eight layers, from the NVIDIA driver on Windows up to [[AIPerf]], and push real requests through them. Each station touches one "
        "or two layers: once its steps have run, its layers light up in the stack. Every station teaches the fundamental behind it, asks you to "
        "predict a number first, and ends with a question to check yourself.\n\n"
        "A [[NIM]] is a container with an engine inside: at start it reads your GPU, picks a [[NIM profile]] that fits, or refuses, and then serves "
        "the same OpenAI-compatible API as everything else in these labs. Expect a refusal on this PC: the current model-free NIM is built on CUDA 13.0, "
        "which needs driver 580 or later, and station 5 reads that from the image before you download 11 GB. A refusal is worth seeing: it's how a "
        "container keeps a customer away from a deployment that won't work. The same engine, vLLM, then runs directly, and everything after it is "
        "identical. Want to watch it move? The Observe page shows requests going down this stack and tokens coming back up, live."
    )
    ids = [p["id"] for p in lab["params"]]
    if "bus_bits" not in ids:
        lab["params"].insert(1, {"id": "bus_bits", "label": "Memory bus width (bits)", "default": "256", "gpu": "busBits",
                                 "help": "nvidia-smi doesn't report it, so it comes from the card Setup recognised, or your card's spec sheet. RTX 3070: 256."})
    lab["stack"] = STACK
    lab["coach"] = COACH
    lab["curve"] = {"step": "sweep", "itlSlo": "itl_slo", "ttftSlo": "ttft_slo"}

    lab["sections"] = [
        station("Meet your GPU", ["win", "gpu"],
            "Before any software, the hardware budget. How much memory you have decides which models fit, and memory bandwidth decides how fast each token can be. It's the first question you ask a customer, too.",
            [GPU5],
            ("The roofline and the decode floor", "Decode reads every weight once per token, so the shortest possible time per token is weight bytes ÷ memory bandwidth. At batch one, bandwidth, not FLOPS, sets the speed limit."),
            "name, memory.total [MiB], memory.used [MiB], driver_version\nNVIDIA GeForce RTX 3070, 8192 MiB, 1450 MiB, 560.94\nmemory bandwidth: 448 GB/s, from 7001 MHz x 2 transfers x 256-bit bus / 8\n1 weights file(s), 1.50 GB on disk, 311 tensors in BF16\nlm_head.weight is in the file too (0.31 GB), but tie_word_embeddings is true: ...\nparameters: 0.596 B, weights in GPU memory: 1.19 GB\ndecode floor: 1.19 GB / 448 GB/s = 2.66 ms per token, at most 376 tokens/s for one user",
            "Two numbers to keep: your bandwidth and your floor for this model (448 GB/s and about 2.7 ms on an RTX 3070).",
            "If nvidia-smi isn't found, the Windows NVIDIA driver is missing or too old: install the current Game Ready or Studio driver from nvidia.com and reboot.",
            ("Why does decode at one user depend on memory bandwidth rather than TFLOPS?",
             "Each new token needs one pass over every weight, but only about 2 FLOPs per weight it reads. A GPU can do hundreds of FLOPs in the time it reads one byte, so the maths units wait on memory: time per token ≈ weight bytes ÷ bandwidth. Compute only becomes the limit when one weight read serves many tokens: a big batch, or prefill."),
            "Station 1. Check my GPU with nvidia-smi: name, total and used VRAM, driver version and the CUDA version it reports. Work out the memory bandwidth from the memory clock (an RTX 3070 has a 256-bit bus: 448 GB/s). Count Qwen/Qwen3-0.6B's parameters from its safetensors header, without loading it, and watch for tied embeddings stored twice. Then work out with me how long one decode step takes at minimum (weight bytes divided by bandwidth). Write it as our \"decode floor\" in lab5-results.md."),
        station("A Linux kernel inside Windows", ["wsl"],
            "NIM and vLLM are Linux software. WSL 2 runs a real Linux kernel next to Windows, and the Windows NVIDIA driver is shared into it. So you never install a Linux GPU driver inside WSL.",
            [WSL],
            ("The serving stack", "Where each NVIDIA product sits: the driver and CUDA at the bottom, an engine (TensorRT-LLM, vLLM, SGLang) in the middle, NIM packaging it, Dynamo and Kubernetes above it for scale."),
            "6.6.87.2-microsoft-standard-WSL2\nWSL2\nlibcuda.so  libcuda.so.1  libcuda.so.1.1  libcudadebugger.so.1  libd3d12.so ...\ncrw-rw-rw- 1 root root 10, 125 ... /dev/dxg\n0 Linux NVIDIA driver packages installed (should be 0)",
            "The kernel must say WSL2. WSL 1 has no GPU access at all.",
            "If it says WSL 1, convert it in PowerShell: wsl --set-version Ubuntu-24.04 2. If virtualisation is off, turn it on in the BIOS.",
            ("Why must you never install a Linux NVIDIA driver inside WSL?",
             "WSL 2's GPU support comes from the Windows driver: Windows exposes the GPU to the Linux kernel through a virtual device, /dev/dxg, and mounts the driver's Linux libraries (libcuda, nvidia-smi) into Ubuntu at /usr/lib/wsl/lib. A Linux driver would replace those libraries with ones that look for a physical GPU that isn't there, and CUDA in WSL breaks. One driver, the Windows one, serves both."),
            "Station 2. Check that WSL 2 and Ubuntu 24.04 are installed (wsl -l -v: VERSION must be 2). Then, inside Ubuntu, show me uname -r, ls /usr/lib/wsl/lib and ls -l /dev/dxg, and explain why the GPU shows up there without a Linux driver. Check that no nvidia-driver package is installed in Ubuntu."),
        station("Containers that can see the GPU", ["dock"],
            "NIM ships as a container: model, engine, CUDA libraries and a tested configuration in one image. Docker plus the [[NVIDIA Container Toolkit]] passes the GPU into it. It's the same mechanism a customer's server or a Kubernetes node uses.",
            [S["docker-gpu"], S["disk"]],
            ("What a NIM is", "A container: model, engine, CUDA libraries and tested settings in one image, so the same thing runs on a laptop, a server or a Kubernetes node. The image brings CUDA; the host brings the driver."),
            "name, driver_version, memory.total [MiB]\nNVIDIA GeForce RTX 3070, 560.94, 8192 MiB\nC: has 18 GB free",
            "If you see your GPU from inside a container, the plumbing works. Every later container uses the same flag.",
            "\"could not select device driver\": turn on WSL integration for Ubuntu in Docker Desktop's settings, then restart Docker Desktop.",
            ("What does --gpus all actually do, and why must the host driver be new enough for the image?",
             "It asks the NVIDIA Container Toolkit to set up the container at start: it mounts the GPU devices and the host driver's user-space libraries (libcuda, nvidia-smi) into it. The image brings its own CUDA runtime libraries but never the driver, so the host driver must support the image's CUDA version. Station 5 checks exactly that before a pull."),
            "Station 3. Check that Docker Desktop is installed with the WSL2 backend and that WSL integration is on for Ubuntu-24.04. Then run docker run --rm --gpus all ubuntu:24.04 nvidia-smi. Explain what --gpus all does, and why a plain Ubuntu image can suddenly run nvidia-smi. Check the free space on C: for a 13 GB image."),
        station("Keys to NVIDIA's registry", ["dock", "nim"],
            "NIM images live in NVIDIA's container registry, nvcr.io, and models come from Hugging Face. Your keys are Windows user variables that the app passes into WSL. This station only proves they work, without ever showing them.",
            [ACCESS, S["login"]],
            ("How a customer gets the bits", "NIM is distributed through NVIDIA's registry. The free Developer Program covers downloads for development and testing; production use needs NVIDIA AI Enterprise. Knowing how a customer gets the software is part of an architect's job."),
            "NGC_API_KEY: 70 characters, HF_TOKEN: 37 characters\nHugging Face token: 200\nLogin Succeeded",
            "Keys stay in one place that only you control. Commands read them from the environment; nobody types or prints them. That's also how you'd advise a customer to handle NGC keys on shared machines.",
            "401: the key is wrong or expired, so make a new one and update the Windows variable. 403 on a gated model: access is still pending. This lab's Qwen model isn't gated.",
            ("Why pipe the key into docker login with --password-stdin instead of passing it with -p, and why is the user name $oauthtoken?",
             "Command-line arguments are visible to other processes (ps, /proc/<pid>/cmdline) and can land in shell history and logs; stdin isn't. NGC authenticates the API key itself, so the user name is the fixed text $oauthtoken, in single quotes so bash doesn't treat it as a variable."),
            "Station 4. Without printing any value, show the length of NGC_API_KEY and HF_TOKEN, and check that Hugging Face accepts the token (whoami-v2, status code only, with the token piped to curl on stdin). Then, after my go, log Docker in: printf '%s' \"$NGC_API_KEY\" | docker login nvcr.io -u '$oauthtoken' --password-stdin. Explain why the user name is literally $oauthtoken, why the key goes on stdin, and what a 401 versus a 403 would mean."),
        station("Ask NIM what fits", ["nim", "gpu"],
            "Here NIM differs from a plain engine. Before serving, it reads your GPU and lists the profiles that fit: engine, precision, tensor-parallel size. A profile that doesn't fit is refused, instead of crashing at 3 a.m. But first the cheapest check of all: what the image asks of your driver, read without downloading the image.",
            [S["needs"], S["profiles"]],
            ("Number formats and fitting", "Weight memory = parameters × bytes per parameter. 8B in BF16 is 16 GB, in FP8 8 GB, in NVFP4 about 4.5 GB. Tensor parallelism splits those bytes across GPUs. A profile names the engine, the precision and the split."),
            "image needs: cuda>=13.0\nyour driver supports CUDA 12.6\nverdict: too old\nsummary: the NIM needs CUDA 13.0, and this driver runs up to CUDA 12.6",
            "On this PC expect \"too old\": the NIM steps then skip the 11 GB pull. With driver 580 or later, NIM itself judges the card next, and a GeForce isn't on its certified list. Both refusals are correct, useful answers.",
            "If the image can't be read, check the tag parameter, or log in with station 4's last step.",
            ("A NIM profile reads vllm-bf16-tp2-pp1. What do tp2 and pp1 mean, and why can't either help on this PC?",
             "tp2 is tensor parallelism over 2 GPUs: every layer's matrices are split in two, each GPU holds and reads half the weights, and the GPUs exchange activations in every layer. pp1 means no pipeline parallelism: the layers aren't split into stages on different GPUs. Both need as many GPUs as their number, and this PC has one."),
            "Station 5. First, without pulling it, read what the model-free NIM image needs: docker buildx imagetools inspect nvcr.io/nim/nvidia/vllm-model-free-nim:<tag> --format '{{json .Image}}', and find NVIDIA_REQUIRE_CUDA. Compare it with the CUDA version my driver supports (nvidia-smi). Only if the driver is new enough, and after my go (tell me the size first): run it with list-model-profiles, and explain the profile names (backend, precision, tp, pp) and which are compatible with my GPU."),
        station("Start the server", ["nim", "eng", "gpu"],
            "Now something that fits: the {{model.name}} model, {{model.weights_gb}} GB of weights. First try the model-free NIM, which wraps vLLM around any Hugging Face model. If it refuses the card, run vLLM directly: it's the same engine NIM uses inside. Watch the log say how much memory is left for the [[KV cache]].",
            [S["nim"], S["check"], S["vllm"]],
            ("The KV cache and its formula", "KV bytes per token = 2 × layers × KV heads × head size × bytes. Whatever memory is left after the weights becomes KV cache, and that's how many tokens can be in flight across all users."),
            "Model loading took 1.1 GiB memory\nAvailable KV cache memory: 2.7 GiB\nGPU KV cache size: 24,928 tokens\nApplication startup complete.",
            "The KV line is your server's capacity: tokens in flight across all users. 25,000 tokens is about 32 users with 768-token requests.",
            "Out of memory at start: raise the memory left for Windows, or lower the maximum model length. Close games and browsers that use GPU memory.",
            ("Qwen3-0.6B has 28 layers and 8 KV heads of size 128. What is its KV cache per token in BF16, and how many tokens fit in 4 GiB?",
             "2 × 28 × 8 × 128 × 2 bytes = 114,688 bytes = 112 KiB per token. 4 GiB ÷ 112 KiB ≈ 37,450 tokens. The 2 is K and V; only the 8 KV heads count, not the 16 query heads."),
            "Station 6. Option A, only if station 5 said my driver is new enough, and after my go: run the model-free NIM with NIM_MODEL_PATH=hf://Qwen/Qwen3-0.6B, -e HF_TOKEN, a cache volume ~/.cache/nim:/opt/nim/.cache, --shm-size=8g and -p 8000:8000. Otherwise option B: vllm serve Qwen/Qwen3-0.6B --max-model-len 4096, with a --gpu-memory-utilization that leaves 1 GB for Windows. In the log, find the model weight memory and the KV cache size (GiB and tokens). Draw my VRAM as a bar: weights, KV cache, activations, free. Check the KV token count against 112 KiB per token."),
        station("The first token", ["api", "eng"],
            "NIM and vLLM speak the OpenAI API. The second step streams, so you can time the first token ([[prefill]]) apart from the tokens that follow ([[decode]]).",
            [S["smoke"], STREAM],
            ("Prefill vs decode, TTFT vs ITL", "Prefill processes the whole prompt in parallel and is compute-bound: it sets TTFT. Decode makes one token at a time and is bandwidth-bound: it sets ITL."),
            "sent the request at 0 ms\n  piece   1 after    28.4 ms  'The'\n  ...\nTTFT 28.4 ms: queue + prefill + the first decode step, plus HTTP\nITL 4.31 ms on average over 64 tokens: one decode step each",
            "Prompt tokens drive prefill and TTFT; completion tokens × ITL drive the rest. Keep that split in mind for the sweep.",
            "Connection refused: the server is still loading, or on another port. Wait for 'Application startup complete' in station 6.",
            ("Why is TTFT longer than ITL, even for a short prompt? And what happens to each when the prompt is 10 times longer?",
             "TTFT covers tokenising, any queueing, the prefill pass over the whole prompt and the first decode step, plus the HTTP round trip; each later token is just one decode step. A 10× longer prompt makes prefill roughly 10× longer (it's compute, proportional to tokens), so TTFT grows. ITL barely moves: each step still reads the same weights, plus a little more KV cache."),
            "Station 7. In a second terminal, send one chat request to http://localhost:8000/v1/chat/completions for model Qwen/Qwen3-0.6B, first without streaming, then with \"stream\": true, and time when the first and later pieces arrive. Explain what happens inside the engine between the request and the first token (tokenise, prefill, first decode step), and between each later token. Show me TTFT and ITL, and compare the ITL with our decode floor."),
        station("Load it like a customer would", ["aiperf", "api", "eng", "gpu"],
            "One request tells you nothing about capacity. AIPerf keeps N requests in flight, records every token, and reports TTFT, ITL, throughput and [[goodput]]: the requests that met both targets, TTFT under {{ttft_slo}} ms and ITL under {{itl_slo}} ms. Watching the GPU alongside shows it getting busier as concurrency rises.",
            [S["dmon"], S["sweep"]],
            ("In-flight batching and goodput", "Continuous batching adds new requests to the running batch at every step. One weight read now serves many users, so throughput rises almost for free, until compute or KV memory runs out."),
            "concurrency 1:  TTFT 33 ms     ITL 4.5 ms    213 tokens/s\nconcurrency 16: TTFT 188 ms    ITL 8.4 ms  1,739 tokens/s\nconcurrency 32: TTFT 210 ms    ITL 13.8 ms 2,161 tokens/s\nconcurrency 64: TTFT 1,935 ms  ITL 16.0 ms 2,159 tokens/s",
            "The test run on an RTX 3070, not your numbers. As concurrency doubles, throughput climbs while ITL rises slowly, until a knee where TTFT or ITL jumps past its target and goodput falls.",
            "No server: start one in station 6. If requests time out at the top level, lower the highest level in the Users per run parameter.",
            ("Why does throughput rise almost for free as you add users, and what ends that?",
             "Continuous batching shares each weight read among every sequence in the batch: one pass over the weights gives one token to every running request, in nearly the same step time. That ends when the step becomes compute-bound (a big batch does enough maths per byte), or when the KV cache is full and new requests wait for space: then ITL or TTFT breaks its target. ignore_eos makes every request produce exactly the output length asked for, so the levels compare fairly."),
            "Station 8. In a third terminal, run nvidia-smi dmon -s um so we can watch the GPU. Then, after my go, run aiperf profile against my server with --streaming, --isl 512 --osl 256 --extra-inputs ignore_eos:true, --concurrency {{levels}}, and --goodput \"time_to_first_token:300 inter_token_latency:20\". Explain each flag before running, especially ignore_eos and goodput. While it runs, tell me what the dmon columns show."),
        station("Read the curve", ["aiperf"],
            "Now turn numbers into a sizing statement. The knee is where adding users still adds throughput but breaks your latency target. Throughput at the knee is what one instance can sell, and that's the number you divide the customer's peak load by. The curve below draws your sweep, with your ITL target as a line you can move.",
            [S["plot"]],
            ("Sizing from the knee", "Instances needed = peak requests per second ÷ requests per second one instance sustains within the SLO. The knee of your curve gives that per-instance number. The Calculator's \"Turn traffic into servers\" task does the rest."),
            "1,26.9,6.3,158\n2,28.4,6.6,301\n...\n32,212,21.0,1520",
            "The curve above reads your latest sweep by itself. Move the ITL target and watch the knee move.",
            "If a level is missing, its run failed: run the sweep again.",
            ("Your knee is 16 users at 1,280 tokens/s inside a 20 ms ITL target, with 256-token answers. The customer's peak is 40 requests/s. How many instances?",
             "One instance sustains about 1,280 ÷ 256 = 5 requests/s inside the target, so 40 ÷ 5 = 8 instances, before headroom: size for the p95 peak rather than the average, and add one for a failure (N+1)."),
            "Station 9. Read the AIPerf results for each concurrency level. Print one line per level, exactly in this format with no header: concurrency,ttft_ms,itl_ms,tokens_per_s (p50 TTFT, p50 ITL and total output token throughput). Then tell me where the knee is for an ITL target of 20 ms, how close ITL at one user was to our decode floor from station 1, and why a model this small sits further above its floor than a 70B would. Finish lab5-results.md with a three-sentence summary of what we measured."),
        {"title": "After the lab: clean up", "intro": "Docker's disk on C: doesn't give space back by itself.", "steps": [S["cleanup"]]},
    ]
    for sec in lab["sections"]:
        if sec["title"] == "Read the curve":
            sec["panel"] = "curve"
    used = {st["id"] for sec in lab["sections"] for st in sec["steps"]}
    missing = sorted(set(S) - used)
    assert not missing, f"steps left out of the stations: {missing}"
