# Roadmap

<img src="img/roadmap-timeline.gif" width="880" alt="The roadmap as a token path: Now (GPU profiles, AIPerf dashboards, CI, a docs site, review leftovers), Next (Observe's simulated GPUs and scenarios, energy and cost per token, new labs, shared card results) and Later (AMD, Intel and Apple, native Linux and macOS, learning features, Observe extras, accessibility)">

What could come next, in priority order. Priorities weigh what a learner gains against the effort, and favour work
that opens Tokenpath to more people's hardware. None of this is promised or scheduled. Ideas and pull requests are
welcome: the items marked **good first contribution** need no deep knowledge of the code.

| # | Item | Priority | Effort | Why |
|---|---|---|---|---|
| 1 | [GPU profiles and lab planners](#1-gpu-profiles-and-lab-planners) | P1 | M | Every NVIDIA card gets the right numbers and models, not only the RTX 3070 |
| 2 | [AIPerf dashboards](#2-aiperf-dashboards) | P1 | S–M | AIPerf's own dashboards one click from each report, and its live numbers beside the server's in Observe |
| 3 | [CI](#3-ci) | P1 | S | Keeps the 250+ tests and the content checks green on every change |
| 4 | [A docs site](#4-a-docs-site) | P1 | S | A searchable home for the tour, the quickstart and the setup guide |
| 5 | [Review leftovers](#5-review-leftovers) | P1 | S | Small known issues from the reviews |
| 6 | [Observe: simulated GPUs, scenarios and assist mode](#6-observe-simulated-gpus-scenarios-and-assist-mode) | P2 | M | See an H100 or a B200 serve the same agents; replay classic situations slowly, explained |
| 7 | [Energy and cost per token](#7-energy-and-cost-per-token) | P2 | S | Joules and money per million tokens, from your own measurements, in the reports and the Calculator |
| 8 | [New labs](#8-new-labs) | P2 | M–L | Quantization, long context, engines compared, structured output, LoRA |
| 9 | [Share a card's results](#9-share-a-cards-results) | P2 | S | Community tables of decode floors, prefix caching and knees, card by card (built for Labs 2, 3 and 5) |
| 10 | [AMD, Intel and Apple](#10-amd-intel-and-apple) | P3 | L | The vendor-neutral half of the labs on other GPUs |
| 11 | [Native Linux and macOS, and releases](#11-native-linux-and-macos-and-releases) | P3 | M | No WSL on Linux; a download instead of a build (Linux and releases built) |
| 12 | [Learning features](#12-learning-features) | P3 | S–M | Spaced repetition, progress export (export and import built) |
| 13 | [Observe extras](#13-observe-extras) | P3 | M | Two runs side by side, a replay as a GIF, a router with two replicas (all three built) |
| 14 | [Accessibility and polish](#14-accessibility-and-polish) | P3 | M | Keyboard-only use, screen readers, a light theme |

Effort: **S** is hours to a day, **M** a few days, **L** a week or more.

---

## 1. GPU profiles and lab planners

**Built (cards as data):**
- `content/gpus/` describes 25 GeForce cards, RTX 3060 to 5090. Each gives its memory, bus width, data rate,
  bandwidth and compute capability, and the loader checks bandwidth = data rate × bus width ÷ 8.
- Setup reads the card's name, memory and compute capability with nvidia-smi and recognises it by its exact name.
  Memory size tells apart versions that share a name, such as the 3080 with 10 or 12 GB.
- Two probes find the card: one picked by hand on the Setup page (when Setup got it wrong) outranks the one Setup
  found. Setup warns when the picked card's memory doesn't match the card it found, since the labs measure the card in
  the PC.
- Labs 2, 11 and 12 take the bandwidth from it, and Labs 2 and 5 the bus width, unless you've typed your own. The values
  card says where each comes from.

- **The lab planner (built):** `ILabPlanner` decides what a lab runs on the card, and the first planner works in memory
  tiers (`content/plans/tiers.json`). On 11 GB and more, Lab 3's prefix pool and request count grow with the KV cache
  (without that, a big card caches every prefix and the eviction step shows nothing), and Lab 5's sweep goes to 128 or
  256 users. On 16 GB and more, Lab 2 offers a bigger model (Qwen3-4B, or Qwen3-8B on 24 GB) with one click. A green
  line under each planned value says why. The 8 GB plan is the labs' own values, so the RTX 3070 runs as before.

- **The Calculator lists the card files (built):** every card with `bf16Tflops` (and optional `fp8Tflops`,
  `fp4Tflops`), unless its catalog already has a GPU with the same memory and bandwidth. A card is added in one place
  for the labs, Observe and the Calculator.

- **Every card file gives its power and tensor rates (built):** power (TGP) and dense BF16, FP8 and FP4 rates with
  FP32 accumulate, from NVIDIA's Ampere, Ada and Blackwell whitepapers for the 14 cards they list, the 3070 among
  them. For the other 11 (the RTX 3060s, the 3080 12 GB, the 4060s, the SUPER cards and the 5060 Tis) NVIDIA
  publishes no dense tensor rate, at most a sparse "AI TOPS", so BF16 is 2 × the card's FP32 rate, the rule every
  whitepaper GeForce card follows, and each file's `source` says so. Every GeForce card is now in the Calculator, and
  Observe can simulate yours.

- **Lab text follows the model (built):** Lab 2 quotes the model in its parameters, `{{model_big.weights_gb}}` and
  the like, from `content/models.json` and the Calculator's catalog. Choosing the Qwen3-8B on a 24 GB card changes its
  text to the 8B's 16.4 GB, 144 KiB of KV per token and 16.3 ms floor at 1,008 GB/s. A model the file doesn't list
  shows what its id says (its size and format) and `?` for the rest. Clicking a command's chip shows the same
  values.

- **The other labs' text follows the model too (built):** Labs 3, 5, 10 and 11 quote the model in their parameters
  the same way: in the parameters' help, the predictions' hints, the steps' explanations and the reports. Set Lab 11's
  model to Qwen3-8B and its KV prediction's hint reads 36 layers, each with 8 KV heads of 128 numbers. Numbers measured
  in testing stay as measured, and say they're from the default model on an RTX 3070.

**Still to do:** the bigger tiers are estimated from the 3070's measured KV cache, not measured.

**The design:** cards become data, and the parts that behave differently become small, swappable strategies.

- **A card is one JSON file**, `content/gpus/<id>.json`, read by the labs, the Calculator and Observe's simulator:

  ```json
  {
    "id": "rtx-3070",
    "name": "NVIDIA GeForce RTX 3070",
    "vendor": "nvidia",
    "match": ["RTX 3070"],
    "memoryGb": 8,
    "busBits": 256,
    "bandwidthGBs": 448,
    "computeCapability": "8.6",
    "denseTflops": { "bf16": 40.6, "fp8": null },
    "formats": ["bf16", "awq-int4"],
    "source": "NVIDIA Ampere architecture whitepaper"
  }
  ```

- **`IGpuProbe`** finds the card: `nvidia-smi` inside WSL today, a card picked by hand, and later `amd-smi` or
  `xpu-smi` (see [item 10](#10-amd-intel-and-apple)). Whole-word matching on the name, and the memory size to tell
  apart variants such as an 8 GB and a 16 GB version of the same model.
- **`ILabPlanner`** decides what each lab runs on that card: which models fit, the context length, the sweep levels,
  whether the 4-bit step runs. The first planner works in memory tiers (`content/plans/tiers.json`), for example:
  - 8 GB: Qwen3 0.6B and 1.7B, a 4B in 4 bits;
  - 12–16 GB: add an 8B in 4 bits;
  - 24 GB and up: an 8B in BF16, longer contexts, higher concurrency.

  Planners are picked by priority, so a card-specific planner can override the tier planner.
- **Content uses the card:** `{{gpu_name}}`, `{{bandwidth}}` and computed values such as `{{=weights_gb/bandwidth*1000:0.0}}`
  instead of fixed numbers, so text, hints and predictions follow the card.

```csharp
public interface IGpuProbe
{
    int Priority { get; }
    Task<GpuProfile?> DetectAsync(CancellationToken ct);
}

public interface ILabPlanner
{
    int Priority { get; }
    bool CanPlan(GpuProfile gpu, string labId);
    LabPlan Plan(GpuProfile gpu, string labId); // values that replace defaults, ideas to apply, each with its reason
}
```

**Good first contribution:** add your card's JSON file (copy `content/gpus/rtx-3070.json`; `match` is nvidia-smi's
name without "NVIDIA" and "GeForce"), and the Lab 2 report from running it.

## 2. AIPerf dashboards

AIPerf already draws a lot of charts. This item puts them one click from each lab report, and brings AIPerf's live
numbers into Observe, next to the server's and the GPU's. In stages, the first two first:

- **Reports open AIPerf's dashboard (P1, S): built.**
  - A button on each lab report runs `aiperf plot <the lab's runs> --dashboard` in WSL and opens it in the browser.
  - Across a sweep it shows Pareto curves and TTFT against throughput. For a single run it shows timelines of each request.
  - The runs on your own GPU gain `--gpu-telemetry pynvml`. That fills the per-GPU plots and records power, which item 7 needs.
- **A live dashboard while a step runs (P1, S): built.**
  - Each AIPerf step has a *Watch live in AIPerf's dashboard* switch. With it on, the run gets `--api-port` and
    `--stats-interval 5`, and the app opens AIPerf's live page once it answers (about 12 s in).
  - The page closes with the run. AIPerf also serves its numbers as JSON, as Prometheus text and over a WebSocket,
    which the next stage reads.
  - It's opt-in because the stats interval prints a metrics block into the console every 5 s.
- **Observe: AIPerf as a named client (P2, M): built.** Observe reads that live feed.
  - It finds AIPerf on ports 9300–9309 while Live, reading `/api/metrics` and `/api/progress` every second.
  - The anonymous "other client" becomes "AIPerf · concurrency 8 · 62 %".
  - A small panel puts the client's view beside the server's:
    - TTFT and ITL from AIPerf against vLLM's own histograms;
    - AIPerf's throughput against the tokens of the requests the server finished (`request_generation_tokens`);
    - AIPerf's token counts against the server's.

    The gaps are the network, HTTP and the API server's work before the engine (the server's own TTFT already includes
    its queue), and tokenizer differences. The comparison starts when AIPerf's profiling phase does, because the server
    also counts the warmup requests that AIPerf doesn't. When your agents share the server in the
    window, the panel says the server's means mix them in, instead of naming a cause.
  - It's recorded in sessions, so a replay shows it, and Simulated mode's **Other client** reports like AIPerf.
  - Narration cards explain each gap when it appears.
- **A Grafana station (P2, M).**
  - One `docker compose` starts Prometheus, which scrapes vLLM's and AIPerf's `/metrics`.
  - It also starts Grafana, with vLLM's official dashboard and a "client against server" dashboard.
  - An optional OpenTelemetry collector shows the production path (`aiperf profile --otel-url`).

**Good first contribution:** a plot config for one lab: which of AIPerf's plots matter there, and how its runs are named.

## 3. CI

- **Built:** `.github/workflows/ci.yml` runs on `windows-latest`. It builds, runs the three test projects, and runs
  `tools/ci/check_content.py`: every generator reproduces its lab, chipcheck on every lab, and guidecheck. To save
  Actions minutes it runs only for a pull request into `main`, or by hand from the Actions tab. The real-GPU parts
  stay manual. See [CONTRIBUTING.md](https://github.com/joslat/tokenpath/blob/main/CONTRIBUTING.md).
- The second-machine test that was part of this item is [archived](#archived) until a second PC is available.

## 4. A docs site

**Prepared:** `mkdocs.yml` and a home page (`docs/index.md`) build the quickstart, the setup guide, the tour and the
roadmap into a site with search and a sidebar (MkDocs Material, `mkdocs build --strict` passes). The review logs are
built but stay out of the sidebar. `.github/workflows/docs.yml` publishes it to GitHub Pages when started by hand.

**Done:** Pages is on and the site is live at [azuresamurai.blog/tokenpath](https://azuresamurai.blog/tokenpath/); run the
workflow by hand to publish a change. MkDocs Material reaches end of life in May 2027; its successor, Zensical, reads the same
`mkdocs.yml`.

## 5. Review leftovers

**Done:** the flaky replay test, the tour restarted mid-move, glued names in the scrub, arrow keys in a vertical list,
Setup rows in a narrow window, Home and End, and `--observe replay:0`. See
[guide-review.md](guide-review.md#leftovers-fixed-on-the-improvements-branch).

Also done: **vLLM could refuse to start while Windows' display was idle** (medium). The labs sized vLLM's memory from
`nvidia-smi`'s free memory alone. In WSL, with the display asleep, `nvidia-smi` reported 7,737 MiB free while CUDA saw
about 7,100, so vLLM asked for more than it could get and stopped ("Free memory on device … is less than desired GPU
memory utilization"). Every step that starts vLLM (in Labs 2–5 and 10–12, and Observe's local server, which runs Lab 5's)
now also asks CUDA through PyTorch (`torch.cuda.mem_get_info`, what vLLM's own check reads), prints both readings and
sizes the budget from the smaller. It adds about 2 s to each start. Part of the gap is the question itself: asking opens
a CUDA context of about 150 MiB, as vLLM's check does too. When CUDA can't be read at all, the step says so and goes
on with nvidia-smi's number, so vLLM's own error explains what is wrong.

Also done: `ReplayViewTests.RecordWithTheButtonThenReplayFromThePage` failed now and then under load, and failed the
first CI run. The cause was a race, not the disk: a replay reset its narration after the player's thread had started,
so on a slow machine the thread could apply the recorded run's start first, and the "A run starts" card never fired.
The narration now resets inside the player's start, after the hub is cleared and before the first event plays; a test
holds that order.

**Still open:**
- (Low) After a walkthrough stop that opens another page, Back can't return to the tour's own page. No shipped tour has such
  a stop yet.

## 6. Observe: simulated GPUs, scenarios and assist mode

- **Simulated GPUs (built):** **on RTX 3070 ▾**, next to Simulated, picks the card the simulator models: the 3070
  as the labs measured it, your own card when Setup found another GeForce card, an L40S, A100, H100, H200 or B200
  from `content/gpus/`, or one imaginary card.
  - Only the card changes: its bandwidth, memory and power; a KV cache sized as vLLM's default 90% of memory would
    leave; prefill scaled by BF16 throughput; vLLM's default scheduler limits for the card (1,024 sequences and an
    8,192-token budget per step from 70 GiB, except the A100; 256 and 2,048 otherwise). The model and the fixed cost
    per step stay the 3070's.
  - Narration quotes the serving card's bandwidth and decode floor, in Live too (the card Setup found), and a
    recording keeps them.
  - The imaginary card (a B200 with twice the bandwidth) says "Imaginary" in the menu and on the GPU layer.
  - **Design an imaginary card…** at the end of the menu sets a card's bandwidth, memory and BF16 compute with three
    sliders. As you drag, it predicts one user's step (weight reads against the fixed cost), the speed-up over the
    3070, the KV cache room and prefill speed. Then it runs the agents on that card.
- **Scenarios (built):** **Scenario ▾** runs scripted situations on the card picked, from
  `content/observe/scenarios.json`. Each changes the simulated server (KV capacity, prefix caching, token budget,
  sequence limit), sets the agents and other traffic, and opens with a card saying what to watch; Narrate turns on.
  - KV cache pressure and preemption: the KV cache cut to 6,000 tokens for 16 agents, while another client keeps 4
    requests with 600-token answers going. vLLM starts a waiting request only when free blocks can hold the prompt
    tokens it computes in that step. So new calls queue, and preemption comes from running requests growing: a long
    answer needs a block every 16 tokens.
  - Prefix caching off: 16 agents with the same system prompt, prefilled 16 times.
  - One long prompt: another client's 12,000-token prompt ahead of 4 agents.
  - A burst: 16 agents and 48 other requests at once; run it again on a bigger card.
  - Tests check that each one shows its effect on the 3070 (a preemption, no hits, a late first token, a queue).
- **Stories (built):** recorded scenarios. A recording in `content/observe/recordings/` with a `.story.json` beside it
  (a title, a line about it, and narration cards in `narration.json`'s format) is listed in **Replay ▾** as
  "Story · title", after the sample. Its replay narrates with the story's cards, and with the usual ones too unless
  the story says `"general": false`. Cards can use `clock_s`, the recording's own time.
  - Three ship, all real runs on the 3070 (Qwen3 0.6B in vLLM). The first is the "One long prompt" scenario for real. Another
    client sends 12,000 random tokens and four agents start 0.3 s later. Their first token comes after 528 ms, 6 to 8×
    later than with nothing ahead, though their prompts were almost all in the prefix cache: every prefill step goes to
    the long prompt.
  - The second is the same run with `--long-prefill-token-threshold 1024`: the first token comes after 263 ms, about
    half. Late in the long prompt each step takes about 0.1 s, and the agents' plan calls average 12–19 ms per token
    instead of 7–10, so they end at about the same time. The long prompt's answer takes 1.21 s instead of 1.17 s.
  - Both are recorded on a busy GPU. An idle RTX 3070 drops its clocks after about 2 s, and a first recording that
    started from idle measured 807 ms and 1.45 s: the clocks coming back up, not the scheduler.
  - The third is the "KV cache pressure" scenario for real, with vLLM's KV cache cut to 375 blocks
    (`--num-gpu-blocks-override 375`). In one run of the 16 agents alone, the card queued up to 12 requests and
    preempted none.
  - With the other client's four long answers running first, it preempted 6 times and queued up to 14. The first
    tokens came after 2.8 s at the median and 3.6 s at most, and the run took 7.5 s.
  - The simulator's run of the scenario queues up to 16–19 and takes 6.8–7.1 s. How often it preempts varies more:
    2 to 8 times over two sets of 12 runs, with a median of 3 or 4. The 8 came on the first run of a set.
  - Three differences remain:
    - The simulator gives a request blocks for its whole prompt when it starts it, where vLLM gives blocks for each
      chunk as it prefills.
    - Its stand-in tokenizer counts about 4% more tokens than Qwen3's for these prompts, so in a cache this small it
      also preempts a little without the long answers.
    - It starts the other client and the agents together. In the recording, the long answers had each written
      about 40 tokens, some 0.2 s of decoding, before the agents started.
  - Tests check that every card of every bundled story shows, in order, when its recording plays, and recompute from
    the recordings the numbers the long-prompt cards quote.
  - `tools/observe/story_timeline.py` prints a recording's timeline in the time a card's `clock_s` reads (polls with
    prefix-cache hits, each call's TTFT and time per token, tools), and `--skeleton` writes a story file to fill in.
    CONTRIBUTING.md has the steps.
  - Next: more stories (a burst).
- **The chat path (built):** the stories showed a 2,200-token chat call spending about 45 ms outside vLLM's engine,
  where the simulator allowed 8 ms, Lab 11's figure for prompts sent as token ids. The guess was the chat template and
  tokenizing. Measured on the 3070 (vLLM 0.19.1, Qwen3-0.6B, the same cached prompt sent as chat and as token ids,
  back to back, twelve pairs per length), they add only 2.95 ms + 1.55 µs a token (the fit to the median gaps, within
  4% of each): 3.4 ms at 206 tokens, 11.7 ms at 5,426, about 6 ms at 2,200. The simulator now adds that to chat requests: the agents', and the other client's,
  which AIPerf sends as chat as the labs run it. The rest of the 45 ms comes with load: with four agent streams
  running alongside, the chat path's extra grew to about 12 ms (median, with a wide spread) and the whole first token
  took 45 ms as chat and 34 ms as token ids. The simulator models the waiting for the engine, not the API server's
  extra under load.
- **Assist mode (built):** **Assist** turns narration on, slows the simulator to ¼× (0.1×, ¼×, ½× and 1× are there
  in Simulated as well as in replays), and adds a **Now:** line under the buttons that explains the moment: a queue
  and its cause (KV cache full, or the token budget), a preemption, prefill, decode with its floor, a tool call. The
  line holds a few seconds unless the situation changes, so it can be read. Tools wait in simulated time, so slow
  time keeps their length. Only Simulated quotes a token's pace, from the engine's last step. A server's counters
  give only the mean over the last reading, whatever batch ran then, so in Live and replays the decode line points
  to the engine layer's ITL mean instead.
- **Prefill as Lab 11 measured it (built):** the simulator timed prefill at a fixed 15,000 prompt tokens/s, so a
  512-token prompt's first token came after 47 ms (Lab 11 measured 27) and a 15,000-token one's after 1,039 ms (Lab 11:
  1,183), counting the 9 ms Lab 11 spends outside the engine. It now has Lab 11's two parts for Qwen3-0.6B on
  the 3070: 29.7 µs a token through the weights, and attention, 3.12 ms per (1,000 tokens)², which grows with the
  square of the context and counts cached tokens too. Both scale with the card's BF16 compute. A request also spends
  8 ms in the HTTP request and vLLM's API server before the scheduler sees it, what Lab 11 measured beyond the
  engine's steps; it isn't counted as waiting. A chat request adds the chat path's time (below). A test checks the
  simulated TTFT against Lab 11's at 512, 2,048, 8,192 and 15,000 tokens.
- **Card-aware narration:** a card fires "Memory sets the pace" only where reading the weights is most of a step
  (the 3070, the L40S), and "The fixed cost sets the pace" where it isn't (A100 and up, for a 0.6B model).

## 7. Energy and cost per token

**Built in the reports.** The benchmarks on your own GPU record GPU readings (`--gpu-telemetry pynvml`), and AIPerf
works out energy per output token and tokens per joule from them. Each report then has an "Energy and cost per token"
section: the GPU's power, energy per output token, tokens per joule, and what a million output tokens cost in
electricity and on a cloud GPU, at prices you set.

**Built beside the Calculator's estimates.** Under the table, **Price a run in the Calculator** has a button per run.
It opens the Calculator's Cost step with the run's requests per second as one copy's load, its output and input
tokens, one GPU and its energy per token. The Cost step then shows the run's own cost per million output tokens, on a
rented GPU at the price and busy share set there and in electricity, and what share of the rented price the
electricity is. **Use the measurement** puts the run's numbers into the formula.

**Built for sweeps.** A sweep with GPU readings is priced level by level: a chart of the cost per million output
tokens against users, and the cheapest level that still meets the lab's p95 ITL and TTFT targets (Labs 2 and 5 set
them). It says how much cheaper that level's tokens are than one user's, and what the next level would save while
missing a target. **Price N users in the Calculator** sends that level to the Cost step.

**Not planned:** pricing the hosted endpoints' sweeps from their throughput. A hosted endpoint doesn't say which GPUs
serve it, how many, or what else they serve, so its throughput can't become a cost per token. Lab 1's report says the
same.

## 8. New labs

Each follows the same pattern: predict, measure on one GPU, explain the gap.

- **Structured output (built, Lab 10):** 20 order messages sent five ways, at one user and eight: the schema only in
  the prompt, with response_format json_schema, a new schema each time, and sampled at temperature 1 free and with the
  schema; with xgrammar, llguidance and, optionally, Outlines and a smaller model. On an RTX 3070 with Qwen3-1.7B: greedy
  free answers already matched the schema (20/20); sampled, 19/20 free and 20/20 with it; xgrammar cost +0.6% ITL at
  one user and +1.5% at eight, +2 ms per new schema and about 0.5 s for the first structured request after start-up;
  Outlines cost +840 ms per new schema and +43% ITL at eight users.
- **Long context (built, Lab 11):** Qwen3-1.7B with prompts of 512 to 15,000 random tokens, so the prefix cache never
  helps. The KV cache per token predicted from the config (112 KiB, as vLLM's log confirms); TTFT against prompt length,
  fitted as a + b·L + c·L², where attention was 43% of a 15,000-token prefill; ITL with a long context (9.5 to 13.6 ms,
  close to the time to read 1.72 GB of KV cache); and the pause a decoding user feels while another's long prompt is
  prefilled, with chunking off (1,765 ms), at vLLM's 2,048-token chunks (328 ms) and at 512 (92 ms). The total wait
  stayed about 1.76 s each time; smaller chunks cost the long prompt up to 14% more TTFT. What it measured corrected
  two tools. The Calculator now sizes attention by query heads × head size: Qwen3 0.6B's is 2,048 wide, twice its
  hidden size, so its estimate at 15,000 tokens rose from 42% of prefill to 59%, what Lab 11 measured. It is still an
  estimate: for the 1.7B it gives 34% against the measured 43%. And Observe's simulator prefills as Lab 11 measured
  (item 6).
- **Quantization (built, Lab 12):** with models Lab 2 already downloaded, nothing new. Qwen3-1.7B in BF16 against FP8
  that vLLM makes as it loads the model, and Qwen3-4B in 4-bit AWQ, each with a quality check (perplexity on a fixed
  text, top-token agreement with BF16, 20 questions). On an RTX 3070 with vLLM 0.19.1, FP8 made at load fit in 1.9 GiB,
  1.3 GiB less than BF16, and wrote nonsense (perplexity 7.4 million against 18.8, 0 of 20 answers), which only the
  quality check showed. The 4-bit 4B decoded at 8.5 ms per token against the BF16 1.7B's 10.2, for 2.3 times the
  parameters, but at eight users led by only 6%, mostly lost to its slower prefill; it answered 20 of 20 questions where the 1.7B got 19, with an 8.8%
  higher perplexity. An FP8 KV cache doesn't start on Ampere without the CUDA compiler. An optional section opens the
  Hugging Face pages of the 1.7B's own FP8 and 4-bit copies, downloads them only if C: has room, measures what 4 bits
  cost the same model, and removes them again.
- **Engines compared:** SGLang's RadixAttention against vLLM's prefix cache on the same agent workload; llama.cpp for
  CPU-only machines.
- **TensorRT-LLM:** build an engine and compare it with vLLM, on cards and drivers it supports.
- **LoRA:** many adapters on one base model, and what switching between them costs.

## 9. Share a card's results

**Built:** Lab 2's report offers a small "card result" JSON once both BF16 models are measured: the card, driver,
engine version, fixed cost per token, effective bandwidth, each model's ITL, the sweep's peak and the users within the
targets. *Save for a pull request* writes it to `community/results/`; `tools/community/make_table.py` turns those files
into the table in [community/README.md](https://github.com/joslat/tokenpath/blob/main/community/README.md), and the content checks keep it valid and up to date.

**Built for Labs 3 and 5:** a lab's report can declare a `share` block that names which of its values a result holds,
so any lab can offer one without new code. Lab 3's holds the KV cache, the TTFT with and without the prefix cache,
the hit rates with one prefix and with many, and the settings they depend on; Lab 5's holds the ITL at one user, the
bandwidth floor, the knee and the peak throughput, and counts only when the server running as the sweep started was
vLLM, not NIM. Each server records when it stops, so a measurement is credited to a server that was still up, and
the result reads that server at the start that answered the measurements, even if it was started again since (its
card on the Run tab then says which number the report reads). The card and driver come from Setup's reading. Each lab
has its own folder in `community/results/` and its own table.

**Still to do:** a first result from each card family.

## 10. AMD, Intel and Apple

**Should Tokenpath support them?** Yes, for the half of the labs that is about inference itself, designed in now and
built after item 1.

| Part | Vendor-neutral? |
|---|---|
| The physics: decode floor, KV cache, batching, prefix caching, speculative decoding (Labs 2–4) | Yes: they need an engine with an OpenAI-compatible API and metrics |
| The Calculator | Yes: it needs the card's numbers |
| Observe | Yes, with a vLLM server; the GPU panel needs the vendor's monitoring tool |
| AIPerf (Lab 1) | Yes: it's a client and works against any compatible endpoint |
| NIM, the GPU and NIM Operators, Dynamo, AIConfigurator (Labs 5–9) | No: these are NVIDIA's stack, which is what those labs teach |

What each vendor needs:

- **AMD:** vLLM has a ROCm build for recent AMD Instinct and Radeon cards. ROCm inside WSL covers only some Radeon
  cards, so native Linux (item 11) matters more here. A probe on `amd-smi` (AIPerf's `--gpu-telemetry amdsmi` reads
  the same), card files, and a planner.
- **Intel:** vLLM's XPU backend for Intel GPUs, a probe on `xpu-smi`, card files.
- **Apple Silicon:** vLLM doesn't use Apple's GPU; llama.cpp or MLX instead. Labs 2–4 would need versions written for those engines.

The order follows demand and testers: whoever has the card and runs the labs makes it real.

## 11. Native Linux and macOS, and releases

- **Native Linux (built):** the lab runner goes through a `ShellHost`: `WslHost` on Windows, `LocalBashHost` on
  Linux, which runs the labs' bash directly. Setup names the machine and its fixes for the host, paths map to
  themselves, keys come from the environment or `~/.inferencelabs.env`, and the commands that looked at Windows
  (Lab 5's driver check, the free-space checks in Labs 5 and 12) test where they run. `./start-labs.sh` builds and
  opens it. Tested by running the Linux build inside WSL (Setup, Lab 5's steps, the window under WSLg); reports from
  real Linux machines are welcome.
- **Releases (built):** `tools/release/package.py` publishes the app self-contained, for Windows x64 as a zip with a
  `Tokenpath.cmd` launcher and for Linux x64 as a tar.gz with `tokenpath.sh`, each with the content, the lab tools and
  the community folder. Pushing a version tag runs `.github/workflows/release.yml`, which attaches both to a GitHub
  release, so trying Tokenpath doesn't need the .NET SDK.
- **Next:** Lab 5's stations describe the WSL layer; on Linux they could describe the kernel and driver instead.
  macOS would run the Calculator, Observe's simulator and Lab 1 (no NVIDIA GPU there); it needs a `ShellHost` for
  zsh/bash on macOS and a build to test on.

## 12. Learning features

- **Progress export and import (built):** **Export progress…** on Start here writes one `.zip` with every lab's
  notebook and runs (with their logs), the Calculator's state and Observe's recordings, and a manifest. Setup's
  results, the card picked by hand, the app's error log and backups stay on the machine.
  - The export refuses a file that holds something shaped like a key (or the value of one set in the environment), in
    its text or its name, naming the file. It checks again as it writes, so a key a running step writes later is
    caught too.
  - **Import progress…** checks the whole file first: names that would leave `runs/` or that Windows can't make,
    duplicates, sizes, free space, the format. Then it lists what it would replace, lab by lab, and warns when the
    file has less of a lab done.
  - The import unpacks into a folder of its own. It saves the files it will replace in `runs/backups/`, with a list of
    what it adds. It moves those files aside, and only then moves the new ones in. A file in use, or any other
    failure, puts everything back.
  - A notebook's run folders are renamed for the new machine.
  - **Undo…**, or importing a backup, restores exactly what was there.
  - It refuses while a step runs. No other page opens until it ends, and the pages that held the old notebooks open
    again from the imported ones.
- Next: spaced repetition of the explain-it-back questions across labs.
- More Recall-mode cards in the Calculator.

## 13. Observe extras

- **Two recordings side by side (built, as data):** **Replay ▾ → Compare two runs…** reads two session files and
  puts them on the same axes, timed from each run's start: tokens per second, requests waiting, KV cache used and
  each call's TTFT, with a table (card, agents, run time, calls, TTFT p50 for plan and for answer calls, ITL, tokens
  per second, most waiting, prefix hits, failures) and sentences on what differs and why, naming the cards when they
  differ. Two full scenes playing in step is still to do.
- **A replay exported as a GIF (built):** **● GIF**, during a replay, records the scene (not the toolbar) at 8 frames
  a second, up to 90 s, 1,200 px wide. Each frame is encoded as it comes: one palette with the app's colours, only
  the rectangle that changed, and unchanged pixels inside it transparent. A busy scene costs about 20–40 KB a frame:
  the bundled 16-agent sample at ¼× is about 1.6 MB, a one-agent run at 2× about 200 KB. A video
  export is still to do.
- **A router with two replicas (built, in Simulated mode):** **1 replica ▾** next to the card picker puts two
  engines behind a router, each a full simulated engine with its own batch, KV cache and prefix cache, drawn side by
  side with each request's route. Round-robin sends requests in turn; KV-aware, like Dynamo's router, sends each to
  the replica whose cache holds the longest start of its prompt (the less loaded one on a tie), unless that replica
  holds more than 4 requests beyond the other. Two scenarios differ only in the routing (12,000-token caches, 16 agents
  run three times). Measured in the app over five runs each: round-robin 62–67% prefix hits, with 8 to 10 agents
  per run split over both replicas; KV-aware 81–88%, with 0 to 2. With the default 20,000-token caches the gap
  shrinks (85% against 89% in a deterministic test): routing matters when caches are tight. Two narration cards explain the router and the hit rates. Approximations:
  the router reads each replica's block table instantly (Dynamo learns it from KV events, with a delay), and its
  load guard isn't Dynamo's cost function.

## 14. Accessibility and polish

- Every action reachable from the keyboard, and names for screen readers on the custom-drawn parts.
- A light theme.
- Translations of the lab text.

## Archived

Ideas put aside until something changes.

- **A second-machine test** (was part of item 3): someone other than the author runs the [quickstart](quickstart.md)
  on a fresh PC with an NVIDIA card and notes every place it stumbles. Archived until a second PC is available: so
  far the setup has only been run on the author's PC.

---

The timeline at the top is drawn by `tools/docshots/make_roadmap.py` (`python tools/docshots/make_roadmap.py`, needs Pillow): an animated GIF and a still PNG in `docs/img`. Its items mirror this page, so change both together.
