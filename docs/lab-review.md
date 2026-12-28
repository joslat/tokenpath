# Tokenpath: correctness review of the nine labs

Reviewed 26 Dec 2026. Read-only review: nothing in the repo was fixed. One side effect is disclosed at the end.

Evidence used:

- Lab content: `content/labs/lab1.json` … `lab9.json`, `content/glossary.json`, `content/k8s/*.yaml`, `content/lab4/*`, the generators in `tools/labgen/`.
- App code: `Views/StepView.cs`, `Views/LabContext.cs`, `Views/ReportView*.cs`, `Views/ConsoleView.cs`, `Services/WslRunner.cs`, `Services/AiperfResult.cs`, `Model/*.cs`.
- Real outputs of 23 Dec under `<scratchpad>\fx\runs\` (called `<fx>` below), the user's own Lab 1 runs in `runs\lab1`, and Lab 2 developer fixtures.
- `--help` of AIPerf 0.15.0 and Dynamo 1.8.0 in WSL; the chart archives and NGC metadata saved in the scratchpad on 23 Dec.
- The artifact "Inference labs and watch list" (read in full).
- Headless report renders of all nine labs.

Each issue says whether it is **confirmed** (seen in real output, `--help` or code) or **suspected** (reasoned, not observed).

## Are all the labs done?

All nine labs exist with status `ready`, and the generators reproduce `content/labs/lab2–9.json` byte for byte. They are not all correct:

- Lab 4's baseline benchmark fails in the app as written (one blocker).
- Lab 5's NIM half and Lab 9's Helm steps have never run as written on this PC and are likely to fail for reasons the labs don't explain.
- The 23 Dec "end-to-end" verification ran the commands without the app's `set -e -o pipefail`, so it could not see the Lab 4 failure (X-1).
- Several teaching texts state results that the real runs contradict (Labs 1, 3, 4, 7).

## Summary

| Lab | Status | Blocker | Major | Minor |
|---|---|---|---|---|
| 1 Hosted endpoint with AIPerf | works with issues | 0 | 1 | 6 |
| 2 Decode floor, throughput–latency | works with issues (no in-app runs exist) | 0 | 2 | 2 |
| 3 Prefix caching | works with issues | 0 | 2 | 1 |
| 4 Speculative decoding | broken in places | 1 | 1 | 2 |
| 5 NIM on your PC, AIPerf | broken in places; NIM half unverifiable here | 0 | 3 | 4 |
| 6 AIConfigurator | works | 0 | 0 | 2 |
| 7 Dynamo mocker, KV routing | works with issues | 0 | 1 | 2 |
| 8 TP2 or two replicas | works with issues | 0 | 2 | 5 |
| 9 Kubernetes, CPU only | unverifiable here; Helm steps likely to hang | 0 | 1 | 5 |
| Cross-cutting and glossary | | 0 | 1 | 7 |
| **Total** | | **1** | **14** | **36** |

Severity: blocker = a step fails or the report shows a wrong number; major = misleading teaching, an incorrect claim, or a likely failure; minor = wording or polish.

---

## Cross-cutting

### X-1 The 23 Dec verification did not run commands the way the app does
- **Severity:** major. **Confirmed.**
- **Location:** the harness scripts in the scratchpad (`lab3_run.sh` … `lab8_run.sh`, `lab9\run_steps.py`); compare `Services/WslRunner.cs` (`ScriptBuilder.Build`, around line 218).
- **Evidence:** the app wraps every command as `__il_main() { …; set -e -o pipefail; …; <command> }; __il_main < /dev/null` under `setsid -w bash -l -s`. The harness ran `bash cmd.sh` with only `export PATH…; source …/activate; cd …`: no `set -e`, no `pipefail`, no `/dev/null` stdin. The Lab 9 harness also exported `GODEBUG=tlsmlkem=0`, `KUBECONFIG` and `HELM_*`, which the app does not.
- **Root cause:** the harness copied the commands but not the wrapper.
- **Consequence:** "ran end to end" does not cover errexit and pipefail behaviour. L4-1 is a direct result. L9-1 was hidden the same way. The Lab 7 console logs in `<fx>` show `ls: cannot access 'runs/lab7/cluster-*/*/frontend.log'` because the harness used a different runs folder, so Lab 7's routing analysis has never run as written from start to finish (L7-3).
- **Fix:** after the content fixes, re-verify with the app's own runner (the headless `InferenceLabs.exe --run-step <id>` option, or a harness that feeds `ScriptBuilder.Build`'s exact text to `wsl.exe --exec setsid -w bash -l -s`). I audited every command in all nine labs for errexit, pipefail, no-TTY and `/dev/null`-stdin hazards. The ones that bite are L4-1 (certain) and L9-3 (a race).

### X-2 The "N users" bubble fires about 11 times per sweep level
- **Severity:** minor. **Confirmed.**
- **Location:** `tools/labgen/make_lab4.py:88`, `make_lab5.py:293`, `make_lab8.py:129` (`"pattern": "concurrency[_ ](\\d+)"`, `once: False`).
- **Evidence:** matches per run in the real console logs: Lab 4 bench steps 33 (3 levels), Lab 5 sweep 66 (6 levels), Lab 8 sweeps 44 (4 levels).
- **Root cause:** AIPerf prints the `concurrency_N` path on about 11 lines per level.
- **Fix:** use Lab 2's one-line-per-level pattern: `metrics export enabled: .*/concurrency_(\\d+)/` (the real line is `Record metrics export enabled: …/concurrency_1/…`).

### X-3 "Say it in one sentence" asserts steps that may not have run
- **Severity:** minor (Lab 5's case is major, see L5-3).
- **Location:** `say` in `make_lab9.py` ("I installed the NIM Operator and applied a NIMService: it created the Deployment, Service and storage…").
- **Root cause:** only `{=value}` placeholders show an X when a run is missing; plain sentences don't depend on any run.
- **Fix:** tie each claim to a value. For Lab 9, add a text value such as `dep: {"step":"nimservice","text":"out:(deployment\\.apps/llama-8b)"}` and write "…it created {=dep}…", so a missing run shows the X.

### X-4 Whole numbers print with one decimal in "Predicted versus measured"
- **Severity:** minor. **Confirmed** in the renders: "16.0 GPUs" (Lab 6), "16.0 users" (Lab 5), "52.0" (Lab 7), "36.0 %" (Lab 9).
- **Location:** the predictions table in `Views/ReportView.Generic.cs`.
- **Fix:** format the measured value with `0.##`, or honour an optional `fmt` on the prediction.

### Glossary (`content/glossary.json`)
- **G-1, minor.** `terms["NVLink"]`: "around 10× the bandwidth of PCIe". An H100's NVLink is 900 GB/s against 128 GB/s for PCIe Gen5 x16, about 7×. Fix: "about 7× the bandwidth of PCIe Gen5 on an H100".
- **G-2, minor, confirmed.** `terms["safetensors"]`: "Their size on disk is close to what the GPU reads per decode step." Not true for Qwen3 (see L2-1). Fix: add "unless the file stores a tied output matrix twice, as Qwen3's do; vLLM's 'Model loading took' line is the number to use".
- **G-3, minor.** Global bubble `conn-refused` says "For calibration runs: start the mock server first (step 5)". Global bubbles apply to every step of every lab (`StepView.cs:403`), so this text appears in Labs 2–9 too. Fix: "Nothing is listening on that port: start the server step this benchmark needs, and wait until it shows ready."
- **G-4, minor.** `terms["speculative decoding"]`: "The output is exactly what the big model alone would produce." True for greedy decoding; with sampling it has the same distribution, not the same text. Fix: "…the same output distribution as the big model alone (identical text at temperature 0)".

---

## Lab 1: Benchmark a hosted endpoint with AIPerf

Hand-written. Checked against the user's 18 real runs.

### L1-1 The noise floor and the one-sentence summary ignore a 28% ITL swing
- **Severity:** major. **Confirmed.**
- **Location:** `Views/ReportView.cs:136–141, 158, 205–206`.
- **Evidence:** user's runs: ITL p50 25.6 ms (baseline, ISL 500), 18.5 ms (repeat of the baseline), 19.2 ms (ISL 4000). The tile shows "Noise floor 0.9%" (TTFT only). The sentence reads "ITL stayed near 25.6 ms whatever the prompt length… My baseline moved 0.9% on its own".
- **Root cause:** the tile's headline and the sentence use `noiseTtft` only; `noiseItl` (−27.7%) is computed but only shown in the small print.
- **Fix:** headline = `max(|noiseTtft|, |noiseItl|)` and label which metric it came from. Sentence: "ITL ranged from {min} to {max} ms across prompt lengths; the repeat alone moved it {noiseItl}%, so I can't separate a prompt-length effect from noise." Use the "stayed near" wording only when the ITL spread is inside the noise.

### L1-2 `cal-c4` says TTFT rises from queueing; it doesn't
- **Severity:** minor. **Confirmed.** `lab1.json`, step `cal-c4`, `explain` and `watch` ("Prefills queue behind each other, so TTFT rises too", "TTFT up (queueing)").
- **Evidence:** TTFT p50 67.3 ms at 4 users against 66.3 ms at 1.
- **Root cause:** the mock sleeps its 40 ms base before taking the prefill lock, and a 25 ms prefill rarely overlaps another in a closed loop of four.
- **Fix:** "TTFT barely moves: four 25 ms prefills rarely collide. ITL is what rises."

### L1-3 The `moe` run is recorded under the wrong model
- **Severity:** minor. **Confirmed.** `Views/StepView.cs` (`Model = _s.IsHosted ? _ctx.Param("model") : ""`).
- **Root cause:** the record always takes the `model` parameter, but the `moe` step sends `{{moe_model}}`.
- **Fix:** read the model from the step's expanded command (`--model X`) or add an optional `modelParam` to the step.

### L1-4 "2–3 tokens per chunk" is stated as fact
- **Severity:** minor. **Confirmed.** `lab1.json`, step `baseline`, `after`; also the Lab 4 report text block in `make_lab4.py` ("Lab 1's Nemotron streamed about 2.5 tokens per chunk: that was its own built-in draft heads (MTP)").
- **Evidence:** inter-chunk ÷ ITL in the user's runs is 1.0 (baseline) to about 2.0 (`moe`). Lab 1's own "cannot conclude" list says MTP is only suggested.
- **Fix:** "This endpoint may send more than one token per chunk: compare inter-chunk latency with ITL." In Lab 4: "…which would fit built-in draft heads (MTP); Lab 1 couldn't confirm it."

### L1-5 A prediction hint mixes units
- **Severity:** minor. `lab1.json`, prediction hint "40 + 500 ÷ 20,000 s" (the user answered "1-2").
- **Fix:** "40 ms + 500 ÷ 20,000 s (= 25 ms)".

### L1-6 "Mostly network" for a 324 ms intercept with a 45 ms round trip
- **Severity:** minor. `ReportView.cs`, the one-sentence summary ("intercept ≈324 ms is mostly network and gateway: my measured round trip was 45 ms").
- **Fix:** "…about 45 ms of it is the network round trip; the rest is gateway, queueing and fixed overhead at the provider."

### L1-7 The uv installer edits the shell profile
- **Severity:** minor. **Suspected** (installer default). `lab1.json`, step `uv`: `curl -LsSf https://astral.sh/uv/install.sh | sh`; the text says "nothing system-wide".
- **Root cause:** by default the installer appends a PATH line to `~/.profile`/`~/.bashrc`. The app sets PATH itself, so the edit isn't needed.
- **Fix:** `curl -LsSf https://astral.sh/uv/install.sh | env UV_NO_MODIFY_PATH=1 sh`, or say in `explain` that it adds one PATH line to the shell profile.

---

## Lab 2: Decode floor and the throughput–latency curve

No in-app runs exist (`runs/lab2` holds an empty notebook). Checked against developer fixtures (no console logs, no `q4` run) and read-only WSL checks.

### L2-1 The `weights` step measures bytes that vLLM doesn't load
- **Severity:** major. **Confirmed.**
- **Location:** `make_lab2.py:212` (`explain`: "Those bytes are what each decode step reads") and `:241` (bubble "Floor = {2} GB ÷ 448 GB/s").
- **Evidence:** `du` on the cached safetensors: Qwen3-0.6B 1.50 GB, Qwen3-1.7B 4.06 GB. vLLM's log: "Model loading took 1.12 GiB" (1.20 GB) and 3.22 GiB (3.46 GB). The rest of the lab and the report use 1.2 GB / 3.4 GB and floors of 2.7 / 7.7 ms; the step's own numbers give 3.3 / 9.1 ms.
- **Root cause:** Qwen3 ties the output matrix to the embedding, but the files store it twice (0.31 GB and 0.62 GB extra).
- **Fix:** keep the step, change the texts. `explain`: "…then adds up their safetensors files. For Qwen3 that is more than the GPU holds: the files store the output matrix separately, but it is the same tensor as the input embedding, so vLLM loads it once. Step 4's 'Model loading took' line is the number the floor uses." Bubble: "On disk. vLLM will load less (tied output matrix); the floor comes from its 'Model loading took' line."

### L2-2 Lab 2's server steps can stall on the Hugging Face Hub
- **Severity:** major. **Suspected** (likely on this PC).
- **Location:** `make_lab2.py`, steps `serve-small`, `serve-big`, `eager`, `q4`: no `HF_HUB_OFFLINE=1`. `common.py:37` sets it for Labs 3–5 and its annotation at line 52 says why.
- **Root cause:** Lab 2 has its own command strings and predates the fix.
- **Fix:** add `export HF_HUB_OFFLINE=1 VLLM_NO_USAGE_STATS=1 DO_NOT_TRACK=1 HF_HUB_DISABLE_TELEMETRY=1` (reuse `common.ENV` and its annotations). For `q4`, do the cache-first download first, then export it.

### L2-3 The torch.compile bubble never fires
- **Severity:** minor. **Confirmed.** `make_lab2.py:93`: `torch\\.compile takes ([\\d.]+) ?s in total`.
- **Evidence:** vLLM 0.19.1 logs "torch.compile took 30.48 s in total".
- **Fix:** `torch\\.compile (?:takes|took) ([\\d.]+) ?s in total` (`Services/ServerLog.cs` already accepts both).

### L2-4 No "port taken" bubble in Lab 2's server steps
- **Severity:** minor. `common.py:111` has the rule; Lab 2 doesn't use it.
- **Fix:** append `common.SERVER_BUBBLES` to Lab 2's server steps.

---

## Lab 3: Prefix caching for agents

Ran on 23 Dec; the report renders ×4.9 TTFT, 89% hits, +68% throughput, 5.9 prefixes fit.

### L3-1 The report says ITL barely changes; its own table shows +37%
- **Severity:** major. **Confirmed.** `make_lab3.py:220` ("ITL barely changes, because decoding reads the same KV either way").
- **Evidence:** ITL p50 11.5 ms with the cache, 15.7 ms without, 15.0 ms with many prefixes.
- **Root cause:** without the cache, 4,000-token prefills share the engine with decoding, so every decode step waits behind them.
- **Fix:** "TTFT is where the cache shows most. ITL improves too: without the cache, long prefills share each engine step with decoding."

### L3-2 The `many` hint predicts about twice the measured hit rate
- **Severity:** major. **Confirmed.** `make_lab3.py:190` (hint "prefixes that fit ÷ 16, roughly") and the step's `explain` ("N ÷ pool").
- **Evidence:** 5.9 ÷ 16 = 37%; measured 19.5%. The server log shows "GPU KV cache usage: 77.0%" with 4 requests running.
- **Root cause:** requests in flight pin their own KV (4 × about 4,500 tokens of a 23,424-token cache), leaving room for about one idle prefix.
- **Fix:** hint: "(cache − users × request size) ÷ prefix size gives the idle prefixes that fit; divide by 16". `explain`: add "The requests in flight hold KV too, so fewer idle prefixes fit than the cache size suggests."

### L3-3 "About twice what fits" is 2.7×
- **Severity:** minor. `make_lab3.py:72`. 16 × 4,000 = 64,000 tokens against 23,424.
- **Fix:** "nearly three times what fits".

---

## Lab 4: Speculative decoding

### L4-1 `bench-base` fails before AIPerf starts
- **Severity:** blocker. **Confirmed** (by running the app's exact wrapper in WSL on the same pipeline: exit 1, the next line never ran).
- **Location:** `make_lab4.py:29`: `SNAP = "curl -s http://127.0.0.1:{{port}}/metrics | grep '^vllm:spec_decode' > {{run_dir}}/"`.
- **Evidence:** the baseline server exposes no `vllm:spec_decode*` metrics: `<fx>\lab4\bench-base\…\before.prom` and `after.prom` are 0 bytes. `grep` then exits 1; with `set -e -o pipefail` the step ends there.
- **Consequence:** no baseline run, so the report values `b1`, `bt16`, `speed1`, `stepcost` and `gain16` are missing. The harness missed it (X-1).
- **Fix:** `SNAP = "curl -s http://127.0.0.1:{{port}}/metrics | awk '/^vllm:spec_decode/' > {{run_dir}}/"`. awk exits 0 on no match, and a dead server still fails the step through curl. Update the annotations for the new chips and rerun `chipcheck.py`. Also make `content/lab4/accept.awk:3` robust to an empty first file: `FILENAME == ARGV[1] { before[$1] = $NF; next }`.

### L4-2 n-gram "tokens per step" counts only the steps that drafted
- **Severity:** major. **Confirmed.**
- **Location:** `content/lab4/accept.awk:14` (`1 + accepted / drafts`); `bench-ngram` `after` text; the report row.
- **Evidence:** n-gram drafted on 7,181 steps while about 48,000 tokens were generated (EAGLE-3: 36,710 drafts). The report shows "n-gram 25% accepted, 1.76 tokens per step"; over all steps it is about 1.13. Measured ITL is 12.01 ms against 10.21 ms for the baseline. The server log says "Async scheduling not supported with ngram-based speculative decoding and will be disabled."
- **Root cause:** n-gram proposes a draft only when it finds a match; the formula divides by drafting steps. The slowdown has a second cause the lab doesn't mention (async scheduling off).
- **Fix:** snapshot `vllm:generation_tokens_total` too (`awk '/^vllm:(spec_decode|generation_tokens_total)/'`). In `accept.awk` print two more numbers: share of steps that drafted = drafts ÷ (generated − accepted), and overall tokens per step = generated ÷ (generated − accepted). Use the overall figure in the report. Add a bubble on `Async scheduling not supported with ngram` and change the `after` text to: "n-gram drafted on only N% of steps, and vLLM turns async scheduling off for it, so ITL can end up above the baseline."

### L4-3 The benchmark steps aren't gated on their server
- **Severity:** minor. **Confirmed.** `make_lab4.py:156, 187, 199, 229`: no `"target"`.
- **Root cause:** Labs 2, 3 and 7 set `target`; Lab 4 doesn't. A benchmark can run against the wrong server on the same port.
- **Fix:** `"target": "serve-base"` for `bench-base`, `"serve-eagle"` for `bench-eagle` and `synth-eagle`, `"serve-ngram"` for `bench-ngram`.

### L4-4 Small text mismatches
- **Severity:** minor. **Confirmed.**
- The speed tile's `sub` hard-codes "faster:" even when the ratio is below 1 (n-gram). Fix: "ITL ratio, baseline ÷ this".
- `serve-eagle` `watch` says "Two 'Model loading' lines' worth"; the log has one line ("Model loading took 3.47 GiB"). Fix: "One 'Model loading' line, about 0.25 GiB more than the baseline's."
- "Every run" shows Output "256/?" because `max_tokens` is passed in `--extra-inputs`. Fix: use `--osl 256`, or have the table read `max_tokens` from the extra inputs.

---

## Lab 5: A NIM on your own PC, then AIPerf on it

The vLLM half ran on 23 Dec and its report is right (ITL 4.63 ms, KV 20,432 tokens, knee 16 users, goodput 5.59 req/s). The Docker and NIM steps have never run.

### L5-1 The NIM will most likely fail on the driver, not on memory
- **Severity:** major. **Suspected, with strong evidence.**
- **Location:** `make_lab5.py:18` (`why`: "the honest expectation is a refusal"), `:140` (`profiles` `after`: "NIM asks for more memory per GPU than this card has, before it loads a byte"), the bubbles of `profiles` and `nim`.
- **Evidence:** the NGC page saved on 23 Dec (`scratchpad\ngc_vllm-model-free-nim.json`) lists "NVIDIA GPU driver | 580 or later", "CUDA SDK 12.9 or later", label `vllm-0.32.0`. This PC has driver 560.94 (CUDA 12.6), which is the reason Labs 2–5 pin vLLM 0.19.1.
- **Root cause:** the lab assumes the failure mode is a profile refusal. With this driver the container probably fails at start with a CUDA or driver requirement error. No bubble matches that, and the texts would explain it wrongly.
- **Fix (generator):**
  - `docker-gpu`: add a bubble on the driver it already prints, e.g. pattern `, (5[0-7]\\d\\.\\d+), \\d+ MiB`, title "Driver {1}: older than the NIM asks for", text "vllm-model-free-nim 2.1.x lists driver 580+ and CUDA 12.9+. Expect steps 4 and 5 to stop with a driver or CUDA error, not a profile decision. Updating the Windows driver is your choice; section 3 works either way."
  - `profiles` and `nim`: add an error bubble `(?i)unsatisfied condition|requirement error|driver version is insufficient|nvidia-container-cli` → "Driver too old for this NIM".
  - Reword `why` and the `profiles` `after` to list three possible outcomes: a driver error, a profile refusal, or the NIM serving.
  - The lab must not update the driver itself.

### L5-2 The `nim` service can never become ready
- **Severity:** major. **Confirmed in code.**
- **Location:** `make_lab5.py:165`: `"readyPattern": "Application startup complete|Uvicorn running"`; `Views/StepView.cs:497`: `item.Text.Contains(ready)`.
- **Root cause:** `readyPattern` is a plain substring, not a regex, so a string containing `|` never matches. The step would stay "starting" and never get a run record.
- **Fix:** `"readyPattern": "Application startup complete"`. Alternatively make `StepView` use `Regex.IsMatch`; every other pattern in use is regex-safe.

### L5-3 The one-sentence summary says a NIM ran, whatever happened
- **Severity:** major. **Confirmed.** `make_lab5.py:401`: "I ran a NIM on my own workstation and benchmarked it with AIPerf… NIM read the GPU and judged its profiles against it".
- **Evidence:** the rendered report prints this from a vLLM-only run.
- **Fix:** "I tried NVIDIA's model-free NIM on my own workstation and benchmarked the engine inside it, vLLM, with AIPerf. [What the NIM did with my card: …] Then the curve: …". Leave the bracket for the user to fill, or drive it from a text value captured in the `profiles` step.

### L5-4 `smoke` and `sweep` have no gate and fail silently
- **Severity:** minor. `target` is unset on purpose (either server may be up), but `curl -s` prints nothing when no server listens.
- **Fix:** `curl -sS` in `smoke`; start `sweep` with `curl -sf http://127.0.0.1:{{port}}/health > /dev/null || { echo 'No server on port {{port}}: start step 5 or 7 first.'; exit 1; }`.

### L5-5 The NIM container can outlive its step
- **Severity:** minor. **Suspected.** `nim` step: `docker run --rm …` without `--name`; `cleanup` only removes the image.
- **Root cause:** Stop sends INT, TERM, then KILL to the process group (`WslRunner.cs:101`). If the container needs longer than the INT and TERM windows, KILL ends only the docker client and the container keeps the GPU and port 8000. `docker image rm … || true` then hides "image is being used".
- **Fix:** add `--name il-nim` to `nim`; start `cleanup` with `docker rm -f il-nim 2>/dev/null || true`. Optionally add `docker logout nvcr.io` and mention `~/.cache/nim`.

### L5-6 The licence terms aren't mentioned
- **Severity:** minor. `profiles` is the first step that pulls the image. The NGC page says its use is governed by the NVIDIA Software License Agreement and the Product-Specific Terms for NVIDIA AI Products. Neither `lab5.json` nor `lab9.json` mentions a licence.
- **Fix:** one sentence in the `profiles` `explain` with the two names, so the user accepts knowingly.

### L5-7 `plot` uses a relative `runs/` path
- **Severity:** minor. `D=$(ls -td runs/lab5/sweep/*/ | head -1)`. Fine in normal use (the app runs from the repo root); wrong with a `--runs` override. Same pattern as L7-3.
- **Fix:** derive it from the run folder: `D=$(ls -td {{run_dir}}/../../sweep/*/ | head -1)`.

---

## Lab 6: Multi-GPU on paper (AIConfigurator)

Ran on 23 Dec. Every value, table column and Pareto chart checks out against the console logs and CSVs (disagg 762.98 tok/s/GPU at ×1.54; agg 3,992.34 at ×1.44; H100 608.58, ratio 1.25; 16 against 22 GPUs; `tp1pp1`/`tp4pp1`; 4 prefill workers and 1 decode worker; 4 × `tp2pp1`).

### L6-1 "The engine inside most LLM NIMs"
- **Severity:** minor. `make_lab6.py`, annotation of `--backend {{backend}}`.
- **Root cause:** unverifiable and at odds with the glossary, which lists three engines; the NIM used in Lab 5 is vLLM-based.
- **Fix:** "TensorRT-LLM here, one of the engines NIMs use."

### L6-2 Every sizing run fetches `config.json` from Hugging Face
- **Severity:** minor. **Suspected.** Steps `support`, `agent`, `chat`, `older`, `recommend` (and Lab 8's AIConfigurator steps).
- **Root cause:** WSL's TLS to huggingface.co hangs intermittently on this PC. An error bubble covers "timed out|Connection reset", but a silent hang shows nothing.
- **Fix:** prefix each with `timeout 300`, and extend the bubble text: "If it hangs with no output, stop and run again."

---

## Lab 7: Dynamo mocker, KV-aware routing

Ran on 23 Dec. Round-robin 521 ms mean TTFT, KV 138 ms (×3.8), p95 2,798 against 187 ms (×14.9), 52 blocks cached per request.

### L7-1 The big-cache comparison changes the simulated GPU's speed, and the texts don't say so
- **Severity:** major. Numbers **confirmed**; the cause is **suspected**.
- **Location:** `make_lab7.py:265` (`watch`: "TTFT close to step 5's"), `:281` (hint "close to KV routing?"), the `bench-rr-big` `after`, and the report's compare block.
- **Evidence:** `bench-rr-big`: TTFT 71 ms, ITL p50 9.38 ms, 1,545 tok/s. `bench-kv`: TTFT 138 ms, ITL 33.2 ms, 459 tok/s. So round-robin with big caches is not "close to" KV routing: it is twice as fast on TTFT and 3.4× on throughput, and ITL changed 3.5× although nothing about decoding should have.
- **Root cause (suspected):** the mocker's default timing model ("hardcoded polynomials" in `--help`) makes decode time a function of the fraction of KV blocks in use. With 4,096 blocks the cache is nearly empty and decode runs at the polynomial's minimum (9.38 ms); with 256 blocks it is nearly full (about 33 ms). I did not read the mocker's source here. A real GPU's decode step doesn't get faster because the cache is larger.
- **Fix:** make the optional section a like-for-like pair and explain the artefact.
  - Add `cluster-kv-big` and `bench-kv-big` (`--router-mode kv`, `{{blocks_big}}`), and compare round-robin-big with KV-big.
  - `after`: "The mocker's decode time depends on how full the KV cache is, so both big-cache runs decode faster than steps 3 and 5. Compare step 7 with step 9 only."
  - Change the `watch` text and the hint to match, and add the new row to the compare block.
  - Alternative: drive this lab's mocker with `--ais-perf-model` as Lab 8 does, so timings don't depend on the fill fraction.

### L7-2 The routing analysis counts more than the measured run
- **Severity:** minor. **Confirmed.** `make_lab7.py:52–53`.
- **Evidence:** `routes.log` has 216 lines for a 200-request run (16 warm-up requests). 32 of them have `overlap_blocks=0`, which pulls the average to 52 blocks; a rerun against the same cluster would add its requests too.
- **Fix:** record the log length before the benchmark and analyse only what follows: put `LOG=…` and `N0=$(wc -l < $LOG)` before `aiperf`, then `tail -n +$((N0 + 1)) $LOG | sed … | grep 'route request completed' > …`. Warm-up lines stay; say so in the text, or drop the first 16.

### L7-3 The analysis lines have not run as written
- **Severity:** minor. **Confirmed** as a gap.
- **Evidence:** `<fx>\lab7\bench-*\…\console.log` contain `ls: cannot access 'runs/lab7/cluster-*/*/frontend.log'` and an empty "requests per worker:"; `routing.txt` was produced afterwards. In the app the relative path should resolve, because the command runs from the repo root.
- **Fix:** use `{{run_dir}}/../../cluster-*/*/frontend.log`, and include this step in the re-verification of X-1. I checked the `uniq -c` and awk output formats by hand against the real `routes.log`: the two bubbles and the `routing.txt` regexes match.

---

## Lab 8: TP2 or two replicas?

Ran on 23 Dec. The report values check out (×1.42 at batch 1, 6,065 against 5,461 tok/s/GPU on H100, 653 against 44 on L40S, simulated 12,378 against 9,912 tok/s at 128 users).

### L8-1 A warning bubble fires on every clean sweep
- **Severity:** major. **Confirmed.** `make_lab8.py:130`: `{"pattern": "(?i)error|failed", "kind": "warn", "title": "Errors in the run", …}`.
- **Evidence:** 24 matching lines in each real sweep log, all benign: `worker_errors=0`, "Processed 7 valid requests and 0 errors", "Request Error Rate (%)".
- **Fix:** delete the rule. The global `err-rate`, `err-summary` and `conn-refused` bubbles already cover real errors.

### L8-2 The sweeps aren't tied to their simulation
- **Severity:** major. **Confirmed** in content; the failure itself is a user-order mistake.
- **Location:** `make_lab8.py:304, 329`: `sweep-tp1` and `sweep-tp2` have no `"target"`.
- **Root cause:** both simulations use port 8002 and the same model name. Running `sweep-tp1` while `sim-tp2` is up records TP2 numbers as "2× TP1", and nothing in the report shows it.
- **Fix:** `"target": "sim-tp1"` and `"target": "sim-tp2"`, as Lab 7 does.

### L8-3 An expected traceback raises a red "Python error" bubble
- **Severity:** minor. **Confirmed.** Step `two-l40s`.
- **Evidence:** the real log has the expected `KeyError: "Unknown hardware profile 'l40s'…"` traceback. The step's info bubble says "A traceback you can ignore", and the glossary's global `traceback` rule also fires, because every matching rule fires (`BubbleMatcher`, `StepView.cs:22–33`).
- **Fix:** add an optional `suppress` list of global bubble ids to the step schema and set `["traceback"]` here. A content-only alternative is to end the command with `2>&1 | grep -v '^Traceback (most recent call last)'`; don't filter by indentation, because the result lines the report reads ("    Best Experiment Chosen: …") are indented too.

### L8-4 The `sim128` hint overshoots by about 75%
- **Severity:** minor. **Confirmed.** `make_lab8.py:372`: "128 users across two GPUs, at about step 2's ITL or a bit more".
- **Evidence:** 128 × (1000 ÷ 7.3 ms) ≈ 17,500 tok/s; measured 9,912 (ITL 11.9 ms, plus prefill time).
- **Fix:** "128 ÷ ITL, but ITL grows with 64 users per GPU (each step also reads their KV), and users spend part of the time in prefill."

### L8-5 "A third of the H100's bandwidth"
- **Severity:** minor. `make_lab8.py:163`. 864 ÷ 3,350 = 26%.
- **Fix:** "about a quarter of the H100's bandwidth".

### L8-6 The simulation steps flood the console
- **Severity:** minor. **Confirmed.** `sim-tp1`/`sim-tp2` consoles are 4,602 and 5,625 lines (five frontend lines per request). `ConsoleView.MaxLines` is 4,000, so the start of the saved `console.log` is dropped.
- **Fix:** filter as Lab 7 does: `… | tee {{run_dir}}/frontend.log | grep --line-buffered -v 'http-request'`.

### L8-7 The reconciliation of the two answers is asserted, not shown; one path is hard-coded
- **Severity:** minor.
- `sweep-tp2` `after` explains that AIConfigurator ranks replicas first "at the biggest batch its SLO allows" while the simulation at 128 users ranks TP2 first. The sweep stops at 128, where both layouts are far inside the SLO (ITL 11.9 and 9.6 ms against 25), so the lab never reaches the point where the ranking is said to flip. Fix: add 256 and 512 to `levels` (cheap in simulation), or say plainly that the lab doesn't test the flip.
- `make_lab8.py:8` hard-codes `models--Qwen--Qwen3-8B` although `model` is a parameter. Fix: note in the parameter's help that changing it needs the path changed too, or build the folder name from the parameter.

---

## Lab 9: Kubernetes, CPU only

The saved outputs are thin: AIPerf exports and `pods.txt` for `bench2`/`bench4`, the generated `aiperf-job.yaml`, and a hand-made one-line `console.log` for `nimservice`. I checked the rest against the chart archives and transcript excerpts from the earlier test cluster.

### L9-1 The Helm steps will probably hang on this PC
- **Severity:** major. **Confirmed** as a difference from the tested setup; the hang was observed on 23 Dec.
- **Location:** `make_lab9.py:304` (`helm repo add`, `helm repo update`), `:337` (`helm template`), `:379` (`helm upgrade --install`).
- **Evidence:** the Lab 9 harness exported `GODEBUG=tlsmlkem=0`; the project notes say "Helm only worked with GODEBUG=tlsmlkem=0" (WSL MTU 1492, large TLS hello dropped). The lab's commands don't set it. `timeout 120` would end the step with exit 124 and no bubble, since the error bubble needs "failed to fetch", "context deadline" or "connection reset".
- **Fix:** start those three steps with `export GODEBUG=tlsmlkem=0` and annotate it: "Makes Helm's TLS handshake fit in one packet; some networks, WSL's included, drop the larger one." Add a bubble for the silent timeout, for example end the line with `|| { echo 'helm timed out'; exit 1; }` and match `helm timed out`. Not verified in the app.

### L9-2 The cluster port is published on all interfaces
- **Severity:** minor. **Suspected** (kind's documented default). `content/k8s/kind.yaml`: `extraPortMappings` without `listenAddress`; the `cluster` step says "mapped to 127.0.0.1:{{port}}".
- **Fix:** add `listenAddress: "127.0.0.1"` under the port mapping.

### L9-3 `grep -qx` under pipefail can re-create an existing cluster
- **Severity:** minor. **Suspected** (race, only with more than one kind cluster). `make_lab9.py:143`: `kind get clusters 2>/dev/null | grep -qx {{cluster}} || kind create cluster …`.
- **Root cause:** `grep -q` exits at the first match; if kind is still writing, it gets SIGPIPE, pipefail turns that into a failure, and the `||` branch runs `kind create`, which errors.
- **Fix:** `kind get clusters 2>/dev/null | grep -x {{cluster}} > /dev/null || kind create cluster …`.

### L9-4 kubectl's current context is changed and not restored
- **Severity:** minor. `cluster` runs `kubectl config use-context kind-{{cluster}}` (the `after` text says so); `delete` leaves no current context.
- **Fix:** save the previous context in `cluster` (`kubectl config current-context > ~/.kube/il-prev-context 2>/dev/null || true`) and restore it in `delete`, or say in `delete` that the user must pick a context again.

### L9-5 The tool downloads have no retry
- **Severity:** minor. **Suspected.** Step `tools`: four `curl -fsSL` calls to kind.sigs.k8s.io and get.helm.sh; the notes record TLS resets from WSL to github.com, where kind's link redirects.
- **Fix:** add `--retry 3 --connect-timeout 20 --max-time 300` to each. The step is already safe to rerun.

### L9-6 The manifest's comment promises an autoscaler it doesn't create
- **Severity:** minor. **Confirmed.** `content/k8s/nimservice.yaml` line 2: "this becomes a Deployment, a Service and an autoscaler", but `scale.enabled: false`; the step's `after` correctly says Deployment, Service and PVC.
- **Fix:** "…a Deployment, a Service and a PVC (and an HPA when scale.enabled is true)".

---

## Verified OK

**Generators and chips**
- `make_lab2.py` … `make_lab9.py` regenerated into the scratchpad: all eight outputs identical to `content/labs`.
- `chipcheck.py` prints nothing for all nine labs.

**Flags and versions**
- Every `aiperf profile` flag used in any lab exists in AIPerf 0.15.0, including `--prefix-prompt-length`, `--num-prefix-prompts`, `--prompt-corpus`, `--custom-dataset-type`, `--goodput`, `--warmup-concurrency`, `--benchmark-grace-period`.
- `aiperf plot --dashboard --port`, `aiperf kube preflight --namespace`, `aiperf kube generate --no-operator --namespace` exist.
- Dynamo 1.8.0: `--num-gpu-blocks-override`, `--num-workers`, `--discovery-backend file`, `--router-mode round-robin|kv`, `--ais-perf-model` with the flat `--ais-*` flags (deprecated, removal announced for 1.9; the lab pins 1.8.0), `--model-name`; `python -m dynamo.mocker --version` prints "Dynamo Mocker 1.8.0"; the file store defaults to `$TMPDIR/dynamo_store_kv`, which the labs clear.
- `hf download --quiet` and repeated `--include` exist. `aisim` imports in the Dynamo venv (0.15.0).
- kind v0.33.0 and Helm v4.3.3: the files downloaded on 23 Dec match their published SHA-256 sums, in the format the step's awk expects. Chart versions gpu-operator v26.7.3 and k8s-nim-operator 3.1.4 exist (saved archives). NIM tag 2.1.8 is in NGC's tag list; the image allows anonymous pulls and is about 13 GB.
- `nvidia-smi` fields used in Lab 2 are valid here (RTX 3070, 8192 MiB, 7001 MHz, driver 560.94).

**Ready patterns and bubbles against real output**
- `Application startup complete` (Labs 3, 4, 5 vLLM), `Activating router` (Labs 7, 8), `# gpu` (real `nvidia-smi dmon -s um` header), each present exactly once or as a header.
- A script (`bubcheck.py`) applied every step bubble of Labs 3–9 to the real console logs. No error bubble fired falsely except L8-1. The bubbles that didn't fire are all explained: the condition didn't occur (no NVLink, timing data already downloaded, speculation off on the baseline), the harness never printed the lines (Lab 7's analysis, see L7-3), or no console log was saved (most of Lab 9, see below).
- Lab 6: all bubbles and all `out:` regexes, including the multi-line table extractions and the `(?<!dis)agg` look-behinds; column counts checked against the real tables.
- Lab 8: all `out:` regexes against both sizing tables (they can't match the disagg table), `TPOT:`, `tokens/s/user:`, `Memory (GPU):`, `timing data ready:`, the tokenizer snapshot bubble, the `topo` bubbles.
- Lab 9: `pods.txt` regexes and the per-pod bubble; `✗ JobSet …` and `✓ DNS Resolution` (transcript); `kind: JobSet` and `image: nvcr.io/nvidia/aiperf:0.15.0` in the generated manifest; mock server JSON (`"id": "mock-llm"`, `"completion_tokens"`); the `gpu-op` grep finds `driver toolkit devicePlugin` in that order in the chart's ClusterPolicy template; the CRDs define no short names, so the `api-resources` bubbles match.
- `content/k8s/nimservice.yaml`: every field exists in the 3.1.4 CRD and passes its validation rules. The operator created `deployment.apps/llama-8b` on the earlier cluster, and the pod's event was "Insufficient nvidia.com/gpu" (transcript).

**Numbers**
- Reports of all nine labs rendered headlessly; every tile, table and chart value I traced equals the source file.
- Lab 1 calibration: TTFT 66.3 against 65 ms truth, 242.6 against 240; ITL at 4 users 9.94 against 9.92; 5 of 10 requests rejected with 429 in `cal-faults`.
- Lab 2: KV 2 × 28 × 8 × 128 × 2 bytes = 112 KiB per token; 23,424 and 14,576 KV tokens; 448 GB/s = 7001 MHz × 2 × 256 bit ÷ 8; fit and floors match the fixture logs; the `q4` text matches the saved check (10.06 ms against 8.7 on the line).
- Lab 3: hit-rate extraction, `log:kv_tokens/prefix`, the "caching is off" path showing "–".
- Lab 4: EAGLE head +0.25 GiB, KV sizes, acceptance 34.5% real against 23.8% synthetic.
- Lab 5: (5055 − 1024) ÷ 8192 = 0.49 as logged; knee 16; goodput falls from 5.59 to 2.72 req/s while throughput rises, as the `after` text says.
- Lab 6: H200 141 GB at 4.8 TB/s, H100 80 GB at 3.35 TB/s, 70% and 57%; 64 layers, 8 KV heads.
- Lab 7: 256 × 64 = 16,384 tokens; 8 × 4,000 is twice one worker and half of four; 4,000 tokens ≈ 62 blocks; KV routing's uneven split (48/50/54/64).
- Lab 8: 16 GB ÷ 3.35 TB/s ≈ 4.9 ms; 16 GB ÷ 864 GB/s ≈ 19 ms; 36 layers, 8 KV heads; simulated ITL at 1 user (7.37 and 4.98 ms) agrees with the estimates (7.32 and 5.17 ms).
- Lab 9: 8 × (1 + 0.08 × 7) = 12.5 and 8 × (1 + 0.08 × 3) = 9.9; measured 14.2 and 10.4 ms with 66% and 36% on the busiest pod, consistent with the `after` text.
- Glossary: 128 KiB per token for Llama 3.1 8B, 16 GB ÷ 3.35 TB/s ≈ 4.8 ms, 16-token prefix blocks, the three `--router-mode` descriptions.

**Safety**
- No lab command echoes or logs a key. Lab 5's `disk` step prints only `${#NGC_API_KEY}` and `${#HF_TOKEN}`. `docker login` is its own user-run step and feeds the key through stdin. The NIM steps pass `-e HF_TOKEN` by name.
- `runs/lab1` contains no `nvapi-` or `hf_…` strings. `cmd.sh` files keep `$NVIDIA_API_KEY` unexpanded. `WslRunner` passes keys through private `WSLENV` names.
- No `sudo`, no `-it`, no prompt that needs a TTY, no licence-acceptance flag anywhere. Labs 6–9 use no keys.
- Stop sends INT, TERM, KILL to the step's process group; the Lab 2, 7 and 8 service steps also trap EXIT to kill their background workers.

---

## Could not verify, and why

- **Anything inside the running app.** I was not allowed to run lab steps. Gates, Stop and run records were read in code, not exercised.
- **Lab 2 in the app.** No user runs; the fixtures have no console logs and no `q4` run, so Lab 2's bubbles (other than L2-3) are unchecked.
- **Lab 5 `docker-gpu`, `disk`, `login`, `profiles`, `nim`, `plot`, `cleanup`.** Never run. All NIM bubble patterns (`selected profile`, `no compatible profile`, …) are guesses at NIM's wording. Whether an `nvapi-` key from build.nvidia.com logs in to nvcr.io is untested.
- **vLLM 0.19.1 and AIConfigurator flags by `--help`.** Those venvs don't exist; the successful logs are the evidence. The output of `aiconfigurator version`, and therefore the bubble `aiconfigurator (\d+\.\d+\.\d+)` in Labs 6 and 8, is unchecked.
- **Lab 7's analysis lines end to end** (L7-3) and the mocker's timing model (L7-1), which I inferred from the numbers and the `--help` text.
- **Lab 9 `tools`, `cluster`, `deploy`, `smoke`, `scale`, `helm-repo`, `gpu-op`, `nim-op`, `delete`.** No console output was saved; the `nimservice` log in `<fx>` is hand-made (pod name `llama-8b-0`, where the real pod was `llama-8b-6c8dd49dc6-pfk9w`). Whether kind's port mapping is reachable from WSL as `127.0.0.1:8090` rests on the earlier test.
- **Model claims in Lab 1** (Nemotron's Mamba layers, MTP heads, NVFP4, 30B/3B and 120B/12B sizes) and the NVFP4 glossary entry: no source on this PC.
- **Lab 8's explanation** of why AIConfigurator and the simulation rank the layouts differently (L8-7).

---

## Fidelity to the artifact

| Lab | Kept | Lost or changed |
|---|---|---|
| 1 | AIPerf on a hosted endpoint, ISL sweep, concurrency 4. Added: mock calibration, noise floor, an MoE comparison. | Llama 3.1 8B replaced by hosted Nemotron models. |
| 2 | `vllm serve`, concurrency sweep, KV size from the log, a p95 ITL target (25 ms). Added: floor fit over two model sizes, eager mode, AWQ. | 8B on an H100 replaced by 0.6B and 1.7B on the 3070; the absolute numbers are overhead-bound, which the lab says. |
| 3 | With and without `--no-enable-prefix-caching`; long shared prefix. Added: eviction with many prefixes. | 6,000/800 tokens became 4,000 plus a short suffix. |
| 4 | EAGLE-3 with three draft tokens, the `spec_decode` counters from `/metrics`, a re-run under load. Added: n-gram, synthetic against real prompts. | RedHatAI speculator on 8B replaced by AngelSlim's head for Qwen3-1.7B. |
| 5 | Docker GPU check, key length check, model-free NIM with Qwen3-0.6B, vLLM fallback, smoke test, `dmon -s um`, sweep 1–32 with goodput 300/20, `aiperf plot`. | `list-model-profiles` on the Llama 3.1 8B NIM; `-it`; the fixed 0.85 memory fraction (now computed). |
| 6 | `cli support`, `cli default` for both workloads with the artifact's exact arguments, the H100 swap. Added: a real `cli recommend` run. | Nothing. |
| 7 | Four mock workers, round-robin against KV routing, 8 × 4,000-token prefixes, 16 users, 200 requests. Added: the big-cache case. | The disaggregation bonus. |
| 8 | The question, the 1/8/32/128 sweep, goodput 500/25, `nvidia-smi topo -m`. | A measurement on two real GPUs; two NIM replicas behind two `--url` values; the 70B TP4-against-2×TP2 stretch. |
| 9 | Helm, the NIM Operator with a real NIMService, `aiperf kube`, the "what to scale on" answer. Added: Deployment, Service, scaling and a per-pod split with a mock. | k3s became kind; the GPU Operator is rendered, not installed; NIMCache is described, not applied; the scaling question is a text block, not a prediction. |

### Artifact goals not covered, and what is feasible here

Nothing below needs a rented GPU.

- **Disaggregated prefill and decode in the mocker (Lab 7 bonus).** Feasible on the CPU: Dynamo 1.8.0's mocker has `--disaggregation-mode prefill|decode` and `--bootstrap-ports`. Untested.
- **AIPerf against several URLs (Lab 8).** Feasible: AIPerf 0.15.0 accepts repeated `--url` with `--url-strategy round_robin`. Two mocker-plus-frontend pairs on two ports, or two `mock_llm_server.py` instances, would show client-side balancing.
- **70B, TP4 against 2 × TP2 (Lab 8 stretch).** Feasible on paper: `aiconfigurator cli default --total-gpus 4` with a 70B model, if it is in the database (`cli support` tells).
- **`list-model-profiles` on a model-specific NIM (Lab 5).** Free, but another multi-GB image and the same driver question as L5-1. A cheaper substitute is to read that NIM's profile table on NGC and predict which profiles an H100 or an L40S would get.
- **A real in-cluster AIPerf run (Lab 9).** Feasible on kind without a GPU: install the JobSet controller that preflight asks for, then `aiperf kube profile` against the mock Service. It pulls `nvcr.io/nvidia/aiperf`.
- **Autoscaling as something you do (Lab 9).** Feasible: an HPA on the mock Deployment (CPU metric, with metrics-server) shows replicas being added under AIPerf load. Scaling on queue depth needs a metrics adapter and is a larger step.
- **NIMCache applied (Lab 9).** Possible but poor value: the job downloads tens of GB for a NIM that can't start here.
- **GPU Operator installed, real TP2 on two GPUs, NIM timings on a supported GPU.** Not feasible on one RTX 3070.
- **The watch list (talks and reading).** Not in the app. Feasible as a static page or a tenth catalogue entry.
- **The artifact's "16 GB or more: Llama 3.2 3B" suggestion (Lab 5).** Doesn't apply to an 8 GB card.

---

## Side effect of this review

Rendering Lab 1's report headlessly without `--runs` made the app re-save `runs\lab1\notebook.json` (its modified time is now 26 Dec 15:35). I checked the content afterwards: the same 18 runs and the same predictions, and no `.tmp` or `.broken` files. Nothing else in the repo changed, apart from this file. Nothing was installed, downloaded or started.

Scratch files of this review are in `<scratchpad>\review\`: lab dumps, report renders `rep1.png`–`rep9.png`, the bubble checker `bubcheck.py`, the saved `--help` texts and the regenerated lab JSON.

---

## Resolution log (26 Dec 2026)

Every finding was checked against the code or real output before it was changed. Labs 2–9 are fixed in their generators (`tools/labgen/make_labN.py`) and regenerated; `chipcheck.py` is clean for all nine labs. The app was rebuilt.

**Verification.** After the fixes, every lab except Lab 1 was run again through the app's exact wrapper, as described under X-1, into `/tmp/il-v` (not your `runs/` folder). Labs 6–9 ran first, then 2–5 on the GPU. Results are in the table at the end.

### Cross-cutting
| Issue | Outcome |
|---|---|
| X-1 verification without the app's wrapper | **Fixed.** New harness `scratchpad/run_app.py` feeds each step to `setsid -w bash -l -s` with ScriptBuilder.Build's exact text (`set -e -o pipefail`, the preamble, `__il_main < /dev/null`) and stops services with INT, TERM, KILL on the process group, as the app does. It substitutes `/tmp` venvs for `~/.venvs/vllm` and `~/.venvs/aic` and refuses to emit a script that still names them. |
| X-2 per-level bubble fires ~11 times | **Fixed** in Labs 4, 5 and 8: `metrics export enabled: .*/concurrency_(\d+)/`, one line per level. |
| X-3 one-sentence summaries assert steps that didn't run | **Fixed** where it mattered: Lab 5's sentence now quotes step 4's verdict (`{=nimres}`), Lab 9's quotes the Deployment the operator created (`{=dep}`) and the pod's scheduling message, Lab 7's quotes both big-cache TTFTs, Lab 8's quotes the 512-user numbers. A value that's missing shows as X. |
| X-4 whole numbers with one decimal | **Fixed** in `StepView.Compare`. |
| Glossary | **Fixed:** NVLink about 7× PCIe Gen5 (900 against 128 GB/s); safetensors notes tied embeddings; speculative decoding says "same distribution, identical text at temperature 0"; the connection-refused bubble is generic. Also changed: the output-length mismatch bubble no longer says "the model stopped early" when outputs are slightly *longer* (the Dynamo mocker's random tokens recount to ~102 of 100). |

### Lab 1
| Issue | Outcome |
|---|---|
| L1-1 noise floor ignores the 28% ITL swing | **Fixed.** The noise floor is the larger of the TTFT and ITL moves, labelled with its metric (27.7%, ITL, on your runs). The one-sentence summary compares the ITL spread across prompt lengths (floor run excluded: 5 output tokens) with that noise: on your data "ITL ranged from 18.5 to 25.6 ms … about as much as the baseline moved between two identical runs". |
| L1-2 `cal-c4` claims TTFT rises from queueing | **Fixed:** explain and watch now say TTFT barely moves. |
| L1-3 `moe` run recorded under the wrong model | **Fixed:** the run record takes the model from the command's `--model`. |
| L1-4 "2–3 tokens per chunk" as fact | **Fixed:** hedged ("suggests"). |
| L1-5 hint mixes units | **Fixed:** "40 ms + 500 ÷ 20,000 s (= 25 ms)" and the 4,000-token equivalent. |
| L1-6 "mostly network" | **Fixed:** "about {rtt} ms of it is the network round trip, the rest is gateway, queueing and overhead at the provider". |
| L1-7 uv edits the shell profile | **Fixed:** said in the step's explanation. |

### Lab 2
| Issue | Outcome |
|---|---|
| L2-1 `weights` measures bytes vLLM doesn't load | **Fixed:** the step and its bubble explain the tied embedding matrix. |
| L2-2 servers can stall on the Hub | **Fixed:** servers run with `HF_HUB_OFFLINE=1` (annotated); `q4` downloads cache-first before its offline server. |
| L2-3 torch.compile bubble never fires | **Fixed:** pattern `(?:takes|took)`; vLLM 0.19.1 logs "took". |
| L2-4 no port-taken bubble | **Fixed:** added to all four server steps. |
| Found in re-verification: model shown as a hash | Caused by the L2-2 fix: with `HF_HUB_OFFLINE=1` vLLM logs `model='…/models--Qwen--Qwen3-0.6B/snapshots/c1899de…'`, and the report showed "c1899de…". **Fixed** in `ServerLog`: it prefers vLLM's `model_tag` and maps cache paths back to `Qwen/Qwen3-0.6B`. Also: "both p95 targets, TTFT and ITL" in the sentence, and thousands separators. |

### Lab 3
| Issue | Outcome |
|---|---|
| L3-1 "ITL barely changes" against +37% | **Fixed:** the report says ITL improves too, and why. |
| L3-2 `many` hint twice the measured rate | **Fixed:** the hint subtracts the requests in flight: (KV cache − users × request size) ÷ prefix size. The explain adds the caveat. |
| L3-3 "about twice" is 2.7× | **Fixed:** "nearly three times". |

### Lab 4
| Issue | Outcome |
|---|---|
| L4-1 **blocker**: `bench-base` stops before AIPerf | **Fixed.** Root cause confirmed: `curl … | grep '^vllm:spec_decode'` matches nothing when speculation is off, and under `pipefail` the step stops. The snapshot is now an awk filter (never fails), and `content/lab4/accept.awk` prints "speculation: off" for the baseline. |
| L4-2 n-gram tokens per step counts only drafting steps | **Fixed.** `accept.awk` also reads `vllm:generation_tokens_total` and prints how often the drafter ran and the tokens per step over *all* steps (n-gram on the 23 Dec counters: drafted on 17% of steps, 1.13 tokens per step overall, against 1.76 when it drafts). The report column is "Tokens per step, all steps". |
| L4-3 benchmarks not gated on their server | **Fixed:** each benchmark has its server as `target`. |
| L4-4 small text mismatches | **Fixed:** "One 'Model loading' line", "baseline ÷ EAGLE-3", the n-gram `after` (rare drafting, async scheduling off) and an async-scheduling bubble. The report's "big GPU" text no longer states as fact that Lab 1's chunks came from MTP (as L1-4). |

### Lab 5
| Issue | Outcome |
|---|---|
| L5-1 the NIM will fail on the driver | **Confirmed and handled.** Every tag of `vllm-model-free-nim` (2.1.0–2.1.8) requires `cuda>=13.0` (driver 580+); this PC's 560.94 driver supports CUDA 12.6. New step 4 reads the image's config without pulling it (`docker buildx imagetools inspect`, about 4 s) and `content/lab5/needs.py` prints a verdict; `profiles` and `nim` stop with a clear message instead of pulling 11 GB when it says "too old". |
| L5-2 `nim` can never become ready | **Fixed:** `readyPattern` is now a regular expression in the app; the NIM step waits for `Application startup complete|Uvicorn running`. |
| L5-3 sentence says a NIM ran | **Fixed:** it quotes step 4's summary. |
| L5-4 `smoke` and `sweep` fail silently | **Fixed:** `curl -sS`; the sweep starts with a health check. |
| L5-5 container can outlive its step | **Fixed:** `--name il-nim`; `cleanup` starts with `docker rm -f il-nim`. |
| L5-6 licences not mentioned | **Fixed:** the `profiles` step names the NVIDIA Software License Agreement and the Product-Specific Terms for NVIDIA AI Products. |
| L5-7 relative `runs/` path | **Fixed:** `{{run_dir}}/../../sweep/*/`. |
| Found in re-verification: the sentence asserted a knee | With 6.6 GB free, TTFT stayed at 218 ms at 32 users, the top of the old sweep, yet the sentence said it "crossed its 300 ms target". **Fixed:** the sweep adds a 64-user level, and the sentence is chosen by the data, using a new conditional report value (`"op": "lt"` with `then`/`else` texts, plus `sweep:top` and `sweep:peak_at:` metrics). Both branches checked: today's 1–32 run gives "stayed inside … the knee is further out"; the 1–64 re-run gives "past 32 users TTFT crossed its 300 ms target". |

### Lab 6
| Issue | Outcome |
|---|---|
| L6-1 "the engine inside most LLM NIMs" | **Fixed:** "one of the engines NIMs use". |
| L6-2 silent Hugging Face hangs | **Fixed:** `timeout 300` before each AIConfigurator call (also Lab 8); the error bubble mentions exit code 124. |

### Lab 7
| Issue | Outcome |
|---|---|
| L7-1 big caches change the simulated speed | **Confirmed by experiment** (1 worker, 4 users: ITL 8.9 ms with 256 blocks, 5.9 ms with 4,096; TTFT unchanged). **Fixed:** new steps 8–9 run KV routing with the same big caches, so round-robin-big is compared with KV-big only; the texts, hint and report say why. Re-run: round-robin 702 → 74 ms TTFT with big caches, KV routing 66 ms; ITL 33 → 9.4 ms from the cache size alone. |
| L7-2 routing counts more than the measured run | **Fixed:** the log's line count is taken before AIPerf starts and only later lines are analysed. Re-run: 216 route lines per run = 200 measured + 16 warm-up, 54 per worker for round-robin. |
| L7-3 analysis lines never ran as written | **Fixed and run:** paths are `{{run_dir}}`-relative; all four benchmarks exit 0 under the wrapper. |

### Lab 8
| Issue | Outcome |
|---|---|
| L8-1 warning bubble on every clean sweep | **Fixed:** removed the `(?i)error|failed` bubble. |
| L8-2 sweeps not tied to their simulation | **Fixed:** `target` set. |
| L8-3 expected traceback raises a red bubble | **Fixed:** the step mutes the global traceback bubble (`suppress`, a new step field) and keeps its own note about the harmless KeyError. |
| L8-4 `sim128` hint overshoots | **Fixed:** reworded. |
| L8-5 "a third of the H100's bandwidth" | **Fixed:** "about a quarter" (864 of 3,350 GB/s). |
| L8-6 console flood | **Fixed:** per-request frontend lines stay in `frontend.log`. |
| L8-7 reconciliation asserted, model path hard-coded | **Fixed and shown.** Levels now go to 256 and 512. Re-run: TP2 leads up to 256 users (12,372 against 9,905 tokens/s at 128); at 512 it stalls at 16,714 tokens/s with TTFT 5,987 ms, because the mocker caps each worker at 256 requests (`max_num_seqs: 256` in its log) and TP2 is one worker, while two replicas reach 18,665 tokens/s with ITL 24.4 ms, inside 25 ms. The `after` text, a new tile and the one-sentence summary use these numbers. The snapshot path is built from the `model` parameter. |

### Lab 9
| Issue | Outcome |
|---|---|
| L9-1 Helm hangs | **Fixed:** `GODEBUG=tlsmlkem=0` in the three Helm steps (annotated: Go's post-quantum key share makes the first TLS packet too big for this network), with a clear message and bubble on timeout. Re-run: all three Helm steps exit 0. |
| L9-2 port on all interfaces | **Fixed:** `listenAddress: "127.0.0.1"` in `kind.yaml` (checked first that WSL reaches 127.0.0.1-bound Docker ports). |
| L9-3 `grep -qx` under pipefail | **Fixed:** `grep -x … > /dev/null`. |
| L9-4 kubectl context not restored | **Fixed:** step 2 notes the previous context, step 13 switches back (or says there was none, as on this PC). |
| L9-5 downloads without retry | **Fixed:** `--retry 3 --connect-timeout 20`. Re-run: kind and Helm downloaded and checksum OK. |
| L9-6 manifest promises an autoscaler | **Fixed:** "a Deployment, a Service and a PVC (and an HPA when scale.enabled is true)". |

### Also fixed
- **Review side effect:** a headless render without `--runs` rewrote `runs/lab1/notebook.json`. A snapshot that runs no step is now read-only (`Notebook.ReadOnly`); checked by rendering and seeing the file's timestamp unchanged.
- **My own harness bug during the re-run:** the first GPU attempt created an empty venv at `~/.venvs/vllm` (84 KB, a substitution needed a trailing slash). It was stopped within a minute and removed; that folder didn't exist before.

### Verification results (26 Dec, through the app's wrapper)

| Lab | Steps run | Result |
|---|---|---|
| 2 | all 10 | all exit 0; GPU had 4.5 GB free (0.6B: 20,432 KV tokens; 1.7B: 7,520). ITL 4.26 / 9.95 ms, fit 1.22 ms + bytes at 396 GB/s, eager 18.8 ms, AWQ 4B 8.88 ms. |
| 3 | all 6 | all exit 0. TTFT 548 → 119 ms with the cache, 90% of prompt tokens cached; 16 prefixes 27% (hint now predicts ≈27%). |
| 4 | all 8 | all exit 0, **including `bench-base`** ("speculation: off"). EAGLE-3 34.4% accepted, 2.03 tokens per step, ITL 9.50 → 7.43 ms (1.28×); synthetic 22.2%; n-gram 26%, 1.11 tokens per step over all steps. |
| 5 | 12 of 13 (not `login`, which is yours) | `needs` says "too old" (image needs CUDA 13.0, driver offers 12.6); `profiles` and `nim` stop with that message and pull nothing. `disk` failed honestly: C: has 17.7 GB free, below the 20 GB minimum. vLLM fallback, smoke, dmon, sweep (1–64), plot and cleanup all exit 0. |
| 6 | all 6 | all exit 0. |
| 7 | all 9 | all exit 0; numbers under L7-1 and L7-2. |
| 8 | all 11 | all exit 0; numbers under L8-7. |
| 9 | all 13 | all exit 0, including the downloads (checksums OK) and the three Helm steps; the NIMService created `deployment.apps/llama-8b`, Pending on `Insufficient nvidia.com/gpu`; the cluster was deleted and kubectl left with no context, as before. |

Reports for Labs 2–9 were rendered from these runs (with `--runs` on a copy) and read; Lab 1's from a copy of your runs. Your `runs/` folder was not touched. Test folders in `/tmp` were deleted afterwards.

**Still not verified:** the NIM itself (it needs driver 580 or newer on this PC; updating the driver is your decision), and `docker login`, which you run yourself.

### Not fixed, and why
- **Artifact goals not covered** (disaggregation bonus, several `--url` values, 70B TP4, an in-cluster AIPerf run, HPA, a watch-list page): feasible extensions, not defects. Left for the user to choose.
