<p align="center">
  <img src="docs/brand/tokenpath-logo.png" width="560" alt="Tokenpath: LLM Inference Performance Lab">
</p>

<p align="center">
  <b>Follow a token from prompt to GPU and back.</b><br>
  Learn how LLMs are served, what makes them fast, and how NVIDIA's serving stack fits together: measured on your own GPU where one GPU can show it, predicted or simulated where it can't.
</p>

<table>
  <tr>
    <td align="center"><a href="docs/tour/labs.md"><img src="docs/tour/img/hero-labs.png" height="220" alt="A lab step: the command explained chip by chip, live output and bubbles"></a></td>
    <td align="center"><a href="docs/tour/calculator.md"><img src="docs/tour/img/hero-calculator.png" height="220" alt="The Calculator: eleven sizing formulas on one hand"></a></td>
    <td align="center"><a href="docs/tour/observe.md"><img src="docs/tour/img/hero-observe.png" height="220" alt="Observe: the serving stack, layer by layer"></a></td>
  </tr>
  <tr>
    <td align="center"><b><a href="docs/tour/labs.md">Twelve labs</a></b><br>predict · measure · explain</td>
    <td align="center"><b><a href="docs/tour/calculator.md">Calculator</a></b><br>traffic in, GPUs out</td>
    <td align="center"><b><a href="docs/tour/observe.md">Observe</a></b><br>watch the server work</td>
  </tr>
</table>

**Three steps to start:**
1. Install WSL, the .NET 10 SDK and two free keys.
2. Clone this repo and run `.\start-labs.cmd` in its folder.
3. Follow **Start here**.

[**Quickstart**](docs/quickstart.md) · [**Tour of the app**](docs/tour/README.md) · [Full setup guide](docs/getting-started.md) · [Roadmap](docs/roadmap.md)

Labs 2–5 and 10–12 run on one consumer NVIDIA GPU with 8 GB; Lab 1 uses NVIDIA's free hosted endpoint; Labs 6–9 need no GPU. No rented GPUs.

> Tokenpath is an independent learning project. It is not affiliated with, sponsored or endorsed by NVIDIA. NVIDIA, NIM, Dynamo, TensorRT-LLM and AIPerf are trademarks of NVIDIA Corporation. The labs use these tools only as any developer can: free downloads, open-source code and the free tier of build.nvidia.com.

## What you'll learn

| Thread | What you learn | Where |
|---|---|---|
| **How inference works** | Prefill and decode. Why decode is bound by memory bandwidth. The KV cache, continuous batching, and TTFT, ITL and throughput. Where the throughput–latency curve bends (the knee). | Labs 1, 2, 5 · Observe |
| **Performance techniques** | Prefix caching. Speculative decoding (EAGLE-3 and n-gram). Quantization: FP8 and 4-bit weights, and their quality cost. Structured output: what a JSON schema costs per token and per schema. Long prompts: KV cache per token, attention's share of prefill, and chunked prefill. Tensor parallelism vs replicas. Disaggregated prefill and decode. KV-aware routing. | Labs 2–4, 6–8, 10–12 |
| **Sizing and cost** | Turning a customer's traffic into GPUs, replicas, servers and cost per million tokens, from numbers you measured yourself | Calculator · Lab 5 |
| **NVIDIA's serving stack** | AIPerf for benchmarking. build.nvidia.com's hosted endpoints. NIM containers and their profiles. The GPU's path through the Windows driver, WSL 2 and the container toolkit. AIConfigurator for planning. Dynamo's KV-aware router and its mocker. The GPU and NIM Operators on Kubernetes. | Labs 1, 5–9 · Observe |

The techniques carry over to any serving engine. NVIDIA's stack is the toolbox and the map:
- **vLLM** serves the models.
- **AIPerf, AIConfigurator and Dynamo** are NVIDIA's open-source projects.
- **NIM images** come from NVIDIA's registry, using your free key.

## How it teaches: predict, measure, explain

- **Read before you run.** Every command is split into chips, and hovering one tells you what that part does.
- **Predict first.** Each measured step asks for your guess. The report puts it beside the measurement.
- **Learn while it runs.** Each step runs in WSL with its output live on screen. Bubbles appear as the output arrives, pointing at the lines that matter.
- **Explain it back.** Before a lab's report opens, three questions ask you to explain what you just measured, in your own words. Then you see what a good answer covers, beside your answer and your number. Nothing is graded: it's a self-check, and you can skip it.
- **Explain it after.** Each report ends with a one-sentence summary filled with your numbers, and what the run can't tell you (GPU type, capacity or cost, say).
- **Honest about what's real.** Labs 1 to 5 and 10 to 12 measure a real server: NVIDIA's hosted one in Lab 1, your own GPU in the others. Labs 6 to 8 are predictions and simulations, and their reports say so wherever a number appears.

## Who it's for

- Engineers who serve LLMs, or are about to.
- Anyone moving into inference or performance engineering.
- Students who want to see the numbers behind the papers.

The labs are tested on an RTX 3070 (8 GB). Another NVIDIA card with 8 GB or more works too: Setup recognises 25 GeForce cards and fills in their numbers; Observe can simulate yours, and five data-center cards. See [What you need](#what-you-need).

## What's inside

| Page | What it does | |
|---|---|---|
| **Start here** | The route in four stages, a map of the token's path, and your next lab | [tour](docs/tour/start-here.md) |
| **Setup** | Checks WSL, the GPU, your keys and the tools, with a fix for each | [tour](docs/tour/setup.md) |
| **Labs** | Commands explained chip by chip, live output with bubbles, predictions, explain-it-back questions and a report | [tour](docs/tour/labs.md) |
| **Calculator** | A customer's traffic turned into GPUs, servers and cost per million tokens, one formula at a time | [tour](docs/tour/calculator.md) |
| **Observe** | An agent beside the server it calls: live from a vLLM or NIM server's `/metrics`, or simulated on your card or a data-center one (L40S to B200), with scripted scenarios such as KV cache pressure. Record a run and replay it slowly, with narration | [tour](docs/tour/observe.md) |

**Twelve labs**, each with steps, predictions and a visual report:

| Lab | What you learn | Runs on |
|---|---|---|
| 1. Benchmark a hosted endpoint with AIPerf | Every AIPerf metric, network floor vs prefill, run-to-run noise | build.nvidia.com, free tier |
| 2. Decode floor and the throughput–latency curve | Why decode is bandwidth-bound; fit ITL against model size, a 4-bit AWQ model included; find the knee | Your GPU, vLLM |
| 3. Prefix caching for agents | What a shared system prompt saves in TTFT, and when it stops saving | Your GPU, vLLM |
| 4. Speculative decoding: EAGLE-3 and n-gram | Acceptance length, and why the speed-up fades under load | Your GPU, vLLM |
| 5. Your own NIM, one layer at a time | Nine stations from the Windows driver up to AIPerf: WSL 2, the container toolkit, NGC keys, NIM profiles, the KV cache, TTFT vs ITL, the knee | Your GPU, Docker Desktop |
| 6. Multi-GPU on paper: AIConfigurator | TP, PP and disaggregation, predicted for H100-class GPUs | CPU (predicted) |
| 7. Multi-GPU in simulation: Dynamo mocker, KV-aware routing | Routing on KV-cache overlap, without a GPU | CPU (simulated) |
| 8. TP2 or two replicas? Predicted, then simulated | The latency vs throughput trade of tensor parallelism | CPU (simulated) |
| 9. The cloud-native way: Kubernetes, CPU only | The objects a GPU cluster would use, and NVIDIA's GPU and NIM Operators, on a local kind cluster | CPU, Docker |
| 10. Structured output: what a schema costs | JSON with and without a grammar: validity greedy and sampled, ITL per token, a new schema's compile, the first request; xgrammar, llguidance and Outlines | Your GPU, vLLM |
| 11. Long context: what a long prompt costs | KV cache per token from the config, TTFT against prompt length and attention's share, ITL with a long context, chunked prefill on, off and smaller | Your GPU, vLLM |
| 12. Quantization: fewer bytes per token | Qwen3-1.7B in BF16 and in FP8, and Qwen3-4B in 4 bits, from models Lab 2 downloads: bytes per token, ITL at one user and eight, and a quality check against BF16. Optional: the same 1.7B in 8 and 4 bits, a download you choose | Your GPU, vLLM |

## What you need

**Setting it up for the first time?** The [quickstart](docs/quickstart.md) gets you to your first measurement; [docs/getting-started.md](docs/getting-started.md) has every detail: WSL and Ubuntu, the GPU, keys, the first run, vLLM, Observe live, and what to do when something goes wrong.

- Windows 10 or 11 with WSL 2 and Ubuntu 24.04, **or Linux** (x64, with bash): the labs then run in your own bash, with no WSL ([Linux notes](docs/getting-started.md#on-linux))
- An NVIDIA GPU with 8 GB or more and a current driver (on Windows, the Windows driver: WSL shares it). **The labs are tested on an RTX 3070 (8 GB)** with driver 560.94; NIM in Lab 5 needs driver 580 or later and says so before downloading anything.
  - **On another card:** the labs need its **memory bus width** (Labs 2 and 5) and **memory bandwidth** (Labs 2, 11 and 12), which nvidia-smi doesn't report. Setup recognises the card, and the labs take both values from it: 25 GeForce cards from the RTX 3060 to the 5090 are described in `content/gpus/`. For a card that isn't there, type the bus width into Labs 2 and 5 and the bandwidth into Labs 2, 11 and 12; the help next to each says where to look. If Setup can't see your card, or found the wrong one, pick yours under *Your GPU* on the Setup page. With no card found, the values are the 3070's: 256 bits and 448 GB/s.
- The [.NET 10 SDK](https://dotnet.microsoft.com/download), unless you use a release's ready-to-run zip (see [Run it](#run-it))
- Git, to get the code (`winget install Git.Git`)
- Docker Desktop with WSL integration, for Labs 5 and 9
- A free API key from [build.nvidia.com](https://build.nvidia.com) (Lab 1, and NIM images in Lab 5)
- A Hugging Face read token (model downloads and tokenizers)

The labs install their own Python tools (uv, AIPerf, vLLM and others) into virtual environments in your Ubuntu home folder, as steps you run and can read first.

## Keys

Set them as Windows user environment variables. Never paste them into a terminal or a chat (Lab 1's **Set keys…** is the other way: it stores them in Ubuntu, readable only by you):

| Variable | Holds |
|---|---|
| `NVIDIA_API_KEY` | The build.nvidia.com key (`nvapi-…`). The app also passes it into WSL as `NGC_API_KEY`. |
| `HF_TOKEN` | The Hugging Face token (`hf_…`). `HUGGING_FACE_INFERENCE_LABS_READ` works as an alias. |

The app passes them into WSL for each run through the environment, and never writes them into a command or a log: a lab command reads them from the environment (`$NVIDIA_API_KEY`), and AIPerf redacts them in its own logs. The only file they're written to is the one **Set keys…** creates if you use it: `~/.inferencelabs.env` in Ubuntu, readable only by you. The Setup page checks them by length, prefix and HTTP status, without showing them.

## Run it

Double-click `start-labs.cmd`, or run it from a terminal in the repo folder. It builds the app if anything changed (about a minute the first time, seconds after that), then opens it. Give it a page to open there directly:

```bat
start-labs                 :: Start here (Setup first while something blocks Lab 1)
start-labs calculator      :: the Calculator
start-labs observe         :: Observe
start-labs lab5            :: any lab, lab1 to lab12
```

In PowerShell, type `.\start-labs.cmd`. `dotnet run --project src/InferenceLabs` works too.

**On Linux:** `./start-labs.sh` does the same, with the same page names (`./start-labs.sh lab5`).

**Without the .NET SDK:** each [release](https://github.com/joslat/tokenpath/releases) has ready-to-run downloads.
On Windows, unzip `tokenpath-…-win-x64.zip` anywhere and double-click `Tokenpath.cmd`, which takes the same page names
(`Tokenpath calculator`). On Linux, unpack `tokenpath-…-linux-x64.tar.gz` (`tar -xzf`), then run `./tokenpath.sh` in
the folder it makes.
Your runs and notebooks stay in that folder's `runs/`: to keep them when you update, copy `runs/` into the next
release's folder. The app isn't code-signed, so Windows SmartScreen may warn the first time: **More info → Run
anyway**, or build it yourself from source.

Start here shows the route and the lab to do next. Lab 1 needs only the hosted endpoint; Labs 2 to 5 and 10 to 12 need your GPU. Close games and video before a GPU lab, because vLLM gets only the GPU memory Windows leaves free.

Your runs and notebooks go to `runs/`, which git ignores: they're measurements from your machine.

## Repository layout

| Path | What it is |
|---|---|
| `src/InferenceLabs` | The app: lab views, the WSL runner, reports |
| `src/InferenceLabs.Calculator`, `src/InferenceSizer.Core` | The Calculator page and its formulas (no UI dependencies) |
| `src/InferenceLabs.Observatory` | The Observe page: event model, metric pollers, the stack and agent views, recording, replay and narration |
| `content/labs/labN.json` | Each lab's sections, steps, commands, annotations, bubbles, predictions and report. Generated, don't edit by hand |
| `content/glossary.json` | Terms, flags and command words explained on hover |
| `content/guide.json` | The learning route: the Start page's text, the map, the four stages, and per lab its time, needs, outcome, pointers and explain-it-back questions. Checked by `tools/labgen/guidecheck.py` |
| `content/walkthroughs` | The guided tours (**? Tour** or F1), one file per page: each stop names the part it frames. The tests check every name exists |
| `content/observe` | Observe's narration cards (`narration.json`, with the rules for when each appears), its scenarios (`scenarios.json`), a recorded live run (`sample-session.jsonl`) and stories, recordings with their own narration (`recordings/`) |
| `content/lab5`, `content/k8s`, … | Small scripts and manifests that steps run |
| `tools/labgen` | One generator per lab from Lab 2 on (`make_labN.py`; Lab 1 is edited in `content/labs/lab1.json` directly), shared helpers, `chipcheck.py` and `guidecheck.py` |
| `tools/verify` | The harness that runs a lab's steps exactly as the app wraps them |
| `tools/docshots` | Renders the docs' screenshots from the app, with their numbered marks |
| `docs/quickstart.md`, `docs/tour/` | The quickstart, and a visual tour of each page (screenshots in `docs/tour/img`) |
| `docs/getting-started.md` | Setting up from scratch, and fixes for the problems you're likely to meet |
| `docs/lab-review.md`, `docs/observe-review.md`, `docs/guide-review.md` | Independent reviews of the labs, of Observe and of the learning route, with the resolution of each finding |
| `docs/roadmap.md` | What could come next, prioritised: GPU profiles for any card, other vendors, new labs |
| `docs/brand` | The logo: the mark as SVG, the header image, the social preview (2560 × 1280) and a 256 px icon |

The project and namespace names (`InferenceLabs.*`) are from before the name Tokenpath, and stay as they are.

## Changing a lab

1. Edit `tools/labgen/make_labN.py` (Lab 5's stations are in `lab5_stations.py`; Lab 1 has no generator: edit `content/labs/lab1.json`).
2. Regenerate: `python tools/labgen/make_labN.py` (Lab 2 takes its output path: `python tools/labgen/make_lab2.py content/labs/lab2.json`).
3. Check that every annotation matches a chip and every chip is explained: `python tools/labgen/chipcheck.py content/labs/labN.json content/glossary.json`. No output means clean.
4. If you renamed a step or a value, or changed what a lab needs, update its entry in `content/guide.json` and run `python tools/labgen/guidecheck.py`. It checks that every pointer, need and question still names a step or value that exists.
5. All the content checks at once, as CI runs them: `python tools/ci/check_content.py`.
6. Run the steps the way the app does: `python tools/verify/run_app.py content/labs/labN.json /tmp/ilv ':step1,step2' > run.sh`, then run `run.sh` inside Ubuntu. `--sub ~/.venvs/vllm=/tmp/test-venv` points a step at a test environment, so your own is never touched.

A step that decides not to run on a machine (a NIM on a driver that's too old, say) exits with code 86. The app then shows it as skipped rather than failed.

## Tests

```bash
dotnet test inference-labs.slnx
```

This runs three sets of tests, and none of them needs a GPU:
- the app's own: the learning route against the labs, progress, needs and the explain-it-back gate;
- the Calculator's formula and guide tests;
- the Observe page's parser, simulator, agent and rendering tests. To check Observe against a real server, start one (Lab 5's vLLM step, for example) and set `OBSERVE_LIVE=http://127.0.0.1:8000` before `dotnet test`. Its frames are saved to `OBSERVE_SHOTS`, or your temp folder.

The screenshot tool's scrub (what keeps names and paths out of the docs' images) is tested apart, with Python:
`python -m unittest tools/docshots/test_make_shots.py`.

CI (`.github/workflows/ci.yml`) runs the same tests and the content checks on Windows, for pull requests into `main` or by hand. [CONTRIBUTING.md](CONTRIBUTING.md) has the details.

## The logo

The mark is a path that runs down through the stack's layers to the GPU and back up as an arrow: an orange bead goes down (the prompt) and a blue one comes back (a token), the colours Observe uses for both. It's drawn in code (`src/InferenceLabs/Views/AppIcon.cs`), so the app icon, the header image and the social preview all come from one drawing:

```bash
src/InferenceLabs/bin/Debug/net10.0/InferenceLabs.exe --render-icon <folder>
```

That writes `app.ico` (copy it to `src/InferenceLabs/Assets`), the icon PNGs, `tokenpath-logo.png` and `tokenpath-social.png`. `docs/brand/tokenpath-mark.svg` is the same drawing by hand, with the same coordinates: change both together.

## The docs' screenshots

Every picture in `docs/tour/img` comes from the app itself, rendered off screen, with numbered marks drawn where the app says each part sits:

```bash
python tools/docshots/make_shots.py --runs <a runs folder>
```

Build first (`dotnet build src/InferenceLabs`): the shots use the Debug build. Observe's pictures show its simulator, whatever runs on your machine, except `observe-replay`, which replays the recorded live run in `content/observe/sample-session.jsonl`.

`tools/docshots/shots.json` lists the shots: the page, the window size, and each mark's target and label. The script copies the runs first and scrubs user names and the repo's own path from the copy; it stops if any remain. Your `runs/` folder is never changed. It needs Pillow (`pip install pillow`).

## Licence

[Apache License 2.0](LICENSE). Contributions are accepted under the same licence (its section 5), and it grants no rights to the Tokenpath name (section 6).

Observe draws its text in Inter, from the `Avalonia.Fonts.Inter` package (SIL Open Font License 1.1); the repo carries no font files.
