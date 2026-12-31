# Contributing to Tokenpath

Ideas, bug reports and pull requests are welcome. The [roadmap](docs/roadmap.md) lists what could come next; items
marked **good first contribution** need no deep knowledge of the code.

## Build and test

You need the .NET 10 SDK and Python 3.12. The labs themselves also need WSL 2 (Ubuntu 24.04) and, for Labs 2–5 and 10–12, an
NVIDIA GPU, but building and testing the app doesn't.

```powershell
dotnet build
dotnet test
python tools/ci/check_content.py
```

The tests that need WSL, a GPU or a running server skip themselves. To run the end-to-end one for AIPerf's dashboard,
set `TOKENPATH_WSL_TESTS=1`.

## Changing a lab

Labs 2–12 are generated: `tools/labgen/make_labN.py` writes `content/labs/labN.json`. Edit the generator, run it
(`python tools/labgen/make_lab3.py`; Lab 2's takes the output path), and commit both. `check_content.py` fails if a
lab's JSON doesn't match its generator.

Every word of a command shown in a lab has an explanation on hover: an annotation on the step, or an entry in
`content/glossary.json`. `chipcheck.py` lists the ones that are missing.

A step can point to web pages with `links`, shown as buttons under its explanation:
`"links": [{"label": "FP8 copy on Hugging Face", "url": "https://huggingface.co/{{model_fp8}}"}]`. A URL must be https
and may name the lab's parameters in its path, never in its host; any other link stays closed. Use them for downloads the reader
chooses to make: link the model's page, say its size and where it goes, and download it in a step of its own, with a
step that removes it again (Lab 12's optional section does this).

## Adding a graphics card

Copy `content/gpus/rtx-3070.json` to a file named after your card and change the numbers, from the card's spec sheet:
memory, memory type, bus width, data rate per pin (`memoryGbps`), bandwidth and compute capability. `match` is the
name `nvidia-smi --query-gpu=name --format=csv,noheader` prints, without "NVIDIA" and "GeForce". The tests check that
the bandwidth equals data rate × bus width ÷ 8, and that no two cards share a name and memory size.

Give `powerW` (the board power, TGP) and `bf16Tflops` (dense BF16 tensor throughput with FP32 accumulate, without
sparsity) too, as every card file does. Many spec sheets quote the sparse rate, or the FP16-accumulate rate, which is
twice as high on GeForce cards; NVIDIA's architecture whitepapers list the dense FP32-accumulate one. For a card they
don't list, dense BF16 is 2 × the card's FP32 rate on GeForce Ampere, Ada and Blackwell cards (not on workstation
or data-center ones): say so in `source`. Add `fp8Tflops`
(Ada and newer) and `fp4Tflops` (Blackwell) the same way, and leave them out when the card has no such format.

With those numbers the card is listed in the Calculator, unless its own catalog already has one with the same memory
and bandwidth. A data-center card is also in Observe's **on … ▾** menu; a GeForce card is, when it is the one Setup
found.

## Adding a model the labs quote

Lab text can quote the model a parameter names: `{{model_big.weights_gb}}` GB, `{{model_big.kv_kib}}` KiB per token,
`{{model_small.floor_ms}}` ms (the weights ÷ the lab's bandwidth). The facts come from `content/models.json`: a short
name and the model's architecture, by its name in `content/calculator/catalog.json`, which gives the parameters,
layers and KV heads. A quantized build also gives `bits` and `weightsGb`, from vLLM's "Model loading took" line. A
model the file doesn't list shows `?` where its size would be. The tests check that every model a lab quotes, and every
model a card's plan offers in its place, is listed.

## Sharing your card's result

Lab 2's report saves a card result to `community/results/` (**Share your card's result**, then **Save for a pull
request**); Labs 3 and 5 save theirs to `community/results/lab3/` and `lab5/`. Run
`python tools/community/make_table.py` to add it to its table in `community/README.md`, and send both in a pull
request. The content checks validate every result file and that the tables are up to date.

Another lab can offer a result without new app code: add a `share` block to its report in its generator. It names
the lab's values to save as settings and results, with a key, a label and a format each, and the table's columns
follow from it. When the lab starts more than one server, `served` maps each measured step to the server it must
have run against. Then give the lab a section in `community/README.md` with its `<!-- labN:start -->` and
`<!-- labN:end -->` markers, where `make_table.py` writes its table. See Labs 3 and 5 (`tools/labgen/make_lab3.py`,
`make_lab5.py`).

## Writing a story

A story is a recording that Observe replays with its own narration cards: a session file in
`content/observe/recordings/` with a `.story.json` beside it. **Replay ▾** lists it as "Story · title".

1. Record the run: **● Record** in Observe, or a test like `RecordTheLongPromptStory` in
   `tests/InferenceLabs.Observatory.Tests/RealServerTests.cs` for a run that needs exact timing. Keep the GPU busy until
   the recorded run starts: an idle RTX 3070 drops its clocks after about 2 s, and a run that starts from idle measures
   them coming back up (150–310 ms more to a first token in the long-prompt story). The test sends a warm-up run first
   and starts recording as it ends; recording by hand usually leaves the GPU idle longer. Check that the recording's
   first `gpu` event shows the card busy (utilisation near 100%), not idle.
2. Copy the session to `content/observe/recordings/` with a name that sorts where it should go in the menu
   (`story-3-….jsonl`).
3. Read its timeline: `python tools/observe/story_timeline.py content/observe/recordings/story-3-….jsonl`. Times are
   the recording's own, what a card's `clock_s` reads. Add `--skeleton` to write the story file with three cards to fill in.
4. Write the cards. Each has an `id`, a `when` condition, a `target` region, a `title` and a `text`, as in
   `content/observe/narration.json`, whose `_values` list the names a condition or a `{placeholder}` can use. Cards that
   hold the replay until Continue have `"pause": true`. `"general": false` leaves out the usual cards. A card whose
   `when` reads `preemptions` waits, when narration is turned on part-way, until the next preemption: none fires for
   ones that already happened. Its text still gets the run's total.
5. Quote only numbers the recording shows, and say where one comes from when it isn't on the screen.

`StoryTests` checks that every bundled story parses and that each of its cards shows, in order, when its recording plays.

## Planning a lab for more memory

`content/plans/tiers.json` says what the labs run on bigger cards. A card gets the plan of the largest memory tier it
reaches. The labs' own values are the 8 GB plan, so a tier lists only what changes, each with the reason shown next to
the value:

- `values` replace a parameter's default, such as Lab 3's prefix pool, which must stay about three times what fits in
  the KV cache, or Lab 5's sweep levels;
- `ideas` are changes the user applies with one click, such as a bigger model for Lab 2.

The tests check that every planned parameter exists in its lab. A planner for one card can override the tiers: implement
`ILabPlanner` (`src/InferenceSizer.Core/Planner.cs`) with a higher `Priority` and add it to `AppState.Planners`.

## Writing

The labs teach by predicting, measuring and explaining the gap. Keep text short and plain, explain a term where it
first appears, and say what a number means rather than only what it is.

## The docs site

`mkdocs.yml` builds `docs/` into a site. To preview it: `python -m pip install mkdocs-material`, then `mkdocs serve`.
`.github/workflows/docs.yml` publishes it to GitHub Pages, started by hand.

## CI

`.github/workflows/ci.yml` builds, runs the tests and the content checks on Windows. To save Actions minutes, it runs
only for a pull request into `main` that touches code or content, or when started by hand from the Actions tab. Pushes
to a branch start nothing.

## Making a release

`python tools/release/package.py --version 0.3.0` builds `dist/tokenpath-0.3.0-win-x64.zip`: the app published
self-contained for Windows x64 (no .NET install needed), with `content/`, the lab tools and `community/` beside it,
and `Tokenpath.cmd` to open it. `--rid linux-x64` builds `dist/tokenpath-0.3.0-linux-x64.tar.gz` instead, with
`tokenpath.sh`; it builds on Windows too, and the script sets the archive's executable bits itself. The app finds
`content/` by walking up from its own folder, so either runs from wherever it's unpacked.

Pushing a tag such as `v0.3.0` runs `.github/workflows/release.yml`: the content checks, then the same script on
GitHub for both platforms, and a release with both archives and notes generated from the pull requests since the last
one. Run by hand from the Actions tab, the workflow builds them as run artifacts only, with no release.

## Where the labs run

`ShellHost` (in `src/InferenceLabs/Services/ShellHost.cs`) is the one place that knows: `WslHost` on Windows runs the
labs' bash through `wsl.exe`, `LocalBashHost` on Linux runs it directly. Paths, key sources, Setup's wording and how
a folder opens all come from it. A lab command is bash either way; when one needs to know (Lab 5's driver check, the
free-space checks in Labs 5 and 12), it tests `[ -d /mnt/c ]` or `/proc/version` itself.

## Licence

Contributions are under the [Apache License 2.0](LICENSE), like the rest of the project (its section 5).
