# Learning route review

Independent reviews of the learning route: `content/guide.json`, the Start here page, the lab header cards, the pointers and Explain it back. Each round had two reviewers who saw the code, the content and screenshots, but not each other's findings. Severity: **high** teaches something wrong, crashes, loses data or blocks the learner; **medium** is wrong in a plausible case, misleading, or a missing test for core logic; **low** is polish.

## Round 1

### Code

| # | Sev | Finding | Resolution |
|---|---|---|---|
| C1 | high | Lab 5 could never count as done. A station marked done by hand counted on the station header but not on the route, and the clean-up step wasn't optional, so Start stayed on "Continue with Lab 5" forever. | `Notebook.Done` counts a step whose station you marked done. Marking a station raises `ProgressChanged`. Lab 5's clean-up and Lab 9's delete steps are optional. Tests: `A_station_marked_done_counts_for_all_its_steps`, `Lab_5_and_Lab_9_clean_up_steps_dont_hold_their_lab_open`. |
| C2 | medium | report.md kept the explain-it-back answers from when the report was built, not the ones you edited afterwards. | `ReportView.Markdown()` reads the answers at export time, for both Copy and Save. Test: `Report_md_has_your_answer_as_it_is_now…`. |
| C3 | medium | Setup reports a missing GPU, Docker or key as Info, and the needs list showed that as a neutral "·". | Info now counts as missing. Test: `Setup_rows_map_to_need_states_and_info_means_missing`. |
| C4 | medium | `"needs": null` passed the checker and crashed the lab page. | `GuideLoader.Parse` turns null lists into empty ones. `guidecheck.py` rejects null lists. Test: `Null_lists_read_as_empty_and_the_card_builds`. |
| C5 | medium | No tests for the gate inside a lab page, need states, marked stations or the Start page's main button. | Added `RouteStateTests.cs` (12 tests): need states and their notes, progress, nulls, the gate in a real lab page, report.md and focus, and the Start button. |
| C6 | low | Setting the key in Lab 1's keys step didn't update the needs. | The NVIDIA key need follows the key state directly. The card repaints on `KeysChanged`. |
| C7 | low | After Lab 1 was done, a problem that only blocks Lab 1 still opened the app on Setup and led the Start page. | Setup decides the first page, and leads on Start, only while Lab 1 isn't done. Test: `The_main_button_continues_the_first_unfinished_lab…`. |
| C8 | low | A run finishing while you typed an answer took the focus away. | The report keeps its lead panel in place when it rebuilds. The panel itself rebuilds only when its state changes. Covered by the report.md test. |
| C9 | low | The folded panel's width depended on how you got there. | Stretch is set when it leads the report. |
| C10 | low | "You'll be able to explain" appeared twice on each card. | The heading is now "Outcome". |
| C11 | low | "Your run" numbers didn't match the report's format. | `Route.FormatValue`: ×2.31, 62.5%, whole counts. |
| C12 | low | The Start page re-read every notebook for every card and on every hover, even when hidden. | One read per lab per build. It rebuilds only when shown. The next lab is computed once. |
| C13 | low | At the smallest window the map squeezed its descriptions. | The chips wrap within 300 px. |
| C14 | low | The questions gated the report before any result existed, and a skip was permanent. | The gate opens with the first result. A skip before the lab is finished asks once more when it is. Tests: `Before_any_result…`, `With_results…`, `A_skip_before_the_lab_is_finished…`. |
| C15 | low | A needed step that ran and failed said "not run yet". | It says it failed. Test: `A_step_that_failed_says_so…`. |

### Content and screens

| # | Sev | Finding | Resolution |
|---|---|---|---|
| T1 | high | Lab 3 r2 gave the wrong main reason the hit rate falls below "fits ÷ 16". vLLM shares the prefix blocks of running requests. | The answer and Lab 3's step 4 text now give the real reasons: the 4,000 ÷ 4,400 ≈ 91% ceiling, first-use misses in a 48-request run, and a little room taken by requests in flight. The prediction hint matches. |
| T2 | high | Lab 5 r2 ("several times the floor", "dominated by fixed costs") contradicted the lab's own numbers: 1.6–2.4× the floor, about 1 ms of fixed cost. | The question and answer split the gap into reads below peak bandwidth and fixed costs. The same claim is fixed in Lab 5's tile, `dmon` text, the one-sentence summary and "can't conclude", and in Lab 2's `floor-small` text. |
| T3 | medium | Lab 2 r1 blamed the whole gap above the floor on fixed costs. | It now names both parts, which r3's line separates. |
| T4 | medium | Lab 8 r2 presented the mocker's 256-request cap as the reason the ranking flips. | It now says the cap is a setting, not physics, and gives the physics from step 4. |
| T5 | medium | Lab 7's outcome said "the ratio transfers". | The mechanism and hit rates carry over; the milliseconds and the size of the gap don't. Fixed in Lab 7's "can't conclude" too. |
| T6 | medium | The map's router row said a Kubernetes Service picks a copy per request. | Per connection for a Service, per request for Dynamo's router. |
| T7 | medium | Lab 5 was labelled "Partly real", but nothing in it is simulated. | Lab 5 is "measured". |
| T8 | medium | Lab 3 r3 was ambiguous: with one shared prefix, round-robin barely hurts. | The question names step 4's 16 prefixes, and the answer notes the one-prefix case. |
| T9 | medium | Lab 3 r1 conflated prefill work with the TTFT ratio. | It now separates the work (about a tenth) from the TTFT ratio (fixed costs, queueing). |
| T10 | medium | "Setup first: 1 thing to fix before Lab 1" led the Start page after Lab 1 was done. | See C7. The button reads "Setup first: N to fix". |
| T11 | medium | Needs that Setup hadn't checked counted as missing on the Start cards, and uv and AIPerf read "not checked" after Lab 1 had installed them. | The cards count only missing needs and list unchecked ones apart. The uv and AIPerf needs name Lab 1's install steps, which settle them. |
| T12 | medium | The question gate appeared before any step had run. | See C14. |
| T13 | low | Lab 5's outcome blamed the NIM for the driver refusal. | The container runtime refuses the image; the NIM refuses when no profile fits. |
| T14 | low | Lab 6 r1 said a prefill "pauses" decoding, and missed the idle prefill pool for chat. | Both fixed. |
| T15 | low | Lab 5 r3's knee definition didn't match the lab's, which is TTFT only. | The answer matches the lab and points at the report's best goodput. |
| T16 | low | Lab 7 r3 relied on optional steps without saying so. | The question says so. |
| T17 | low | Lab 9 r3's substance was only behind the gate. | Lab 9's scale step now says it after the run. |
| T18 | low | Lab 5's Hugging Face token need isn't one (Qwen isn't gated). Lab 1's key "why" named the wrong host. | The need is dropped, and the host is now integrate.api.nvidia.com. |
| T19 | low | The scale stage's summary left out routing. Lab 9 referred to Lab 7, which comes later on the route. | Both reworded. |
| T20 | low | The intro said you'd "test" TP and KV routing, which are only predicted and simulated. | Reworded. |
| T21 | low | Predicted and simulated shared a colour, and "Partly real" used the amber of missing needs. | Each realness has its own colour. |
| T22 | low | The map pins missed AIPerf for Labs 2, 4 and 8, and put Lab 9 on the NIM container, which doesn't run there. | Fixed. |
| T23 | low | The lab card repeated the "where" tag, and showed "Before you start" on a finished lab. | The "where" pill is off the lab card, and a finished lab says "What it needed". |
| T24 | low | Labs 2–4 said "The artifact wrote this lab". Lab 5's sizes read 11 and 13 GB. | "This lab was first written for…". Sizes read "about 11 GB to download, 13 GB on disk". |

Not changed: a lab finished before the questions existed (Lab 1) still asks them before its report, as designed; one click skips them. Lab 8 stays "Simulated" though its first half is AIConfigurator's predictions; its card says so.

## Round 2

Round 1's fixes: 12 of the 15 code fixes and 21 of the 24 content fixes held. The rest were partial; they're the "left over" rows below.

### Code

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R2-C1 | high | If the Report tab was showing when a lab's first result arrived (or when the lab was finished after a skip), the app reported an error and the tab stayed blank until restart. The questions panel was still in the report's list when it moved into its own scroll view. | Setting `ReportView.Lead` takes the old panel out of the report at once. Test: `The_first_result_arriving_while_the_report_shows…`, which covers both transitions and checks that no unhandled exception was raised. |
| R2-C2 | medium | If Setup recorded uv or AIPerf as missing before Lab 1 installed them, Labs 2–9 kept saying so for the rest of the session. | A providing step that succeeded after Setup's check settles the need. Test: `A_providing_step_newer_than_Setups_check…`. |
| R2-C3 | medium | Tests were missing for gate changes on an open page, stale Setup rows, `FormatValue`, the first page and the time-tag filter. | All added (19 new tests). `MainWindow.FirstPage` and `LabView.IsTimeTag` are now separate so they can be tested. |
| R2-C4 | low | Typing the last answer to re-asked questions opened the report without "Compare" being clicked. | The re-ask holds until you open the report. Answering everything while the report is already open settles an earlier skip. |
| R2-C5 | low | A server starting counted as a result, so the questions gated a report with nothing in it. | Service steps no longer count. Test: `A_server_starting_isnt_a_result`. |
| R2-C6 | low | "Your run" didn't use the report's own formats (×2.31 against ×2.3, 62.5% against 62%). | `ReportView.Formatted` uses the tile's format or the sentence's `{=name:fmt}`. Test: `Your_run_is_formatted_as_the_report_prints_it`. |
| R2-C7 | low | A long Setup note squeezed the lab card's Outcome column at 1100 px. | The needs column is capped at 380 px and its notes wrap. |
| R2-C8 | low | With WSL down, the NVIDIA key need said "not set". | The key state counts only when the key check reached Ubuntu. Test added. |
| R2-C9 | low | A step you stopped read as "ran but failed". | Runs record `Stopped`, and the need says "stopped before it finished". Test added. |
| R2-C10 | low | A null text field (a stage title, say) got past `GuideLoader.Parse` and crashed startup. | Every text field reads a null as empty. Test added. |

### Content and screens

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R2-T1 | medium | Lab 4 r2 and the report said the 1.7B's speculative step is expensive because of fixed overheads. Lab 2's own fit puts those at about 9% of a step. | Both now give the real reason: the head is big next to the model, with three draft passes of 0.25 GiB against 3.2 GiB, each with its own fixed costs. |
| R2-T2 | medium | T2, left over: five Lab 5 texts still put the gap above the floor down to fixed costs alone. | All five now split it about half and half (reads at 70–80% of peak, about 1 ms fixed) and point to Lab 2's line, which separates the two. |
| R2-T3 | medium | Lab 3 r2 said first-use misses cost "about a third" of the hit rate. An LRU simulation gives a few points. | Reworded, in line with the prediction hint. |
| R2-T4 | medium | Lab 5 defined the knee two ways: TTFT only (tile, r3) against both targets (station 9's curve). | r3 uses both targets and says TTFT breaks first. The tile says the curve also checks ITL. |
| R2-T5 | medium | Lab 3 r3 implied round-robin copies hit less than one server does. | Each copy hits about as well as step 4's server; four times the memory buys almost no hits. |
| R2-T6 | medium | One WSL failure showed five ways: a green chip, "1 to fix", "not checked", "Setup checks them" and "everything in place". | A key check that reaches Ubuntu re-runs Setup's local checks when their last word was a WSL failure. While WSL is down, Start's cards say "Setup couldn't reach Ubuntu at its last check: open Setup and press Check again". The needs' notes say the same. |
| R2-T7 | medium | T10, left over: the lab banner said "before Lab 1" on a finished Lab 1. | `ReadyReport.Headline(lab1Done)`: after Lab 1 it says "N things to fix" or "Ready", and drops the stale "install the bench". Test added. |
| R2-T8 | low | Lab 6's section intro still said a prefill "pauses" decoding. Lab 8 step 10 credited the 256-request cap to step 4's physics. Lab 7 overclaimed that the hit rates carry over. Lab 9 said a NIMService makes an autoscaler. | All reworded. |
| R2-T9 | low | Lab 2 r2 left out preemption. Lab 5 r1 left out minor-version compatibility. Lab 2's sweep pointer named a number the report doesn't show. | Added, and the pointer says how to get it. |
| R2-T10 | low | Lab 5's key step still required the Hugging Face token and showed "Token refused" when none was set. | It checks the token only when one is set, says it's optional for this lab, and explains the new `if` chips. Tested in WSL. |
| R2-T11 | low | A failed check showed as an amber ○ beside a red ✕ banner. Two buttons, "Open setup" and "Open Setup →", did the same thing. | Failed needs show a red ✕, and both buttons read "Open Setup →". |
| R2-T12 | low | The empty report's only primary button was "Save report.md", and a GPU lab said "nothing sent". | Save is primary only when there's something to save. The empty card reads "No benchmark runs yet." |
| R2-T13 | low | Lab 5's most prominent button sent you to Observe before any server ran. | It's a plain button: "Watch station 6's server in Observe →". |
| R2-T14 | low | Lab 5's disk step still said "13 GB". | "About 11 GB (13 GB on disk)". |

## Round 3

This round covered the docs (the quickstart, the tour pages and their screenshots) and the tool that takes the screenshots, `tools/docshots/make_shots.py`. It found 1 high, 17 medium and 23 low. Every high and medium is fixed below. Lows are fixed except where noted.

### The screenshot tool

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R3-C1 | medium | The scrub and its re-check read only some extensions, as UTF-8. Lab 4's `.prom` files kept `/home/<user>`. | Every file except pictures and archives is scrubbed and re-checked as bytes (`surrogateescape`, so line endings and odd bytes survive). The re-check also looks for key shapes and this PC's name. |
| R3-C2 | medium | A part scrolled out of view was boxed where it would be, outside its scroll area. | `TourTargets.BoxOf` clips each box to what's on screen. The walkthrough and the layout file share it. |
| R3-C3 | medium | A `--pin`, `--replay` or `--calc` that wasn't applied still exited 0, so a typo published a picture without it. | Each reports what it couldn't do; the snapshot exits 2 and names it. `--calc step:` takes only real step names. A mark outside the picture is an error. |
| R3-C4 | medium | The header's chips depended on how fast WSL answered, so pictures disagreed. | The snapshot waits (up to 30 s) for the first key check. |
| R3-C5 | medium | Replaying a server step's log marked the server ready and saved a fake run. | Replay shows bubbles and the console only: no ready state, no run, no save. It also picks the newest run that kept its console. |
| R3-C6 | medium | User names came from the default distro, failed silently, and names under 3 letters weren't scrubbed at all. | `whoami` asks the app's distro and warns when it can't. Any `/home/<name>` and `Users\<name>` is replaced, whatever the name. The profile folder's name is added. |
| R3-C7 | medium | Observe's pictures connected Live when anything answered on port 8000, so a server's model path could reach a picture. | Pictures of Observe use the simulator unless `--observe start…` is asked for, and they no longer write to the runs. |
| R3-C8 | low | A user name that's an ordinary word (`max`) replaced every such word. | Ordinary words and short names are scrubbed in paths only. |
| R3-C9 | low | Scrubbing rewrote line endings. | Files are read and written as bytes. |
| R3-C11 | low | The harness's `/tmp/il-v/…` folders showed in the console. | They're rewritten to `runs/`. |

### Docs and screenshots

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R3-D1 | high | The quickstart never said to get the code. | "Get the code and start": `git clone`, `cd`, `.\start-labs.cmd`. The README too. |
| R3-D2 | medium | No restart, no Linux user, no fix for a missing `nvidia-smi`. | All three, plus the Windows driver as its own row. |
| R3-D3 | medium | "Turn Setup green" can't happen before Lab 1. | "Check Setup": the amber verdict is expected; press **Start Lab 1 →**. |
| R3-D4 | medium | "Never paste a key into the app" contradicted Lab 1's **Set keys…**. | It explains both ways, in the quickstart, README and getting-started. |
| R3-D5 | medium | "A number means in progress" was wrong. | Steps done are under each lab. |
| R3-D6 | medium | App-map labels covered the sidebar text they explain. | Labels sit beside their boxes. |
| R3-D7 | medium | Observe's picture lit "4" while 16 agents ran. | Pictures pick the count through the view (`RunAgents`). |
| R3-D8 | medium | The caption said a queue forms; the picture showed it draining. | The snapshot waits until requests queue. |
| R3-D9 | medium | Mark 4 called a physics section "predicted against measured". | "The physics, checked", and the page says where your guesses are. |
| R3-D10 | medium | The Calculator page described Guess first as Recall. | Recall hides the formula: you rebuild it, then estimate. |
| R3-D11 | medium | The README's first lab picture showed a locked step with a warning. | `--ready serve-small` shows the server step as up in the picture; nothing runs. |
| R3-D12 | medium | The tagline said everything is measured on your GPU. | "Measured where one GPU can show it, predicted or simulated where it can't." |
| R3-D13–15 | low | Labels over chips and headings; the Keys group cut off. | Moved; the Setup picture is taller. |
| R3-D16 | low | "Your answers stay with the report" next to "0 of 3 answered". | The picture's copy of the runs has three answers. |
| R3-D18 | low | Observe's page said its numbers came from `/metrics` beside a simulated picture. | "(here, from the simulator)". |
| R3-D19 | low | The Calculator page had no caveat. | "First estimates". |
| R3-D20 | low | Lab 1 said "several times" the floor beside a 25× gap, and assumed an H100. | "If it ran on an H100… often tens of times". |
| R3-D21–26 | low | No `make_lab1.py`; a button name; build first; links; jargon; "8 GB" twice. | All fixed. |

## Round 4

This round covered what was new since round 3: the walkthrough engine, Observe's record, replay and narration, the snapshot options, the screenshot scrub and the newcomer docs. It found 0 high, 9 medium and 11 low. Nothing crashed, lost data or wrote a key or personal data into a repo file.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R4-M1 | medium | A tour stayed on screen after the sidebar opened another page. | Opening another page ends the tour, unless the tour opened it. Test: `A_tour_ends_when_the_sidebar_opens_another_page`. |
| R4-M2 | medium | A narration card vanished when a tour started over it, or when you left Observe and came back, while the replay still waited on it. | The card comes back when the tour ends and when Observe is shown again. Tests: `A_narration_card_comes_back_when_a_tour_over_it_ends`, `…_with_its_page`. |
| R4-M3 | medium | Back from the lab tour's last stop did nothing for 16 s, then jumped to stop 2. | Back first puts the page where that stop expects it: the earlier stops' last tab, scroll, page and Calculator step. Tests: `Back_from_the_report_stop_lands_on_the_run_tab_quickly`, `TourRestoringTests`. |
| R4-M4 | medium | Exit code 2 didn't cover `--tour` or `--observe`. | A stop that doesn't exist, a malformed value, a replay that has fewer cards, or an Observe step that never connected all exit 2. Test: `A_stop_that_does_not_exist_is_refused`. |
| R4-M5 | medium | The Observe tour said each agent makes three chat requests. | Two: plan and answer, with the tool in between. |
| R4-M6 | medium | The Observe page said the queue forms once the KV cache is nearly full; the replay shows 7 waiting at 44%. | It now says the token budget, not memory, held them back. The "Queue and batch" stop names both limits. |
| R4-M7 | medium | The batching card said each agent slows only a little, beside an ITL eight times the single-user one. Some cards stated one card's numbers as facts for any server. | The card says each agent slows, partly from prefill sharing the steps. The numbers are given as an example: Qwen3-0.6B on an RTX 3070. |
| R4-M8 | medium | The screenshot scrub turned `Users\John Smith` into `Users\you Smith`. | Known names are replaced whole first; the path rules are case-insensitive, accept JSON's escaped slashes, and only match after a drive or a slash. Tests: `tools/docshots/test_make_shots.py`. |
| R4-M9 | medium | No tests for the tour engine or the scrub. | `TourBehaviourTests` drives the real window headless; the scrub has seven unit tests. |
| R4-L1 | low | During a tour, a focused slider lost its arrow keys and Esc closed the tour while typing. | Controls that use the arrows keep them; a text box keeps Esc too. Test added. |
| R4-L5 | low | A recording would keep a model's local path. | Sessions record the model's name (`Scrub.Model`). Test added. |
| R4-L8 | low | `--checks` saved Setup's report in a read-only snapshot. | It doesn't save. |
| R4-L9 | low | The walkthrough picture explained queueing over an idle engine. | It's taken over the replay, held at the moment a queue forms. |
| R4-L10, L11 | low | Small overclaims: every card pauses, commands run "exactly as shown", the rest of Lab 1 is hosted, keys never on a command line. | Reworded to match the app. |
| R4-L2–L4, L6, L7 | low | A card for a part that isn't drawn would sit top-left (no shipped cue does that); the spotlight redraws while idle; two cue events could cross; skipped session lines aren't reported; unknown names fail open. | Left for later; L7's case and slash gaps are closed by the M8 fix. |

## Round 5

This round checked the round-4 fixes and looked for regressions. It found 0 high, 1 medium and 11 low. All 18 docs shots rendered with exit code 0, and the scrubbed runs copy was clean.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R5-1 | medium | Back from the lab tour's last stop still took about 4 s on a fresh install, under the old stop's card, and a key pressed meanwhile counted from the old stop (Next could close the tour). | Back and Next count from the stop being moved to; the old card is dimmed and inert while the tour moves; a stop whose part isn't on the page at all is skipped after about 0.4 s instead of 1.4 s. Tests: Back lands in under 3 s; Next during Back's move keeps the tour. |
| R5-3 | low | `--tour n` exited 0 when stop n's part wasn't on the page, and the picture showed another stop. | Exit 2, naming the stop shown instead. |
| R5-4 | low | `--observe` accepted unknown values, and a `start` whose server never went live. | Both exit 2. |
| R5-5 | low | The scrub rewrote `/home/vllm` (a NIM's service account) and `/api/users/x` in URLs. | Service accounts stay; lowercase `users` counts only after a drive letter. Tests added. |
| R5-7 | low | The README said keys are never written to a file. | It names the one file **Set keys…** writes, readable only by you. |
| R5-9 | low | Gaps in the tour tests. | The Back test has a time limit; tests for a quick Next and for Escape in a text box. |
| R5-10 | low | `--tour x` reported "stop -1". | "not a stop number". |
| R5-11 | low | A replay of 16 agents lit the "4" button. | A replay lights its own run's count. |
| R5-12 | low | Setup's "Your keys" stop had nothing to frame before the first checks finished. | The Keys group is shown, "not checked yet", from the start. |
| R5-2, R5-6, R5-8 | low | Back can't return to a tour's own page after a `nav` stop (no shipped tour uses one); rare path forms the scrub misses (none occur in the runs); a vertical list keeps both arrow keys. | Left for later. |

Also in this round: Lab 2 has a memory bus width value (it was fixed at the RTX 3070's 256 bits), so on another card its bandwidth and decode floor come out right; the README says the labs are tested on an RTX 3070 and which two values to change on another card.

## Round 6

This round reviewed the whole app again after round 5. It found 1 high, 1 medium and 6 low.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R6-1 | high | Start, Setup, a lab's Report and the planned-lab pages didn't scroll: classes derived from `ScrollViewer` had no theme, so no template and no scrolling. | Each declares `StyleKeyOverride => typeof(ScrollViewer)`. Tests: each page has a scroll presenter, and Start scrolls with the mouse wheel. |
| R6-2 | medium | Lab 2's hints, explanations and bubbles kept the RTX 3070's 448 GB/s after you changed the bandwidth. | They name `{{bandwidth}}` and follow it. Test added. |
| R6-3 | low | Back during a stop's move could land on the wrong stop. | The card shows the stop it's moving to, dimmed, and keys count from there. |
| R6-4 | low | The screenshot scrub missed some path forms (WSL and Git Bash paths, names with a space). | Covered, with 10 tests. |
| R6-5 | low | Malformed `--observe` values were accepted. | Rejected with exit 2. |
| R6-6 | low | The Setup tour's second stop could frame nothing before the first checks. | The first group shown is always the one it frames. |
| R6-7, R6-8 | low | One replay test is occasionally flaky in a fully parallel run; more tests for a tour restarted mid-move. | Left for later: on the [roadmap](roadmap.md#5-review-leftovers). |

## Round 7

This round checked the round-6 fixes. All held, with no regressions. It found 0 high, 2 medium and 3 low.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R7-1 | medium | Section and station intros (and station highlights, fixes, questions and watch notes) that name a parameter were filled in once: Lab 4's intro kept "the next 3 tokens" after you set k to 1. | Lab text goes through `LabContext.Rich`, which rebuilds it when a value changes. Test added (Lab 4's intro follows k). |
| R7-2 | medium | Lab 5's report always compared your ITL with the RTX 3070's 2.7 ms floor, so the README's "change two values on another card" didn't hold there. | The report reads the floor station 1 worked out for your card. The hint and the explain-it-back question name station 1's floor, with 2.7 ms as the 3070's example. Test added. |
| R7-3, R7-4, R7-5 | low | Setup's Hugging Face row is cut off at 1100 px; Home and End don't scroll the pages; `--observe replay:0` plays the whole replay before failing. | Left for later. |

## Round 8

This round checked the round-7 fixes. Both held, with no regressions. It found 0 high, 1 medium and 4 low, all fixed.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R8-1 | medium | Lab 5 station 1's highlight still told everyone to keep "448 GB/s" and "2.7 ms". | "Your bandwidth and your floor for this model", with the RTX 3070's numbers as the example. |
| R8-2 | low | With no floor line from station 1 (run before the model was downloaded), the report showed X with no reason. | The report's note says what an X floor means and to run station 1 again. |
| R8-3 | low | Layer names that name a parameter ("OpenAI API :{{port}}") didn't follow it, on the station pills and in the stack diagram. | Both update when a value changes. |
| R8-4 | low | A Lab 2 answer and Lab 5's coach prompt gave the RTX 3070's numbers as the user's. | Labelled as the 3070's; the coach prompt says station 1 works out the user's card. |
| R8-5 | low | At k = 1, Lab 4's intro read "the next 1 tokens". | Reworded ("k = 1 draft tokens per step … at most k + 1"); the test checks both values. |

## From use: Observe's Record and Replay

Found by using the app, after round 8: Observe with a live vLLM server, and the header. 3 high, all fixed.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| U-1 | high | Replay ▾ opened an empty menu, so no session could be replayed. The menu was filled in its Opening event, after it had already taken its (empty) list. | Each click builds a new menu with the sessions there are now, then opens it. Test added: a mouse click lists the sample and the recording, and picking one starts its replay. |
| U-2 | high | With Narrate on in Live, narration cards were placed over the control row and covered ● Record, Replay ▾ and Narrate, so those buttons couldn't be clicked. In Simulated the row wraps differently, which is why earlier tests missed it. | Narration cards stay below the control row and the Road to Live strip, and jump out of that space at once when the row grows. Test added at four window sizes: no card covers a button of either. |
| U-3 | high | The header's Tour button did nothing on Windows. The header is the window's title bar (it drags the window), and the button wasn't marked as a button inside it, so Windows took the click as the start of a drag. The status chips were marked; Tour, added later, wasn't. Headless test windows have no title bar, so click tests passed. | Tour is marked like the chips. Test added: every button in the title bar is marked clickable (it fails without the fix). |

## Leftovers fixed on the improvements branch

The low items left for later in rounds 5 to 7, from the [roadmap](roadmap.md#5-review-leftovers), and two bugs found while
building GPU profiles.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R6-7 | low | One replay test failed about 1 run in 5. The session file stores times to the microsecond, so a replayed duration can be off by up to 1 µs, and the test allowed exactly 1 µs: floating-point noise tipped it over. | The comparison allows 2 µs (`FileRounding`, with the reason). 25 runs of the replay tests passed. |
| R6-8 | low | No test for a walkthrough stopped and restarted mid-move. | Test added: the restarted tour shows stop 1, the old move doesn't land, and Next works. |
| R5-6 | low | The scrub missed a name glued to other letters ("alicia_dev"). | The re-check now stops the run on a known name of 5 letters or more inside a longer word, rather than guessing a replacement. Test added; the real runs still pass. |
| R5-8 | low | During a tour, a focused vertical list (the sidebar, after a click) kept Left and Right too. | A vertical list keeps only Up and Down. Test added: with the sidebar focused, Right moves the tour. |
| R7-3 | low | Setup rows were cut off in a narrow window. | Title and summary sit in a wrap panel: a long summary moves under the title. Test added at 900 px. |
| R7-4 | low | Home and End didn't scroll the pages. | They scroll the page's own scroller when nothing focused uses them; a text box keeps them. Test added. |
| R7-5 | low | `--observe replay:0` played the whole replay before failing. | Cards are counted from 1: `replay:0` is refused at once. Test added. |
| G-1 | medium | A text box raises "text changed" later, on the dispatcher, even for the text it was built with. A card picked between building a lab page and showing it saved the old card's bus width as the user's own. | A box saves only a real change. Test added. |
| G-2 | medium | A lab page detached from the window (you'd gone to Setup) missed the card change, and showed the old card's values when you came back. | The values card catches up each time the page is shown. Test added. |

| CI-1 | low | The first CI run failed one test: a narrated replay showed "A request goes down the stack" instead of "A run starts". The replay reset its narration after starting the player's thread, so on a slow runner the thread applied the recorded run's start first, and the narrator took it as already seen. The same test had failed once locally under load. | `SessionPlayer.Begin` takes a callback that runs after the hub is cleared and before the first event plays; Observe resets its narrators there. Test added (it fails with the old order). |

Still open: Back can't return to a tour's own page after a stop that opens another page (no shipped tour has one).

## Review of the improvements branch

A fresh review of the six commits after the roadmap (AIPerf dashboards, energy, CI, GPU profiles, leftovers, live
AIPerf). It found 0 high, 3 medium and 5 low, all fixed. It also checked all 25 card files against NVIDIA's published
specs, and found them right.

| # | Sev | Finding | Resolution |
|---|---|---|---|
| I-1 | medium | Labs 7 and 8 serve from Dynamo's mocker, with no GPU, but their benchmarks recorded GPU readings: the report would price simulated runs from the desktop GPU's idle power. | They keep `--no-gpu-telemetry`, as Lab 9 does (`bench(..., gpu=False)`). Test added: mock labs record no readings; Labs 2–5 do. |
| I-2 | medium | A card picked "to plan for" fed commands that measure the real card: Lab 5 multiplied the 3070's memory clock by a 4090's bus width. | The pick means "the card in this PC", for when Setup got it wrong. Setup warns when the picked card's memory doesn't match the card it found, and so does each value it fills. Test added. |
| I-3 | medium | The live page waited 90 s from the start of the step, so steps that start vLLM first (Lab 2's `eager` and `q4`) never opened it. | It waits as long as the run lasts. |
| I-4 | low | Each step had its own live switch but one saved value. | One switch per lab: changing one changes them all. Test added. |
| I-5 | low | A port marker split across two output chunks would be misread. | `AiperfLive.MarkerReader` holds back a partial marker until its line is complete. Test added at four cut points. |
| I-6 | low | After Stop, the dashboard could still open the browser; a timeout could overwrite another lab's starting dashboard with Failed. | Stop bumps the dashboard's generation; the timeout sets Failed only if no other dashboard started meanwhile. |
| I-7 | low | A running dashboard didn't include runs finished after it started. | The bar says so, and Open starts it again over all the runs. Test added. |
| I-8 | low | Docs and Setup told users with an unknown card to set both values in Lab 2, but Lab 5 has its own bus width. | They name Lab 5's bus width too. |

Round 2 checked those fixes: all eight hold, with no medium or high left. It found four lows, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| I-9 | low | stdout and stderr were both fed to one marker reader, from two threads. | Only stdout, where the marker is printed, goes through the reader. |
| I-10 | low | A second click on a stale dashboard while the old one stopped could start an `aiperf plot` nobody tracked. | One start at a time: the button is disabled, and reads "Restarting…", until the old one has stopped. |
| I-11 | low | Setup and the README suggested picking "a GDDR6 RTX 4070", which no card file describes. | The pick is for a card nvidia-smi can't see or found wrongly; a version the files don't describe needs its values typed. |
| I-12 | low | A link to "4 · The report" used GitHub's anchor, which MkDocs spells differently. | The heading has an explicit anchor that both use. |

### Review of the simulated cards

A fresh review of the simulated data-center cards confirmed every card number (A100, L40S, H100, H200, B200 and
the 3070's power and BF16), and found 2 medium and 6 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| S-1 | medium | The card quoting the bandwidth fired at 5% KV, which a data-center card never reaches; where it fired, it said bandwidth sets the pace, though on an H100 the fixed cost is 71% of a step. | "Memory sets the pace" fires while decoding when reading the weights is most of a step (`floor_share >= 50`); a new card, "The fixed cost sets the pace", fires when it isn't. The one-user card names both costs. A test checks each card gets the right one. |
| S-2 | medium | Live read this PC's bandwidth once, when Observe opened, so a card Setup found later never counted. | Live asks for it on every narration tick. A test changes the card mid-run against a fake server. |
| S-3 | low | The `sim@card` snapshot could pick the card while the first Connect was still running, and silently show the 3070. | `PickGpu` says whether it started; the snapshot retries and fails when the card didn't load. |
| S-4 | low | A 0.6B model on an H100 drew 595 W, the 3070's curve scaled to 700 W. | The load share scales with how much of a step reads memory, relative to the 3070: about 250 W. |
| S-5 | low | A desktop card would get vLLM's 90% of memory, unlike the labs' free-memory rule behind the 3070's 20,000 tokens. | Desktop cards start from the 3070's measured KV cache, plus 90% of every GiB beyond 8. |
| S-6 | low | Setup's "card in this PC" picker listed data-center cards. | They're left out (one picked earlier stays). |
| S-7 | low | The imaginary card's tooltip said "imaginary" twice and its label hard-coded 16 TB/s. | Once, and derived from b200.json. |
| S-8 | low | `PickGpu`'s comment said running agents stop; it returns instead. | The comment says what it does. |

### Review of scenarios and assist mode (round 2)

The same reviewer verified the card fixes on a clean copy (344 tests passed) and reviewed the scenarios and assist
mode, with probe runs in the simulator. It confirmed the scenarios' claims (the long prompt takes the whole budget of
each step; 16 agents need 3.6 times the 6,000-token cache; caching off means 0% hits) and that slow time keeps every
duration in simulated seconds. 3 medium, 6 low and 1 nit, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| A-1 | medium | The pace cards needed a running request at the moment of the poll, which a fast card rarely has: a 16-agent B200 run showed no pace card at all. | They fire when the last window decoded tokens. A test feeds windows with nothing running at the poll. |
| A-2 | medium | Assist blamed the token budget for most queues in the KV pressure scenario, even when nothing was prefilling: a 1,200-token prompt can't start in a cache only 75% full. | The budget is named only while prompts are being prefilled; otherwise the line says a request needs free blocks for its whole prompt. |
| A-3 | medium | The burst scenario kept 48 requests in flight for the whole run (a closed loop), so a faster card got more traffic, not a shorter burst. | `burstRequests`: 48 one-shot requests, sent once. A test counts them. |
| A-4 | low | Run agents and Other client stayed enabled while the scenario's card was read; clicking Run then skipped the scenario's traffic, and its end turned off the user's own other client. | Both wait during the lead; the scenario restores the other client it found; the traffic call says whether it started. |
| A-5 | low | A preemption stayed "now" for 3 simulated seconds: most of a burst run's lines. | 0.75 s (the 2.5 s hold still lets it be read). |
| A-6 | low | The prefill rate counted prompt tokens found in the cache. | It counts the computed ones only (× (1 − hit rate)). |
| A-7 | low | Assist's decode lines left out the fixed cost, contradicting the fixed-cost card on big cards. | They name it. |
| A-8 | low | The long prompt's delay is a small-card effect (842 ms on the 3070, 41 ms on an H100). | The scenario's card says so and suggests comparing. |
| A-9 | low | The Other client button said "off" while a scenario's other client ran. | It names the scenario's. |
| A-10 | nit | A desktop card under 8 GB got the 3070's whole cache. | It loses the difference. |

### Review round 3: the round-2 fixes and the lab planner

The reviewer confirmed the pace cards now fire on the H100, the B200 and the imaginary card in real runs, and that
the burst sends exactly 48 requests. It found the planner sound: the KV estimates, Lab 3's proportions (an LRU
simulation gives 28–29% hits on every tier, as on 8 GB), the bigger models fitting beside Windows, and plan values
never being saved as the user's own. 1 medium (A-2 again) and 6 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R3-1 | medium | Assist still guessed why requests wait from counters that lag: prompt tokens are credited when a prefill ends. | The simulator reports why the first waiting request can't start (token budget, free blocks, sequence limit, a preemption) and whether the step prefilled; Assist uses that. For a real server, whose metrics don't say, the line names both causes. A scenario test checks the reasons. |
| R3-2 | low | Lab 3's report read today's prefix pool, not the one step 4 ran with. | Runs keep the parameter values they ran with; reports read those. |
| R3-3 | low | Lab 5's station 8 prompt hard-coded the 1–64 sweep. | It uses `{{levels}}`, and station prompts show current values. |
| R3-4 | low | Lab 3's sentence said "on my RTX 3070" on every card. | `{=gpu}` names the card. |
| R3-5 | low | Lab 2's ideas mentioned only the weights; Qwen3-4B and 8B take 144 KiB of KV per token. | The ideas say so. |
| R3-6 | low | A bigger model kept after switching to a smaller card had no warning. | The value's line says it came from an idea for bigger cards and may not fit. |
| R3-7 | nit | Overlapping tier labels, a stale path in a comment, "the knee lies past 64" stated as fact. | "16 GB-class" labels, the path fixed, "can lie". |

### Review round 4: the round-3 fixes, the Calculator's card list, sharing a card's result

The reviewer confirmed the round-3 fixes in real runs at ¼× speed: the long prompt showed the token-budget line, and
KV pressure showed the free-blocks line every time. 4 medium and 7 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R4-1 | medium | The "idea for bigger cards" warning fired on the card's own idea (the 8B on a 24 GB card). | No warning when a tier the card belongs to offers the value too. |
| R4-2 | medium | A card result could carry a path (a model served from `~/models/...`) or a free-form engine (a wheel path, a URL with a token). | Models must be `org/name` ids and the engine a pinned `vllm==X.Y.Z`, read from what the install printed. The table script checks the same. |
| R4-3 | medium | A card picked by hand put its name and bandwidth on another card's numbers. | The result names the card step 1 read, and is refused when the bandwidth used isn't that card's (unless typed by hand). |
| R4-4 | medium | The Calculator dropped card files that shared memory and bandwidth with each other (4070, 4070 Super, 4070 Ti). | Card files are compared only with the catalog's own entries, and compute counts too. |
| R4-5 | low | A request that arrived mid-step had no wait reason. | "It just arrived: the scheduler looks at the queue when the step ends." |
| R4-6 | low | A replay of a simulated session said "the server's metrics don't say which". | "This recording didn't keep which." |
| R4-7 | low | The result's date and engine were read when saving, not when the runs happened. | The first run's date; the engine its install printed. |
| R4-8 | low | The app and the table script checked different things; a text number crashed the script. | The same rules in both, as messages. |
| R4-9 | low | Two messages blamed the wrong cause (a negative intercept, a missing step 1). | They name the cause. |
| R4-10 | low | Saving the same card on the same day replaced the file silently. | The status says it replaced it. |
| R4-11 | low | The script rewrote the README with LF on a Windows checkout; a test wrote into the repo's own `community/results`. | Line endings kept; the test saves into a temp folder. |

### Review round 5: the round-4 fixes, AIPerf beside the server

The reviewer confirmed the round-4 fixes, then ran a real AIPerf 0.15 against Lab 1's mock server and read its live API
from Windows, warmup and a two-level sweep included. 1 high, 2 medium and 5 low; all but one low fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R5-1 | high | The comparison started during AIPerf's warmup. The server counted the warmup's requests, AIPerf didn't, so the token gap read +150–200 % and the "Someone else is here" card blamed another client that wasn't there. The progress shown was the warmup's. | AIPerf's phase is read from `/api/progress`. While it warms up the client layer says *warming up (not counted)* and there is no comparison; it starts on the first reading in the profiling phase, on both sides. |
| R5-2 | medium | AIPerf counts a request's tokens when it ends; the server's tokens/s came from `generation_tokens_total`, which grows token by token. A closed loop finishes in waves, so the gap swung 0–94 % with AIPerf alone and the share card fired. | The server's side counts the tokens of finished requests too, from vLLM's `request_generation_tokens` histogram (now in the simulator and in recordings). Servers without it fall back to the count. The share card and the panel also wait for two rounds of requests. |
| R5-3 | medium | The "Two clocks" TTFT card fired in Simulated, blaming the network the simulator doesn't have, after too few requests for the two means to cover the same ones. | Off in Simulated, and only after two rounds (requests finished ÷ concurrency ≥ 2). |
| R5-4 | low | With two AIPerf runs, the lowest port won even when it benchmarked another server. | The run whose model matches the server's is read first. |
| R5-5 | low | Matching names by their last part took `meta/llama-3.1-8b-instruct` for `meta-llama/Llama-3.1-8B-Instruct`. | Last parts are compared only when one side is a bare name or a local path. |
| R5-6 | low | The run and its starting point were two separate fields, read and written from three threads. | One lock around both. |
| R5-7 | low | A recording scrubbed AIPerf's model as text and the server's as a model, so a model served from a folder didn't match in a replay. | Both scrubbed as a model. |
| R5-8 | low | The roadmap called queueing one of the client–server gaps; the server's own TTFT already includes its queue. | It names the network, HTTP and the API server's work. |
| R5-9 | low (open) | A recording started mid-run doesn't keep where the live comparison started, so its replay compares from the recording's start. | The panel says how many seconds it covers. |

### Review round 6: the round-5 fixes, against a real AIPerf

The reviewer ran a real AIPerf 0.15 sweep (concurrency 2 and 8, a 16-request warmup) against a copy of Lab 1's mock
that also serves vLLM's metrics, with Observe in Live, and the simulator's AIPerf-like client alone for about 75 s.
The warmup fix and the simulator held. 1 high, 1 medium and 2 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R6-1 | high | The comparison started at Observe's first poll in the profiling phase, 1–2 s in. The server had already counted the first wave's TTFTs, all sent at once and the slowest; AIPerf counted them later, when they ended. So only AIPerf's side had them: a 6.7 ms "outside the engine" for a real 1.3 ms. | Observe keeps about two minutes of the server's readings. The server's side starts at the reading just before AIPerf's profiling began (from `/api/progress`'s timestamps), AIPerf's from zero, so the first wave counts on both. |
| R6-2 | medium | AIPerf's numbers lag by up to its stats interval (5 s with Watch live), the server's by under a second, so right after a wave the token gap jumped (+100 % at 3 s, +33 % at 6 s) and the share card could fire with AIPerf alone. The panel named a cause before two rounds. | The server's side is read at the moment AIPerf's numbers describe. The share card and line need the gap to hold over AIPerf's last three readings, and the panel says nothing about causes before two rounds. |
| R6-3 | low | When `/api/progress` failed on the poll where the phase flipped, the warmup's start was kept. | A missing answer keeps the run's last known phase; an AIPerf that never reports one counts as profiling once it has counted a request. |
| R6-4 | low | A request-rate run's "round" was one request. | Its round is the requests in flight. |

### Review round 7: AIPerf's timing at the labs' stats interval

The reviewer repeated the live check at `--stats-interval 1` and at 5, the interval the labs' Watch live switch uses.
The round-6 fixes held at 1 and failed at 5. 2 high, 1 medium and 1 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R7-1 | high | The age of AIPerf's numbers came from its progress, which updates every 2 s; its metrics update every 5 s. Observe read the server later than the client's numbers: token gaps of +54 % to +120 %, and a false 3–4 ms TTFT card. | The progress' timestamps only find the phase start. AIPerf's numbers are timed by when they last changed: half a poll before the poll that saw them change, and the same moment while they stay the same. |
| R7-2 | high | At stats-interval 1 the first poll in profiling had no progress timestamp yet, so the start was never aligned and the first-wave bias stayed (18.6 ms at one round). | A start taken without the timing is taken again, aligned, at the first reading that has it. |
| R7-3 | medium | The held gap compared times for exact equality, and two polls of the same numbers had slightly different times, so one reading filled two of the three slots. | Readings are keyed by the numbers they show: polls of the same numbers are one reading. |
| R7-4 | low | A WSL clock ahead of Windows by over 0.5 s lost the timing; one behind by up to 15 s moved the start earlier. | The smallest lag of the run estimates the clocks' offset, which is taken off. |

### Review round 8: clean at both stats intervals

The reviewer repeated the live check at `--stats-interval 5` and 1. With AIPerf alone the token gap stayed within
10 % from the first readings and settled within ±3 %; the TTFT card and the share card never fired; the start was
aligned at both levels. Nothing medium or high. The four lows were fixed anyway:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R8-1 | low | The first wave's one-off TTFT (about 18 ms at concurrency 8) only stayed off the TTFT card because of its 10 s gate; a slow model could reach two rounds with the bias still in. | TTFT is compared from the second round on, on both sides; the card and the panel's TTFT line wait until it is. |
| R8-2 | low | A clock offset under 3 s between Ubuntu and Windows went uncorrected. | AIPerf's progress is timed by when its timestamp changes between Observe's polls: no clocks are compared. |
| R8-3 | low | Sessions recorded before the progress' age was renamed lost it. | "age" is read when "page" is missing. |
| R8-4 | low | Joining a run mid-way paired AIPerf's numbers of unknown age with the server as it was. | A start taken from counts Observe hasn't seen change is taken again at the first change. |

### Review round 9: the imaginary-card designer

The reviewer ran designed cards in Simulated and the designer at 1280×800 and 1920×1080. One user's step matched the
prediction within 3.5 %, the starting values matched each card, and the flyout fit. 1 medium and 7 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R9-1 | medium | An arrow key moved a log slider by ×2.7, so an H100's 3,350 GB/s couldn't be set from the keyboard; Esc didn't close the panel. | Arrow keys move a fiftieth of the range (×1.11 for bandwidth), Page keys a tenth; Esc closes it. |
| R9-2 | low | The one-user prediction left out the user's own KV read (+29 % at 4,000 tokens on a 3070-like card). | It uses the simulator's own step formula at an agent's average 2,400-token context, and counts KV in the share of the step spent reading memory. |
| R9-3 | low | The TTFT line ignored that a long prompt is prefilled in chunks, each paying the fixed cost and a weight read (about 2× low at 5,000 TFLOPS). | It counts the chunks. |
| R9-4 | low | The KV line ignored vLLM's 256-sequence limit. | It says when the batch limit binds first. |
| R9-5 | low | A card designed from the 3070's numbers got twice the measured 3070's KV cache, unexplained. | The line says the cache is sized as on a server, beside the measured 3070's 20,000. |
| R9-6 | low | Power was inherited from the starting card without saying so. | A line says so, and that energy per token on a made-up card is a guess. |
| R9-7 | low | The card button's label wrapped the header at 1280×800. | An imaginary card shows as "Imaginary (4.5 TB/s)". |
| R9-8 | low | A pick while agents ran was dropped silently; the session list didn't name the simulated card. | The panel stays open and says to stop the agents first; simulated sessions name their card. |

Round 10 checked the fixes with real keyboard input (arrow, Page, Home/End, Tab and Esc inside the flyout) and compared
the predictions with the simulator on three cards: one user's ITL within 1 % and a 4,000-token TTFT within 7 %. No
medium or high findings. Its three lows are fixed: the card button reads "on Imaginary ▾" with the card's full name in
its tooltip (it still added a header row at 1280×800), an imaginary card's sessions show its bandwidth so two of them
can be told apart, and the engine now times its steps with the same `SimSpec.StepSeconds` the designer predicts with.

### Review round 11: pricing a whole sweep

The reviewer probed the pick with ties, a knee, non-power-of-two levels, Lab 8's sweeps (no GPU readings, so hidden)
and the markdown, and checked the arithmetic. 2 medium and 5 low, all fixed:

| # | Sev | Finding | Resolution |
|---|---|---|---|
| R11-1 | medium | Every lab was judged at p95, but Lab 5's knee, curve panel and report use p50, so its report could name two different levels. | A lab with a curve panel (Lab 5) is judged at p50, Lab 2 at p95; the text names the percentile. |
| R11-2 | medium | A cloud price of 0 made every level cost 0.00 and picked 1 user. | A price of 0 or less means no cloud price: electricity decides. |
| R11-3 | low | A level with failed requests vanished, and the text could say "sweep further" past it. | It's kept, marked on the chart, named in the text ("16 users had 7 failed requests: it doesn't count"), and never picked. |
| R11-4 | low | "Cheaper than one user" when the sweep didn't start at one user. | It names the first level swept. |
| R11-5 | low | "1 users" on the line label and the button. | Fixed. |
| R11-6 | low | Long target labels ("ITL target 20 ms") were pushed inside the plot, under the curve. | The right margin grows to the longest label, up to a third of the chart. |
| R11-7 | low | Only tooltips showed which levels miss a target. | They're marked in a second series, "misses a target". |

Round 12 confirmed each fix on Lab 2's and Lab 5's real report paths and at report widths from 640 to 1,010 px. No
medium or high findings. Its two lows are fixed: a level where every request failed (no throughput, no energy) is
still named instead of vanishing, and the cost chart's legend and title are shorter so they don't overlap on a narrow
chart. It couldn't reproduce the replay test's one failure; the C: drive had been full, so the test now reports how
long it waited, the files it found and the free disk space.

Round 13 checked the simulated cards' scheduler limits against vLLM 0.19.1's own rule (`get_batch_defaults`: 70 GiB of
device memory and not an A100 gives 1,024 sequences and 8,192 tokens a step) and ran the long-prompt and burst
scenarios on an H100: the delay nearly vanishes and the burst clears in about 0.1 s, as their texts say. No medium or
high findings. Its two lows are fixed: the designer rounds memory to whole GB, as its label does, so two cards that
both read "70 GB" get the same limits; and the sweep chart's axis follows the first level without errors.

The FP8 KV cache experiment for the next lab also turned up two vLLM 0.19.1 limits on an RTX 3070: FP8 weights
quantized at load time (`--quantization fp8`) load and run but produce garbage text, and an FP8 KV cache doesn't start
(FlashInfer needs the CUDA compiler; Triton accepts only E4M3, which Ampere can't run).

Round 14 reviewed the replay GIF export (roadmap item 13). Pillow decoded every frame of six noisy 1200×700 test
frames exactly as the tests' own decoder did, including the LZW table resets and code-width edges; the palette is off
by about one level on a real Observe frame. No medium or high findings. Its six lows are fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R14-1 | low | A page resized mid-GIF froze the GIF, though the note said it was saved. | The GIF keeps its first size; the resized scene is drawn top left on the background. |
| R14-2 | low | Picking another session kept recording, under the first one's name. | The GIF stops when the replay on the page changes. |
| R14-3 | low | ● GIF after the end saved a 1-frame still. | It plays the replay again from the start, then records. |
| R14-4 | low | An encoder error (a full disk) showed only at Stop, up to 90 s later, and left a partial file. | The capture stops at once, says "Couldn't save the GIF", and deletes the file. |
| R14-5 | low | Two GIFs started in the same second got the same name. | The second gets -2, the next -3. |
| R14-6 | low | The docs said a clip is "a few hundred KB" (a busy 20 s clip is about 1.6 MB) and implied narration cards show. | Sizes corrected; the docs say cards aren't in the GIF and the 90 s cap includes pauses. |

The GIF test also failed once: it checked the "GIF saved" note before the encoder had finished. The page now says
"Saving the GIF…" until the file is written, and the test waits for that.

Round 15 reviewed Compare two runs (roadmap item 13) on the sample session and on synthetic runs built to break each
sentence. Two medium findings and seven lows, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R15-1 | medium | TTFT p50 mixed plan calls (a long prompt) with answer calls (a short one), so a change in the mix of calls looked like a change in speed. | TTFT is compared per step: one sentence for plan calls, one for answer calls, each at p50. |
| R15-2 | medium | Some sentences were false or empty: "1× higher", "the same load" when the agent counts differed, and two runs on different cards compared without saying so. | Within 5% reads "about the same"; under 1.5× a percentage; from 1.5× a ratio. Different cards are named, and ITL says which card is faster per token. |
| R15-3 | low | With nothing ever waiting, the Waiting chart's axis read 0 0 0 0. | Its axis goes up to at least 4. |
| R15-4 | low | Failed calls didn't show anywhere. | A Failed column, and a sentence when either run has failures. |
| R15-5 | low | A session with several batches of agents was compared as if it were one. | The table shows agents × batches; the run time adds up the batches; a sentence says so. |
| R15-6 | low | With prefix caching off, the hit rate showed 0% and the text blamed the prompts. | The table says "off", and a sentence says caching was off in that run. |
| R15-7 | low | The view read sessions on the UI thread, read the same file again on every change, and kept the old charts when a session couldn't be read. | Sessions load in the background and are cached by path; a stale load is ignored; the charts clear. |
| R15-8 | low | The charts had no legend, and A and B differed only in colour. | A legend inside each chart; B is dashed (lines) or hollow (points). |
| R15-9 | low | ITL divided by streamed chunks, not tokens, so a server that sends several tokens per chunk looked slow. | ITL uses the usage count when the server reports it. |

Round 16 checked the round-15 fixes and Lab 10, structured output, running all four of its steps on the RTX 3070. All
nine round-15 findings held, except one gap in the simulator (R16-10). One medium finding and eleven lows, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R16-1 | medium | Lab 10 ranked xgrammar against llguidance per token on noise: the review's run came out the other way round (+1.2%/+2.7% against +1.0%/+1.5%). | Both are described as 1 to 3% of ITL, too close to tell apart in 20–24 requests. The text compares what clearly differs: a new schema's compile and the first request. |
| R16-2 | low | The 0.6B's new-schema cost was put down to its shorter step. Both models share Qwen3's tokenizer, which the grammar is compiled against. | The compile and the first request are described as about the same as with the 1.7B. |
| R16-3 | low | The first-ever structured request's seconds were put down to the vocabulary, without evidence. | Described as one-time work cached on disk. |
| R16-4 | low | A hint said a GPU step takes about 5 ms; the 1.7B's takes 9. | About 9 ms. |
| R16-5 | low | The per-kind table counted out of 20 at one user and 24 at eight, without saying so. | Its sub-line gives both denominators and why. |
| R16-6 | low | ITL divided by tokens − 1 when a stop token, which streams no text, was counted: about 1.5% low. | One gap fewer when the answer ends with a stop token. |
| R16-7 | low | Answers with a fresh schema were checked against the base schema, which forbids the extra field the fresh one allows. | Each answer is checked against the schema it was sent. |
| R16-8 | low | The check step cached only the main model, though the optional step's message says it downloads anything missing. | It caches the smaller model too. |
| R16-9 | low | A change of −0.4 printed as "-0". | The script and the reports print 0 without a sign. |
| R16-10 | low | In the simulator's prefix-caching-off scenario the comparison read 0% hits, not "off": the simulator counted lookups that vLLM doesn't make without a cache. | No lookups are counted when caching is off; the scenario test checks it. |
| R16-11 | low | "They have no first token" was wrong for a call that failed mid-answer. | "Calls that failed before their first token are left out of the times above." |
| R16-12 | low | "Decode speed barely moved" used ±15%, beside a sentence saying 12% higher. | The same 5% as "about the same", with a test either side. |

The flaky replay test didn't fail in 20 runs, alone or beside the other suites.

Round 17 checked the memory-budget change, the round-16 fixes, Lab 11 (long context) and the prefill corrections in
Observe and the Calculator. It reran Lab 11's main step on the RTX 3070 and reproduced its numbers within 1–2%
(1,874 ms at 15,000 tokens, attention 41%, a 327 ms pause), and checked every model's head count. All twelve round-16
fixes held. Two medium findings and seven lows, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R17-1 | medium | When CUDA couldn't start but nvidia-smi worked, every step that starts vLLM ended silently: under `set -e`, the failed probe stopped the step before the promised fallback to nvidia-smi, and before vLLM could say what was wrong. | `\|\| true` after the probe; the content check requires it. Tested with CUDA hidden: the step prints "unknown MiB says CUDA", budgets from nvidia-smi and starts vLLM. A new bubble says CUDA couldn't be read. |
| R17-2 | medium | With a lower max model length, the client shortens the long prompt, but Lab 11's report still called it a 15,000-token prompt, in the tile, the table and the say-it sentence, and left the 15,000 row empty. | The client prints the length it used and the long prompt's TTFT under a fixed key; the report labels both with the measured length. A bubble says when the prompt was shortened. A test covers a 7,192-token prompt. |
| R17-3 | low | The no-chunking text said one piece was faster because every chunk reads the weights again. At 4,096 tokens two chunks cost only 5 ms more than one, and the difference sits in the fit's squared part. | The text says so: each chunk's attention reads back the chunks before it. The 512-token text no longer adds up weight reads either. |
| R17-4 | low | "8 steps, one per 2,048-token chunk": the slow-step count includes any slow step, and came out 9 in some runs. | "About one step per 2,048-token chunk (8 here)". |
| R17-5 | low | The cannot-conclude list blamed `--max-num-partial-prefills`, which vLLM 0.19's V1 scheduler doesn't read. | A long prompt's chunk takes the whole step budget, so a second waits; `--long-prefill-token-threshold` caps one prompt's share. |
| R17-6 | low | The texts put the whole gap between the two free-memory readings down to WSL; about 150 MiB of it is the probe's own CUDA context. | The comment, the annotation and the bubble say both. |
| R17-7 | low | Nits: "vLLM's log below" (it's above), "Ubuntu's own Python" (it's the lab venv's, in Labs 5, 10, 11 and 12), "the same +4.3 ms as the 1.7B" (4.1), vLLM's warning when chunking is off had no bubble, and recall r3 sent learners to Lab 8 for disaggregation (Lab 6 compares it). | All corrected; the warning has a bubble. |
| R17-8 | low | The Calculator's 59% matched Lab 11 partly by luck: for the 1.7B it gives 34% against the measured 43%. | Called an estimate wherever it's quoted, with both models' numbers; the test pins both as the formula's values. |
| R17-9 | low | Simulated TTFT came out about 8 ms below Lab 11's for short prompts: the simulator had no time outside the engine. | A request spends 8 ms in the HTTP request and the API server before the scheduler sees it, not counted as waiting; the TTFT test no longer adds it by hand. |

Round 18 checked the round-17 fixes: the memory probe under `set -euo pipefail` (normal, CUDA hidden, vLLM's venv
missing), Lab 11's report for a shortened prompt on a real run (7,192 tokens), and the simulator's 8 ms before the
scheduler (aborts during it, 64 arrivals in one step, a request too big for the KV cache). All nine held. No medium
or high findings; four lows and four nits, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R18-1 | low | Lab 11 said each chunk's attention reads back the keys and values of the chunks before it, "which one pass doesn't need". vLLM's FLASH_ATTN backend reads the KV cache for every prefill, one pass too; the runs show only that attention costs more in chunks. | The texts state the measurement, not a mechanism. |
| R18-2 | low | In the simulator, a request past its 8 ms didn't count as waiting until the step running then ended: during a long prefill step, the Waiting chart and Assist under-reported. | It joins the queue at its time, step or no step; a test checks it during a 12,000-token prefill. |
| R18-3 | low | In Lab 2's quantized step, the memory probe's `2>/dev/null` chip showed the text for the offline download attempt, which shares the chip. | One text covers both uses. |
| R18-4 | low | Lab 11's prediction labels said "a 15,000-token prompt" beside values measured on a shortened one. | "The long prompt, N tokens asked for". |
| R18-5 | nit | The CUDA-unknown bubble said PyTorch couldn't open the GPU, also when vLLM's venv is missing; the budget bubble said "the smaller reading" with only one; a Sizing comment blamed slow attention kernels; narration's TTFT card left out the trip to the server. | Each says what it measures. |

Observe's stories (recorded scenarios) were built after round 18. Recording them found a test bug: the AIPerf
narration test connected without naming a mode, so with a vLLM listening on port 8000 it went Live and its simulated
AIPerf never started. It names Simulated now.

Round 19 checked the stories and the round-18 fixes. It recomputed every number on the cards from the recordings, checked
the scheduler claims against vLLM 0.19.1's code, reproduced both runs on the GPU, and probed the replay's lifecycle.
One medium finding and five lows, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R19-1 | medium | The stories' headline numbers included the GPU waking up: the recording left it idle before the long prompt, an idle RTX 3070 drops its clocks after about 2 s (to 270–405 MHz, 210 MHz in deep idle), and the long prefill ran while they came back. 807 ms to the agents' first token was 523–548 ms on a busy GPU; "1.58 s instead of 1.45 s" was mostly the same effect. | The recording test runs the agents and one long prompt first, so the recorded one starts on a busy GPU. Both stories were recorded again (528 ms; 263 ms with the cap; 1.17 s against 1.21 s) and their cards rewritten. A test recomputes the cards' numbers from the recordings. |
| R19-2 | low | A story whose card id clashed with a usual card failed only after the page had been torn down. | The story's cards are combined with the usual ones before anything stops; a test covers the clash. |
| R19-3 | low | One story file that couldn't be read hid every story. | Each file is read on its own; a test locks one. |
| R19-4 | low | The cap's card said a prompt longer than 1,024 tokens gets at most 1,024 a step. vLLM counts the tokens still to compute after prefix-cache hits: the agents' 2,000-token prompts escape the cap because only a few tokens of each are left. | The card says so. |
| R19-5 | low | The docs said the agents' tokens came 19–34 ms apart while the long prompt was prefilled; that is each call's average, and during the prefill they came about 100 ms apart. | The card shows the poll's spacing and gives the per-call averages as such. |
| R19-6 | low | Two quick picks in Replay: the slower file to load won. A story beside your own recording narrated it without the menu saying so. | The later pick wins; such a recording is listed as a story. |

Calibration, for later: a 2,200-token chat call spends about 45 ms outside vLLM's engine, where the simulator allows 8 ms.

Round 20 checked the round-19 fixes. It reproduced both stories on the GPU (508–510 ms and 258–270 ms to the agents'
first token, 1.16 s and 1.21 s for the long prompt's answer), recomputed every card's number, played the blocked card 29
times from ¼× to 4×, and probed the replay races. No medium or high findings; four lows and a few nits, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R20-1 | low | Pressing Live or Simulated while a long recording loaded left Run agents greyed out: the overtaken replay returned quietly, and the page then acted as if it had started. | StartReplayAsync says whether it started; the page changes its buttons only then. A test overtakes a slow load. |
| R20-2 | low | The cap's card said the agents' tokens go in the step after the one under way. vLLM schedules a step ahead, so they wait for that one too: about 212 ms in the engine, not 120. | The card says so. |
| R20-3 | low | CONTRIBUTING gave a slow fresh vLLM as the reason to warm up, not the idle clocks: up to 1.5 s idle cost nothing, 2 s or more cost 180–310 ms. | It says to keep the GPU busy until the recorded run, and how to check. |
| R20-4 | low | "About 0.8 s by Lab 11's fit" for the 0.6B, though Lab 11's fit is for the 1.7B. | "On its own, 12,000 tokens take about 0.83 s with this model on this card." |
| R20-5 | nit | "Nothing ahead" for answer calls that went in two at a time; 99.5% printed as 100%; a mistyped flag ignored; the t=0 poll not marked as taken before the recording; a Connect landing between a replay's checks and its go-ahead lost; nothing tied the blocked card's 0.2 s to the run's start. | Each fixed; a test ties the card's time to the recording. |

Left as they are: a bad file picked after a good one cancels the good one (the latest pick is the one wanted), and the
recordings' first poll window carries the warm-up's last request (no card reads it).

Round 21 reviewed the round-20 fixes and the card tensor rates with lab text that follows its models. It checked all 25
card files against NVIDIA's whitepapers and spec pages, rendered Lab 2 on 8 to 32 GB cards with each plan idea, simulated
GeForce cards in Observe, and found one medium and six lows, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R21-1 | medium | Clicking a command chip showed raw `{{model_big.weights_gb}}`: chip explanations (annotations and parameter help) never went through the page's prose. 21 chips in Lab 2. | One method builds what a chip shows, with its values filled in; a test explains every chip of every lab and fails without the fix. |
| R21-2 | low | "Anything about a model you didn't run, such as the original lab's 8B" was false on a 24 GB card that ran the 8B. | "Anything about a model too big for your card". |
| R21-3 | low | The download step said the files are about the weights' size; they hold the output matrix twice (1.50 and 4.06 GB). | "A bit more than … that vLLM will load". |
| R21-4 | low | The roadmap counted 15 whitepaper cards and 9 derived (14 and 11), and the derived cards' sources said NVIDIA publishes no tensor rate, though Ada's and Blackwell's give a sparse "AI TOPS". | Counts fixed; "no dense tensor rate". |
| R21-5 | low | CONTRIBUTING's "BF16 = 2 × FP32" rule holds for GeForce cards only (an RTX A6000 is 4×, an A100 16×). | It says so. |
| R21-6 | low | Observe's own-card entry: the note described the data-center KV sizing, the label said "from Setup" for a picked card, and the menu was built once, so picking a card later left it stale. | An accurate note, "(your card)", and the menu follows card changes while Observe is open (tested in a window). |
| R21-7 | low | An unlisted model read "? parameters in ? bits", and ids were case-sensitive. | Ids match in any case; an unlisted model's size and format come from its id. |
| R21-8 | nit | "To your card's 448" without GB/s; the 1.7B's floor 7.6 ms where its 1.72B parameters give 7.7; 99.95% printed as 100.0%; the warm-up cost 150–310 ms, not 180–310; Surprise me picked GeForce cards at cloud prices and TP 8. | Each fixed; Surprise me keeps to data-center GPUs (tested). |

Left as it is: the simulator's full-load power is 85% of the board's limit for any model, which overstates energy per
token for a small model on a big card. The own-card note now says so.

Round 22 checked the round-21 fixes. It diffed all 3,726 chip explanations before and after: 49 change, each a
placeholder now filled in, including 28 older ones in Labs 4, 5, 7, 8 and 9 that the fix also cured. No medium or high
findings; three lows and a few nits, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R22-1 | low | After the PC's card changed, Observe's card menu lost its ✓, or listed the card being simulated twice as "your card": the rebuilt list held new cards, and the menu compared them by reference. | Cards are matched by id; a card in use that the list no longer has is listed once, no longer "yours" (a flag, not part of its label). The window test checks the ✓. |
| R22-2 | low | The download step said every model's files hold its output matrix twice; Qwen3's 8B and bigger don't tie it. | It says Qwen3 up to 4B. |
| R22-3 | low | The 4-bit step said "(AWQ)" whatever model was set; ids with FP4, MXFP4 or w4a8 gave no bits, a BF16 "qat-int4-unquantized" checkpoint gave 4, and Llama 4's "17B-16E" gave its active size. | "N bits (the default is an AWQ build)"; the id rules handle each case, with tests. |
| R22-4 | nit | "More than a 12 GB card has" (16.4 GB doesn't fit 16 GB either); the Surprise me test passed with no setups found; the own-card note didn't say the power rule overstates a small model's energy. | Each fixed. |

Round 23 reviewed Lab 12 as rebuilt to need no download (Qwen3-1.7B in BF16 and in FP8 made at load, Qwen3-4B-AWQ),
its optional download section, and the new step links. It checked every number against the RTX 3070 runs and their
arithmetic, rendered the report from those runs, and tried 19 hostile parameter values on the links. No high
findings; three medium and five low, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R23-1 | medium | "FP8 doubled the KV cache": each step sizes vLLM's budget from the memory free when it starts, and the FP8 run started with more free (6,642 MiB against 6,105): about 5,100 of its 17,504 extra tokens came from that bigger budget, not from FP8. Built from the two runs the lab quotes, the tile showed ×1.4. | The report shows the GiB FP8's weights gave back and the KV tokens that buys (12,374 at 112 KiB each, both measured), and a "Free at start" column. The text, the recall question and the roadmap compare GiB, not token counts. |
| R23-2 | medium | "Both sat about 2.5 ms above their floors, the same fixed cost per step" contradicted Lab 2, whose line gives about 1.25 ms fixed and reads at 395 GB/s. | The predictions and text use Lab 2's line: 10.0 ms for the BF16 1.7B and 8.0 for the 4-bit 4B. |
| R23-3 | medium | The summary sentence said the FP8 conversion "breaks the model" whatever was measured: wrong on an RTX 40 card. | It branches on the answers: fewer than half of BF16's right reads as broken, otherwise it gives both counts and the perplexity change. |
| R23-4 | low | The 8-user text left out prefill: each of the 4B's tokens was still faster (11.1 ms against 12.6), and its first token took 257 ms against 114. | Text and recall answer say so. |
| R23-5 | low | FP8's slowness (about 12 ms a real token, where Lab 2's line says 6.4) was put down to "fixed cost plus unpacking". | The text says the lab can't explain it. |
| R23-6 | low | The check step could still download 6.8 GB without asking. | It checks offline and names the Lab 2 step that downloads a missing model; link buttons open both models' pages. |
| R23-7 | low | Lab 2 said its 4-bit model ran "about 10 ms against 8.7"; its own run measured 8.9 ms, and the line gives 8.0. | Re-quoted. |
| R23-8 | low | A link with a parameter the lab doesn't have opened an escaped address (`%7B%7Bnope%7D%7D`), and the test's check for braces could never fail. | Such a link stays closed; the test checks the filled address and fails without the fix. |
| R23-9 | nit | "2.4 times the parameters" (2.3); 4.5 bits a weight with 0.75 GB; 2.81 and 3.43 GB (2.82, 3.44); "8 GB, more than your card holds"; Ada missing from the FP8 cards; perplexity "only for the same model"; units and signs in the report; five unused values; answers matched inside other words ("7" in "17"); a closed link's tooltip never showing; trap, kill and sleep explained as "the mock server" in every vLLM step; Lab 12 naming Lab 2's step 9 for steps 3 and 8. | Each fixed. Re-scored with whole-word matching, the saved runs keep their counts (19, 0 and 20). |

Round 24 checked the round-23 fixes. It rendered the report in four cases (as measured, with a working FP8, with no
FP8 run, and FP8 alone), ran the check step under the app's preamble with each model present and missing, and
confirmed the generators reproduce Labs 2 to 12 byte for byte. No medium or high findings; two lows and some nits,
all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R24-1 | low | The check step's `2>/dev/null` chip still said a download follows `\|\|`. | Its own text: hf's error is hidden, and the message after `\|\|` says what to do. |
| R24-2 | low | "The 4B ran 0.5 ms above the line, the 1.7B 0.2: the extra is unpacking" read a cause into a gap smaller than the run-to-run spread (the same BF16 step took 10.95 ms in one session, 10.16 in the next). | The text says both ran within half a millisecond of the line, less than that spread, and points to Lab 2's run (8.9 ms where the line said 8.0) for unpacking's cost. |
| R24-3 | nit | 9.95 ms rounded to 9.9 in Lab 12 and 10.0 in Lab 2; the summary sentence lost its full stop with no FP8 run; "room for 12,374 tokens" more precise than its inputs; the closed-link tooltip's reason; the R23-1 row overstating the budget's share; `--port` described as the mock server's and `-u` as AIPerf's `--url` everywhere (it's only ever docker's user or sort's unique); the check messages naming Lab 2's step 3 for any model; recall r1 assuming FP8 broke. | Each fixed. |

## Round 25: the whole repository

Five reviewers, each on a fresh clone, covered the app's code, Observe, the Calculator, Labs 1 to 6, and Labs 7 to 12 with the
docs, and reproduced each finding before reporting it. Three high and thirteen medium findings, all fixed, with most lows:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R25-C1 | high | The Calculator's mixture-of-experts ITL at peak read only the active parameters: 2.9 ms for the Qwen3 235B preset, where a full batch picks most of the 128 experts and reads about 220 GB a step. | `ModelSpec` has `experts` and `expertsPerToken`; at peak a step reads the shared weights plus the share of experts the batch picks, 1 − (1 − k/E)^batch. The decode step and the hand say so. Tested. |
| R25-A1 | high | Closing the app with two things running in Ubuntu (a server and the AIPerf dashboard, say) stopped only the first and froze the window about 5 s per item: the blocking stop waited on the UI thread for a gate whose release was queued on that same thread. A vLLM left behind keeps the GPU and port 8000. | One `wsl.exe` signals every process group at once (TERM, up to 4 s, then KILL), outside the gate; the short scripts' awaits no longer come back to the UI thread. A WSL test starts two runners and checks that neither survives. |
| R25-D1 | high | The quickstart and setup guide checked the GPU with `wsl -d Ubuntu-24.04 --exec nvidia-smi`, which fails ("execvpe(nvidia-smi) failed"). | `wsl -d Ubuntu-24.04 -- nvidia-smi`, checked on the RTX 3070, with a line on the difference. |
| R25-C2 | medium | The RTX 3070 preset claimed about 52,000 KV tokens; Lab 5's server had 2.7 GiB of cache, about 25,000. | Desktop cards (`"kind": "consumer"`) keep 3 GB per GPU for Windows and vLLM's working memory, and count PCs, not 8-GPU servers. |
| R25-D2 | medium | Four docs images (the app map, Start here's route and hero, the map) showed 9 labs; Setup's image had no mark for Your GPU. | Re-rendered. The app map and Setup shots are taller so the last lab and the GPU card fit, and Setup's runs its local checks first, so its rows and card are today's. |
| R25-D3 | medium | The quickstart left out Git and cloned `<this repository>`. | `winget install Git.Git`, and the real clone URL. |
| R25-D4 | medium | `run_app.py` applied its own test venv before a `--sub` for the same path, so the documented `--sub ~/.venvs/vllm=…` did nothing. | A `--sub` replaces the default for its path. |
| R25-L1 | medium | Lab 12's texts point at "native support for FP8", awq_marlin and Marlin lines, and Lab 11's at chunking-off's warning, but the console showed only three start-up lines. | Each step copies the lines its bubbles and texts name; checked against the measured server logs. |
| R25-A2 | medium | Without wsl.exe (WSL not installed), the gate check threw every second once Run was pressed, and Setup's check faulted silently. | A start that fails never counts as running; the console and Setup say how to install WSL. |
| R25-A3 | medium | With the distribution missing, every step showed an empty console: wsl.exe's own message (UTF-16, on stdout) was held back waiting for the marker, then dropped. | It reaches the console, and Setup reads it for its advice. |
| R25-A4 | medium | The one-server lock held inside a lab only: Lab 2's server, still running after you leave it, didn't stop Lab 3 starting a second one on port 8000. | A GPU step names the other lab's running step and asks to stop it there first. |
| R25-A5 | medium | Reset while editing saved the edit again; Run with the editor open ran the old command. | Reset leaves the editor without saving; Run saves an open edit first. Tested. |
| R25-O1 | medium | Observe's narration, Now: line and GPU hover always quoted Qwen3-0.6B's 1.2 GB, even serving Lab 2's 1.7B (3.4 GB, a 7.7 ms floor, not 2.7). | Live and replays size the model served, from content/models.json; for a model it doesn't list, no cue claims a floor. Tested. |
| R25-L2 | medium | Lab 2 put the whole eager gap down to CUDA graphs; `--enforce-eager` also turns off torch.compile (its log says so). | Step, prediction, tile and summary say both. |
| R25-L3 | medium | Lab 3's hit-rate hint (fits ÷ 16 × 91%, "a little lower") predicted about twice what both test runs measured, and recall r2 claimed a complete mechanism. | The hint gives the measured ratio; the explain and r2 call the estimate a ceiling, without claiming why. |
| R25-L4 | medium | Lab 1's venv step failed when run again ("A virtual environment already exists"). | `--allow-existing`, with its chip. |

Lows fixed: KV heads stored twice when TP is more than the KV heads; FP8 and FP4 rates for H100, H200, L40S and B200;
"0.03 PFLOP/s" below 1 PFLOP/s; plurals, separators and cents in the Calculator; "2.4 times" in the plans; the GiB note;
the doubled "(8 GB) (8 GB)"; Lab 12's shared texts that said its check step downloads; Lab 12's needs (Lab 2's download
steps); the 4B's prefill ratio (2.6, not 2.3); FP8 KV compared per GiB; Labs 10 to 12 listed with the GPU labs everywhere;
Lab 1's step numbers in the setup guide; the README's tests list; the content checker's docstring; CI's paths include the
solution file; the docs site recorded as live, and its `site_url`; a stopped run restored as stopped, not failed; a report
note with line breaks; negative and percentage predictions; the WSL message on hosted steps; folders with spaces; Stop no
longer waits behind Setup's checks; Lab 4's capture-size chip, its 10 ms and its tree-drafting line; Lab 3's pool help;
Lab 5's smoke watch and its sample sweep (now the test run's numbers); Lab 2's capacity tile says when TTFT is the tighter
limit; Lab 6's version line; Lab 1's RTT hint no longer names a country; the simulator's 15 ms sleeps on Windows; the
simulated GPU timer writing into Live; the 3070's prefill tooltip; the run profile's doc; Observe's request cue without a
fixed port; and the nits (line counts, "eight times over", the H100 sentence, Lab 7's parameter label, "5-minute").

Left as low: the console log is saved from the view, which keeps its last 4,000 lines; Observe's hub seal is checked
outside its lock (a microsecond window); idle pages keep their one-second timers.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are clean,
the scrub tests pass (11), and the tests pass: InferenceSizer 70, InferenceLabs 180 (3 skipped without WSL; the WSL stop
test passes with `TOKENPATH_WSL_TESTS=1`), Observatory 233 (2 skipped without a live server).

## Round 26: the round 25 fixes

Two reviewers, each on a fresh clone, checked round 25's fixes: one the code and tests, one the labs, content and docs.
One high in each, and eight mediums, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R26-C1 | high | On the RTX 3070 preset, recalling "Requests that fit" threw on its sixth piece: the desktop formula has a piece more (the desktop's share), and the recall card still had five group letters. | The card follows the workload (`Hand.RecallFor`). A new test recalls every formula, in order, for every preset. |
| R26-T1 | high | The round 25 log named the very word it said the repository never uses. | The sentence is gone. |
| R26-C2 | medium | Predictions with negative ranges or percentages: "-2 to 3" against -4 said "+100% outside", "0-5" against -1.5 said "-∞%", "-5 to -1" wasn't read as a range, "80-90" % against 95 said "+6%", and a negative single prediction flipped sign. | Ranges are read with a minus on either number; percentages are compared in points; other gaps are divided by the bound's size, or given in units when the bound is 0. Eight new cases in the test. |
| R26-C3 | medium | On a desktop card the Calculator's pictures still drew a 10% reserve (about 6 GB of KV room beside the formula's 3.0 GB) and 8-GPU servers, and the palm said "1 server". | The fit picture draws the desktop's share too; the servers picture draws one PC per copy; the palm says PCs. The servers step's analogy and its "different 8" distractor no longer assume 8 GPUs. |
| R26-T2 | medium | The re-rendered map stopped after the engine row. | The shot is taller; the image reaches "Beyond one GPU". |
| R26-T3 | medium | Start here's route image marked Lab 5 "Continue here" while the app's NEXT badge was on Lab 10. | Mark 2 is on Lab 10, labelled "Your next lab", and the caption says NEXT. |
| R26-T4 | medium | Lab 2's eager step said none of the kernels are fused; vLLM's own fused kernels still run. | It says torch.compile's fusions give way to vLLM's hand-written kernels. |
| R26-T5 | medium | Lab 2's eager step quoted "Enforce eager set…", a line its console never showed (the pattern was `enforce`, lower case). | The step copies `Enforce eager set`; checked against the recorded log. |
| R26-T6 | medium | The setup guide still cloned `<this repository>` and didn't mention Git. | The real URL, and Git in its list of needs. |
| R26-T7 | medium | The Start here tour said "nine labs". | Twelve. |

Lows fixed: the server steps that filter vLLM's log (Lab 2's 4-bit step, Labs 10 to 12) copied a stray "In v0.19, CUDA graph
memory profiling…" line (the pattern is now `GPU KV cache size`); Lab 12 copies "Available KV cache memory" and the "Selected MarlinFP8…" kernel line, and its FP8 checkpoint step
points at the FP8 warning; Lab 4's capture chip says the speculative servers round their sizes to multiples of 4; Lab 7's
port help and Lab 3's pool help; the RTT glossary entry no longer names a country; the quickstart describes Setup's fourth
mark; Observe's memory bar sizes the model served, with the unrounded weights (3.44 GB for the 1.7B); peaks with
thousands separators; a report cell with a lone carriage return; the period after the WSL install command; Lab 2's
throughput sentence; Setup's shot without the empty band.

Left as low: a run stopped by closing the app before its process group is known (its first fraction of a second) leaves
its Linux processes running; Setup's checks pass their failure text through static fields, so two at once could swap it;
a model quantized at load (Lab 12's FP8 step) is sized in Observe as BF16; the WSL stop test runs off the UI thread and the
Reset/Run test calls the commit itself, so neither drives the exact path; a missing distribution's message reaches the
console in plain ink; two docs callouts cover a line of text.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are clean,
the scrub tests pass (11), and the tests pass: InferenceSizer 71, InferenceLabs 188 (3 skipped without WSL), Observatory
233 (2 skipped without a live server).

## Round 27: the round 26 fixes

Two fresh reviewers checked round 26's fixes, code and content. No high; three mediums, all fixed, and every low but the
ones listed at the end:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R27-C1 | medium | Changing the Calculator's scenario in the middle of a recall (RTX 3070 to H100, with the desktop's share already placed) threw inside the preset box and left the old formula's pieces; one more pick then marked the step recalled. | A new scenario starts the recall again, and a placed piece the new formula doesn't have becomes an empty slot. Tested. |
| R27-C2 | medium | A prediction typed with full-width or Arabic-Indic digits ("３") threw: the pattern matched any Unicode digit, which the parser can't read. | Only ASCII digits are read, and parsing can't throw. Tested. |
| R27-T1 | medium | Lab 2's 4-bit step had a "Marlin kernels" bubble its grep could never feed. | The step copies vLLM's awq_marlin and Marlin kernel lines; checked against the recorded log. |

Lows fixed: predictions now read decimal commas ("3,5"), ".5", an en dash as a minus, two negative numbers ("-3 -5"), and
a unit between a range's numbers ("80%-90%", "2 ms - 4 ms"), with no "-0" and no double space; the fit picture keeps the
reserve visible and says how far the weights are over when they don't fit; the Servers step says PCs on a desktop card;
Lab 11's (and Lab 10's) start-up lines include "Available KV cache memory", which Lab 11's text quotes; Lab 12 copies the
FP8 kernel a newer card selects, and its FP8 checkpoint step says what each kind of card shows; Setup, the README, the
setup guide, the tour and the roadmap say Labs 2, 11 and 12 take the bandwidth; Lab 5's port bubble names Labs 10 to 12;
Lab 4's chip says multiples of 1 + the draft tokens; the README lists Git; `run_app.py` and the enforce-eager glossary
entry; Lab 2's throughput sentence counts per-request bookkeeping; the next lab's card has a fixed tour name, so the route
image marks it whichever lab it is, and its caption mentions CONTINUE HERE; Setup's first callout and the app map's third
no longer cover text.

Left as low: Lab 12's behaviour on RTX 40 and newer cards is read from vLLM's source, not run; "1e3" reads as 1; the
recall test checks each formula's piece count and own order, not every valid order; and round 26's lows.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are clean,
the scrub tests pass (11), and the tests pass: InferenceSizer 72, InferenceLabs 199 (3 skipped without WSL), Observatory
233 (2 skipped without a live server).

## Round 28: the round 27 fixes

One fresh reviewer checked round 27's fixes, code and content. No high; two mediums, both fixed, with the lows:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R28-1 | medium | The new range pattern let "to" count as a unit, so the minus after it became the separator: "3 to -5" read as 3 to 5, and "0 to -5" as 0 to 5 (a natural range for Lab 10's ITL change). | "to" separates only as a whole word and is never a unit; "into" is no separator. New cases in the test (round 29 made "-5 to-1" a real check). |
| R28-2 | medium | Changing the scenario once a recall's formula was placed, or once the step was done, reset the stage but not what it shows: the pieces stayed hidden, the estimate box or the inputs stayed visible, and nothing could be picked. Round 27's test covered only a recall still being built. | The recall recalculates after it restarts. The test now changes scenario at all three stages. |

Lows fixed: a number too long for a double reads as no number, not as infinity; "0,001" is a decimal, while "12,345" and
"1,000,000" still group thousands; the next lab's card and its wrapper frame the same box; the Servers step's unit check
reads right on data-center and desktop cards alike (its label, in round 29); Setup says "These labs measure the card", and its image is
re-rendered; round 27's line on the docs callouts now names the two it moved.

Left as low: on the app map, marks 1 and 2 sit over the cut-off ends of two sidebar subtitles; names with digits in a
prediction ("H100", "Qwen3-4B: 30") are read as numbers; "-2 –3" reads as -3 to -2; and the lows of rounds 26 and 27.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are clean,
the scrub tests pass (11), and the tests pass: InferenceSizer 72, InferenceLabs 206 (3 skipped without WSL), Observatory
233 (2 skipped without a live server).

## Round 29: the round 28 fixes

One fresh reviewer checked round 28's fixes. No high and no medium: both of round 28's mediums hold at every stage and
input it tried. The four lows it found are fixed too:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R29-1 | low | With a whole-word "to", a "to" touching the numbers ("2to4", "2 to4", "80%to90%") no longer made a range, so the prediction was graded on its first number. | Letters, not word boundaries, decide: "to" next to a digit separates, while "into", "onto", "tokens" and "tok/s" still don't. Tested. |
| R29-2 | low | Round 28's "-5 to-1" case passed on round 27's code too. | It now measures 0, which only the fixed reading puts outside the range. |
| R29-3 | low | The Servers step's label read "Servers (nodes)" on a desktop card, above a verdict that counts PCs. | A step can give a label per scenario: "PCs (one per copy)" on a desktop card. Tested on both kinds of card. |
| R29-4 | low | The thousands rule rescanned earlier groups at each comma: a pasted 80,000-character prediction took 3.3 s on the UI thread. | One linear pass over whole number tokens; a test reads 80,001 characters in under half a second. |

Left as low: the separator is case-sensitive ("3 To 5" isn't a range); ",5" reads 5 and "1.000,5" about 1; a "%"
prediction of "-0" shows "-0%"; 0.001 s shows as "0.00"; the Calculator's own estimate box still reads "0,250" as 250;
and the lows of rounds 26 to 28.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are clean,
the scrub tests pass (11), and the tests pass: InferenceSizer 73, InferenceLabs 212 (3 skipped without WSL), Observatory
233 (2 skipped without a live server).

## Round 30: labs that follow the model, shared lab results, the router, releases

Two fresh reviewers read the four new pieces: one Observe's two replicas behind a router, the other everything else
(Labs 3, 5, 10 and 11 following the model, Labs 3 and 5's shared results, the release zip and workflow). Two highs and
three mediums, all fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R30-1 | high | Lab 5 refused to share as soon as station 1 had run, the normal order: every measured step was checked against a server, and station 1's GPU reading comes before any. | A share block's `served` names the server each measured step must have run against; only those are checked. Lab 5 maps the sweep to vLLM. A test runs station 1 first and now gets the floor in the result. |
| R30-2 | high | With two replicas, the batching card and Assist's decode line said one step serves all the sequences; each replica steps on its own GPU. | The batching card shows with one replica only. Assist has two-replica lines: each replica's running count, its own step, and the longer queue's reason for waiting. Queue, batch and KV cards frame the whole engine with two replicas. |
| R30-3 | medium | The four older scenarios ran on two replicas when the page had two, and their texts then described what didn't happen. | A scenario that names no replicas runs one engine; the page's choice comes back after it. |
| R30-4 | medium | The docs quoted hit rates from a deterministic test harness (60 ms tool pause, fixed order, splits counted over three runs), not the app. | Measured in the app, five runs each: round-robin 62–67% prefix hits with 8 to 10 agents split per run, KV-aware 81–88% with 0 to 2. The docs quote these. |
| R30-5 | medium | The engine message said "run the Ready check (step 1)", a step neither lab has. | It names the lab's own check step by number and title. Tested. |

Lows fixed as well: Lab 3's cached numbers must come from the server with the cache on (a step re-run after the
cache-off server is refused, tested); Lab 3's prefix and new-token settings and Lab 5's goodput targets are read as
they were at the run; a second model's result the same day gets its own file (the model is in the name); the community
table rounds halves away from zero like the app and rejects impossible dates; Lab 10 and 11 texts that were true only
for the default model say so; the zip ships docs/ and CONTRIBUTING.md so the README's links work, copies only files git
tracks, and checks every README link; a suffixed tag makes a pre-release and a hand-started run never releases; the
README and setup guide mention SmartScreen; in an unzipped release the save message points at a pull request on GitHub;
CONTRIBUTING says a new shared lab needs its markers in community/README.md; the GPU memory bar fills from its own
replica's cache; the hover names a router only for the simulator's replicas; the prefix-off routing test now routes;
a fixture no longer depends on the machine's culture.

Left as low: KV-aware routing reads each replica's block table at once (Dynamo learns it from KV events); its load
guard isn't Dynamo's cost function; one frame can read the metrics twice; the router cards show again each round of
a scenario; an older app plays a two-replica file as one engine without saying so; an unknown routing name shows as
round-robin; branch wires graze the "replica N" headers; Lab 10 and 11's report texts name today's model, not the one
the runs used; Lab 5's floor uses the card picked by hand; a personal Hugging Face namespace is a valid model id.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are
clean, the community table check passes, the zip builds (79 MB) with every lab tool and README link inside, and the
tests pass: InferenceLabs 224 (3 skipped without WSL), Observatory 262 (2 skipped without python or a live server).

## Round 31: the round 30 fixes

One fresh reviewer checked round 30's fixes. No high; two mediums, both fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R31-1 | medium | Lab 5's knee read today's TTFT target while the target itself was now read at the sweep: change the target after the sweep and the report paired the sweep's 300 ms with a knee found at 500. | A sweep's limit and a log value's divisor are read as they were at the step's run. A test changes the target after the sweep: the knee and the target stay the sweep's. |
| R31-2 | medium | The server check looked only at which server step was ready last: start the server again with another model after the measurement, and the result named the new model and its KV cache beside the old numbers. | The server's latest run must be the one that answered; otherwise the report asks for the measurement again. Tested. |

Lows fixed as well: the two new narration values are registered (a test now keeps the documented names and the
registry equal, which also found `weights_gb` undocumented); Assist says "all N sequences on replica X" when the
other is idle, and its two-replica lines and the batching card's one-replica gate are tested; Lab 10's hint no
longer reads "The 1.7B (1.7B parameters)"; Lab 11 says a long context adds about the same milliseconds to the
smaller model's step, a bigger share of a shorter one; the packager explains when it isn't in a git clone and warns
when tracked files have uncommitted changes; the content checks verify every share block's step names; the table
script doesn't crash on a huge number; the KV-aware texts say "nearly every agent" stays on one replica.

Left as low: the app rounds a value to 3 decimals before saving (to even), so at a boundary the table can differ by
one in the last digit; and the lows of round 30.

Checks after the fixes: the content checks pass (including the new share-block check), the generators reproduce
every lab, chipcheck and guidecheck are clean, and the tests pass: InferenceLabs 225 (3 skipped without WSL),
Observatory 263 (2 skipped without python or a live server).

## Round 32: the round 31 fixes

One fresh reviewer checked round 31's fixes. No high; two mediums, both fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R32-1 | medium | A result could still mix runs: do Lab 3 with one model, switch models and run steps 2 to 4 again, and step 6 from the first model was shared under the second; Lab 5's floor could come from another model than the sweep. Settings had the same gap. | Every step a result reads, and every server it maps, must have run with the result's model and each shared setting its command uses; otherwise the report names the steps to run again ("steps 5 and 6 ran with the model …"). Tested for a model and for one setting. |
| R32-2 | medium | Round 31 read the knee's target at the sweep, but Lab 2's "ITL alone allows" tile, Lab 5's chart target line and the energy section's level still read today's targets, so a changed target made them disagree. | All of them read the targets as the sweep ran with them. |

Lows fixed as well: Lab 3's fit prediction reads its prefix at step 3's run, as the report does (a log measure's
divisor can name its step); a run is recorded with the parameters it started with, not those at its end (a box edited
during a long sweep no longer changes its record); the restart message lists every step to run again at once and
applies only to the server whose model and KV cache are read; the community table rejects a number past a double's
range instead of crashing; the packager checks src/ for uncommitted changes too (the app is built from them) and
shows git's own error; the narration file's floor_ms text matches the registry.

Left as low: the lows of rounds 30 and 31.

Checks after the fixes: the content checks pass, the generators reproduce every lab, chipcheck and guidecheck are
clean, and the tests pass: InferenceLabs 226 (3 skipped without WSL), Observatory 263 (2 skipped without python or a
live server).

## Round 33: the round 32 fixes

One fresh reviewer checked round 32's fixes. No high; one medium, fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R33-1 | medium | Pressing Observe's **Start vLLM** after Lab 5 runs Lab 5's own vLLM step, which blocked the shared result ("was started again after step 15 ran … run it again"), and "it" read as the server, so restarting it again didn't help. | A restart with the same values for every parameter the server's command uses was accepted; one with other settings named the steps to run. Round 34 replaced this: a later start's KV cache isn't the same (each start sizes it from the memory free then), so the result now reads the start that answered. |

Lows fixed as well: the mixed-runs message says where each expected value comes from ("not 4 (as step 3 ran)"); it reads a step's edited command, not the lab's original; a hosted run's recorded model
comes from the parameters it started with; the community table rejects an out-of-range number anywhere in a result
file (round 32 covered only the lab fields); the packager's note says untracked files outside src/ stay out of the zip.

Left as low: Lab 3's fit prediction on the Run tab refreshes when step 2 runs, not when step 3 runs again (the report
is right); the vLLM version is read from the check step's latest run, not tied to the server's; and the lows of rounds
30 and 31.

Checks after the fixes: the content checks pass, the community table check passes, and the tests pass: InferenceLabs
226 (3 skipped without WSL); Observe's code didn't change.

## Round 34: the round 33 fixes

One fresh reviewer checked round 33's fixes. No high; one medium, fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R34-1 | medium | Round 33 accepted a server restarted with the same settings, but the result read the KV cache from that restart, and Labs 3 and 5 size it from the memory free at each start: a start that never answered the measurements gave the shared KV cache and Lab 3's prefixes that fit. | A shared result reads the server's model and its log from the start that answered the measurements (pinned while the result is built), so later starts, with any settings, change nothing in it; round 33's restart rule is gone. Steps answered by two different starts are named to run again after one. Tested: later starts with other KV sizes and another model leave the result on the answering start's 20,000 tokens. |

Lows fixed as well: round 33's log entry no longer says a restart's KV cache is the same; the mixed-runs message names
the first step's reason and then the others by number ("step 5 … ; step 6 differs in it or another setting: run steps
5 and 6 again"); the table script reports a JSON integer of more than 4,300 digits instead of a traceback, and calls
NaN and infinity "not a finite number".

Left as low: the lows of rounds 30 to 33. (Round 34 left the report's tiles and sentences on the latest server start;
round 35 fixed those, and round 36 the predictions table.)

Checks after the fixes: the content checks pass, the community table check passes, and the tests pass: InferenceLabs
227 (3 skipped without WSL); Observe's code didn't change.

## Round 35: the round 34 fixes

One fresh reviewer checked round 34's fixes. No high; one medium (borderline), fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R35-1 | medium | Lab 3's summary above the shared JSON and its "say it" paragraph were filled after the pin was released, so after a later start of step 2 they quoted that start's "about 5.3 prefixes fit" beside the JSON's 5.0. | The answering starts are pinned while the lab's sections are built, so the tiles, the sentences and the JSON read the same start (the predictions table, built after them, still didn't: round 36). Every server a share block maps is pinned to the start that answered its steps, not only the one that names the model. Tested for Lab 3's summary; the Lab 5 assertion added then checked only the JSON, which round 34 already covered. |

Lows fixed as well: "(as step 2 ran for steps 3 and 4)" names the steps a pinned server's value comes from; the
different-starts message no longer blames free memory alone (each start has its own model, settings and KV cache);
restarting Lab 3's cache-off server with another model after step 6 no longer refuses a valid result; comments that
said "latest run" mention the pin; the table script catches deeply nested JSON while reading it (a file nested 1,000
to 3,000 levels deep still crashed its number walk until round 36), and its number test says it rejects NaN and
infinity; a test checks nothing stays pinned after a build.

Left as low: the lows of rounds 30 to 33.

Checks after the fixes: the content checks pass, and the tests pass: InferenceLabs 227 (3 skipped without WSL);
Observe's code didn't change.

## Round 36: the round 35 fixes

One fresh reviewer checked round 35's fixes. No high; one medium (borderline), fixed:

| # | Severity | Found | Fixed |
|---|---|---|---|
| R36-1 | medium | The predictions table is built after the lab's sections, once the pin was released, so after a later server start it showed that start's KV cache: Lab 5's "KV cache (tokens)" row said 30,000 beside the tile's and the JSON's 24,928, and Lab 3's fit row 4.75 beside 5.0, under a header saying the report reads the answering start. | The pin now covers the whole report build, the predictions table included. Tested: after a later vLLM start, Lab 5's report shows 24,928 and nowhere 30,000, and Lab 3's shows neither 4.8 nor 4.75; with the pinning turned off (it also finds steps answered by different starts), four result tests fail. |

Lows fixed as well: the header's note is shown only while a server is pinned, and reads "for a server the measurements
ran against: the start that answered them, even if it was started again since"; "(as step 2 ran for …)" names only
the steps that start answered; the table script walks a result without recursion, so a deeply nested file is reported
instead of crashing; round 35's entry no longer overstates what it fixed and tested.

Left as low: the lows of rounds 30 to 33.

Checks after the fixes: the content checks pass, the community table check passes, and the tests pass: InferenceLabs
227 (3 skipped without WSL); Observe's code didn't change.

## Round 37: the server pin, end to end

One fresh reviewer read the whole feature (rounds 34 to 36) end to end instead of only the last fix: every place
Labs 3 and 5's report reads a server, report.md, the predictions table, the header, the explain-it-back panel,
re-entrant refreshes, exceptions and early returns, and labs without a share block. **No high or medium issue.** Lows
fixed:

- A mixed-runs message whose advice would repeat itself, because the box had moved on from the value the measurements
  used, now says to set it back: "set "Users at once" back to 4 and run it again". Tested.
- The header's note appears only while the share block's own server is pinned, not when only another one is.
- The table script calls a too-deeply nested file "nested too deeply to read" rather than "not valid JSON", and a
  redundant NaN test is gone.
- Lab 3's test also checks the KV tile shows no 19,000; comments and an unused return value tidied; an empty step list
  can't throw.
- Round 35's and 36's log entries corrected where they overstated.

Left as low: the Run tab's prediction cards read a server's latest start while the report reads the answering one,
so after a later start they can differ (the report's header says which it uses); a measured run is attributed to the
last server started before it, as there are no stop times; steps answered by two starts of one server are refused
even when only one of them depends on the KV cache; the lows of rounds 30 to 33.

Checks after the fixes: the content checks pass, the guide check passes, the community table check passes, and the
tests pass: InferenceLabs 227 (3 skipped without WSL); Observe's code didn't change since round 32 (263 passed).

## Round 38: CI upkeep, server stops, native Linux

One fresh reviewer read the three items after the v0.1.0 merge: the workflows on Node 24 actions, servers recording
their stop (and the Run tab's note on which start the report reads), and native Linux (the `ShellHost`, the Linux
download, `start-labs.sh`, the lab commands that test where they run, and the docs). **No high issue; five medium,
all fixed:**

- A server recorded without a stop (every record from before stops were recorded, or from an app that was killed)
  counted as running forever, so an old notebook could still credit a measurement to a long-gone start. Such a record
  now ends, at the latest, when the next of the lab's servers starts: they share the GPU and the port. Tested, and the
  test fails without the fix.
- The Linux download's launcher kept the app tied to its terminal: Ctrl-C or closing the terminal killed it without
  stopping the lab servers, which run in sessions of their own. Both launchers now open the app in a session of its own
  and log start-up failures to `runs/tokenpath.log`, and on Linux the app closes the normal way on SIGTERM, SIGINT or
  SIGHUP. Checked in WSL: SIGTERM closes it with exit code 0 in about half a second. (Round 39 found that a second
  signal right after the first still ended it at once, and fixed that.)
- On Linux, `~/.inferencelabs.env` overrode the keys in the app's environment, the opposite of what the keys dialog
  says. The Linux runner now passes the environment's keys under the same private names as on Windows, so they win on
  both; the key's source reads "environment" or "~/.inferencelabs.env" on Linux.
- Setup's key checks never read `~/.inferencelabs.env`, though the runs do, so a key saved only with **Set keys…**
  showed as not set. Both of Setup's scripts now read it the way a run does, the environment's keys over it.
- A new test failed in any terminal that has WSLENV set. It now checks that the Linux runner leaves WSLENV as it was.

Lows fixed: the remaining WSL, Ubuntu and Windows wording on Linux (the keys panel and hosted-step gate, the console,
the "setup" pill, the preamble's note, the dashboard's status, Observe's server rows and endpoint tooltip, Lab 2's
memory tile, the guide's needs); Lab 5's check now fails on WSL 1 instead of passing with an error bubble; Lab 12's
cleanup shows its free-space bubble on Linux; Lab 5's disk check on Linux asks Docker for its root folder; the
commands that pick C: test `/proc/version` as well as `/mnt/c`; the host tests no longer assume Windows (rounds 39 and 40 fixed two more tests that did); the README's Linux
steps say to change into the unpacked folder; the setup guide mentions the `docker` group. On Linux the check of what a
new terminal sees now starts from a fresh login, not from the app's own environment.

Left as low: the demo agent's system prompt describes the machine the labs were written on (its length matters to
Observe's prefix-cache numbers); Lab 5's stations still tell the WSL story on Linux (roadmap item 11); `start-labs.sh`
can miss an open window when the repo's path holds regex characters; Lab 5's vLLM step reads one GPU's line from
nvidia-smi (older than this round).

Checks after the fixes: the content checks pass; the tests pass: InferenceLabs 237 (3 skipped without WSL), Observe
263, the Calculator 73. The Linux build ran in WSL: Setup's checks, Lab 5's disk step, both branches of each changed
command, the window under WSLg, and the launcher.

## Round 39: the round 38 fixes

One fresh reviewer read round 38's fixes and how they meet the rest of the code, on both hosts. **No high issue; four
medium, all fixed:**

- Two signals close together (a terminal closing sends SIGHUP twice; a logout sends SIGTERM, then SIGHUP) ended the app
  before its close stopped the lab servers. Signals within 5 s of the first now wait for that close; one sent again
  later ends the app at once, and so does a close still unfinished after 20 s. Checked in WSL: SIGTERM followed at once
  by SIGHUP closes it with exit code 0.
- Lab 5's disk check on Linux stopped with no output when Docker couldn't answer (not installed, not running, or you
  not in the `docker` group), before its fallback to the root disk. It now carries on. Checked with a failing `docker`.
  (Round 40 found it stopped three lines later, at `docker system df`, and fixed that.)
- Lab 9 couldn't work on Linux: nothing installed kubectl, which Docker Desktop brings on Windows. Its first step now
  installs kubectl v1.37.0 (kind v0.33.0's default node is v1.37.0) when none is found, checked against its published
  SHA-256; the guide's need and the Linux notes say so. The download itself wasn't run here, where kubectl exists.
- One host test still assumed Windows paths; it's guarded now, and round 38's entry is corrected where it overstated.

Lows fixed: the Linux launchers start the app with `setsid -f` instead of `&`, so it doesn't inherit ignored SIGINT and
SIGQUIT (in WSL its ignored set is SIGPIPE alone), resolve their folder through symlinks and with CDPATH set, append
to the log, and the release launcher says when the app is already open; on Linux the `~/.bashrc` block reads
`~/.inferencelabs.env` for a key the environment lacks, so the terminal-keys advice works; the check of what a new
terminal sees keeps the session's environment and drops only the keys; a stale comment; a test that now really checks
the key's private name, with a stand-in key.

Left as low: keys set only by the system (`/etc/environment`, `environment.d`) can show as missing in the new-terminal
check on Linux; Setup's checks run a non-login shell while runs run a login one, as before, so a key exported only in
`~/.profile` reaches the runs but not Setup when the app wasn't started from a login session.

Checks after the fixes: the content checks pass; the tests pass: InferenceLabs 237 (3 skipped without WSL); Observe's
and the Calculator's code didn't change in this round (263 and 73 passed in round 38). In WSL: a signal burst, the
launcher through a symlink with CDPATH set, its single-instance check, and the disk step with Docker failing.

## Round 40: the round 39 fixes

One fresh reviewer read round 39's fixes on both hosts. **No high or medium issue.** Five lows and one doubt, all
fixed:

- Lab 9 on Windows with Docker Desktop stopped (the doubt): its kubectl disappears with it, so the step would have
  downloaded one into `~/.local/bin` that then shadowed Docker Desktop's. The download now runs on native Linux only;
  in WSL the "No kubectl" bubble says to start Docker Desktop. The download goes into a private temporary folder,
  removed afterwards, instead of a fixed `/tmp/kubectl` (round 41 found it stayed when `install` failed, and fixed that).
- Lab 5's disk check, with Docker not answering on Linux, called the root disk "Docker's disk" and then stopped at
  `docker system df`. It names the root disk, says Docker didn't answer, and runs to the end.
- In the Linux `~/.bashrc` block, `~/.inferencelabs.env` won over a key the environment held under an alias name
  (`HUGGING_FACE_HUB_TOKEN`, `NGC_API_KEY`), unlike the app's runs. The alias lines now come first.
- The launchers' "already open" check read the folder's name as a regular expression and matched other users' copies.
  It escapes the name and looks at your own processes only.
- A dashboard test still assumed Windows paths; it now uses paths native to the system that runs it.

Checks after the fixes: the content checks pass, and Labs 5 and 9 have an explanation for every chip; the tests pass:
InferenceLabs 238 (4 skipped without WSL), including a new test of the `~/.bashrc` block's order and, with
`TOKENPATH_WSL_TESTS=1`, one that runs it in WSL's bash with stand-in keys. In WSL, with the real commands from
the generated labs and stand-in `docker`, `curl` and `grep`: the disk step with Docker not answering; kubectl with a
good checksum (installed, `kubectl: OK`), a wrong one (not installed, the step goes on to its bubble) and in WSL (no
download); its temporary folder is removed each time. The "already open" check, with stand-in programs in folders
named `copy (1)`, `c++ [x]` and `a.b`: found while running, not before, and `a.b` doesn't match `axb`. With the
real Linux build and the new release launcher: a second launch says the window is already open, and SIGTERM closes it.

Seen once, not explained: in one of five launches in WSL the app exited within 7 s without a window, a message in
`runs/tokenpath.log` or any file written; the four launches around it, including one right after closing, stayed up.

## Round 41: the round 40 fixes

One fresh reviewer read round 40's fixes on both hosts. **No high or medium issue**, the second round in a row; on
Windows, the `~/.bashrc` block is byte for byte what it was. Seven lows, all fixed:

- Lab 9's tools step downloads kind, Helm and kubectl into one private temporary folder that a trap removes when the
  step ends, however it ends. Before, kubectl's folder stayed when `install` failed, and kind and Helm used fixed
  names in `/tmp`, which another user's earlier run on a shared machine makes unwritable. With Docker Engine inside WSL
  instead of Docker Desktop, the "No kubectl" bubble says to install kubectl yourself.
- Lab 5's free-space bubble reads "The root disk: 924 GB free", not "924 GB free on The root disk", and its
  explanation says only Windows' virtual disk doesn't shrink by itself.
- The `~/.bashrc` test's check that the WSL block doesn't read the key file could never fail; it now looks for the
  line itself, and fails when that line comes back (checked by putting it back). It also checks the NVIDIA alias's
  place. The WSL-gated test uses the app's WSL distro, or this machine's bash off Windows.
- Round 39's correction said "two lines later"; it's three.

Checks after the fixes: the content checks pass, with an explanation for every chip in Labs 5 and 9; the tests pass:
InferenceLabs 238 (4 skipped without WSL), and the host tests with `TOKENPATH_WSL_TESTS=1`. In WSL, Lab 9's real
tools step with stand-in `curl` and `grep` serving small stand-in programs: on native Linux all three are checked
(`OK`) and installed; with `~/.local/bin` not writable it stops at `install`; with wrong checksums nothing is
installed and the step stops at `kind version`; in WSL kubectl isn't downloaded and the step stops at its bubble. No
temporary folder is left in any of the four.

## Round 42: progress export and import, the chat path, the preemption story

Two fresh reviewers: one on progress export and import (roadmap item 12), one on Observe's chat path and the
preemption story. **Four high issues and five medium**, all fixed. The code fixes have tests; the checks at the end
say which were also seen to fail without their fix.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R42-1 | high | An import that failed part-way (a notebook held open by an editor or a sync tool, which Windows won't move) left `runs/` half replaced, and open pages later wrote their old notebooks back over it. | The import saves what it will replace, moves those files aside, and only then moves the new ones in. Any failure puts everything back. Test: a notebook held open stops the import, and every file is as it was. |
| R42-2 | high | A page opened while an import ran kept reading the old files and writing to a notebook the import then retired. Its steps were orphaned, and nothing stopped them when the window closed. | No page opens until the import ends; the sidebar is disabled, and closing the window waits for the end. A page on screen that the import dropped opens again from the new files. Dropped lab pages stop their timer and their app events. Test: Navigate does nothing during an import. |
| R42-3 | high | The docs said the real run preempted 8 times; it was 7. The test read its starting count from a poll taken before the warm-up's own preemption, so it could also pass when only the warm-up had preempted. | Re-recorded: the test waits for a poll after the warm-up, and counts from a poll taken once the long answers run. The new recording has 6 preemptions, all in the run, and the docs say 6. |
| R42-4 | high | The story's first card said the long answers had run for 0.3 s before the agents; the recording showed nothing running until the agents started. The other client's first requests were slow to start, and the test waited a fixed 0.3 s. | The test starts the agents only once the server's metrics show the 4 long answers running (4 running, KV cache 24% at the first card). The card says what the meter shows. |
| R42-5 | medium | The narrator fix in a87a84f stopped counting preemptions before a run started. With AIPerf alone on Live, or only the simulator's other client, the preemption card and Assist's line never showed. | Reverted. Preemptions count from narration on until a run starts, then from each run's start. With the new recording nothing is preempted before the run, so the story's cards are in order. A test covers both cases. |
| R42-6 | medium | The story, the scenario and the roadmap said vLLM admits a request only when its whole prompt fits. vLLM 0.19.1's scheduler caps a new request at the step's token budget and allocates blocks for that chunk only, so later chunks can preempt too. | The text says vLLM starts a request when free blocks can hold the prompt tokens it computes in that step, and that running requests grow by chunks and by answer tokens. The roadmap notes that the simulator gives a whole prompt's blocks at once. |
| R42-7 | medium | A damaged entry passed the preview, then stopped the import with the generic "Something went wrong". A file dated before 1980 stopped both the export and the import's backup. | A damaged entry is refused with "This progress file is damaged…", before anything changes. Dates outside a zip's range (1980–2107) become the nearest one it can hold. |
| R42-8 | medium | The preview said "The file's notebook replaces this one; its runs are added", which reads like a merge, and gave no warning when the file had less progress than the machine. | It says the lab takes the file's notebook and runs, and that the runs here stay on disk but leave its record. It warns when the file has less of a lab done. |
| R42-9 | medium | The backup couldn't undo an import: importing it left what the import had added. Each import also wrote a full copy of `runs/` to a disk that is short of space. | A backup holds only what the import replaces, with a list of what it adds. Importing it, or **Undo…** after the import, restores what was there, and its own backup redoes the import. Test: import, undo and redo give back exactly each state. |

Lows fixed:
- Keys:
  - The export checks again as it writes, so a key a running step writes after the first check is still caught.
  - It checks file names.
  - It finds `hf_` tokens right after a letter, as in a URL's `token%3D`.
  - It also looks for the values of key variables set for your Windows account after Tokenpath started.
- Other progress-file fixes:
  - The export tooltip and docs say the runs' console and server logs travel; they can show paths and a user name.
  - The preview refuses names Windows keeps for devices (`NUL`, `COM1.txt`), and names that differ only in case, as the import does.
  - Observe's recording count leaves out `.story.json` files.
  - A notebook over 16 MB is refused, and so is an import the disk can't hold.
  - The card notes commands edited by hand, which run when you press **Run**.
- Observe:
  - The chat path's fit, 3.2 ms + 1.37 µs per token, came from the difference of the medians, while the docs quoted the median of the paired differences, so it didn't reproduce the 11.7 ms beside it. The refit to the quoted medians, 2.9 ms + 1.58 µs, is within 5% of each.
  - The last card says the simulator runs "similar" traffic: the recorded client sent token ids, the simulator's sends chat.
  - The recording test's four client tasks share `Random.Shared` instead of one `Random`.

Lows left as they are:
- Key formats the export doesn't check:
  - A key in a gzip file, or in UTF-16 text without a byte-order mark.
  - Keys saved by the Keys dialog in `~/.inferencelabs.env`, which the app doesn't read.
  - No lab writes any of these; the `nvapi-` and `hf_` shapes are what protect.
- Names that Linux allows and Windows refuses:
  - A Linux file name with `:`, or one ending in a dot or space, makes an import refuse the whole file.
  - A backslash in a Linux file name becomes a folder.
  - No lab writes such names.
- An entry that claims to be smaller than it is gets cut to its claimed size by .NET rather than refused. The 4 GB cap still holds.

Checks after the fixes:
- Tests: InferenceLabs 267 (4 skipped without WSL), Observatory 271 (3 skipped without a server), InferenceSizer 73.
- The content checks pass.
- Each new test fails when its fix is taken out: put-back, the page lock, the write-time key check and undo's removals.
- The story was re-recorded on the 3070 with the server's cache at 375 blocks. Its replay shows the five cards in order, ending with "preempted 6 times".

## Round 43: the round 42 fixes

Two fresh reviewers read 776c277, one on import and undo and one on Observe. **No high issue. Eight medium**, all
fixed. Each fix has a test, and each of those tests fails when its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R43-1 | medium | Any zip whose manifest said `"kind": "backup"` was taken for one of your own backups. A shared file could look like a restore, skip the edited-commands warning, and delete the files its list named (inside the lab, Calculator and Observe folders only). | A backup is restored only from this machine's `runs/backups/`; from anywhere else the preview and the import refuse it, and nothing changes. The edited-commands line shows for backups too. |
| R43-2 | medium | A key in a file's name was shown whole in the export's refusal. | The name is shown with the key cut to its first characters (`nvapi-…`). |
| R43-3 | medium | An import cut off mid-way (the app killed, the machine stopped) went unnoticed. The next import deleted what the first had set aside, and its Undo… restored the half-imported state. | Before moving any file, the import writes a mark naming its backup. At the next start, a stage with a mark is undone from that backup, and Start here says so. A stage without one had moved nothing and is removed. |
| R43-4 | medium | Importing the same file twice wrote a backup of the file's own contents, so Undo… restored them and changed nothing. The real backup was no longer offered. | Files already here, byte for byte, are left out. A file that changes nothing says "Nothing changed", writes no backup, and keeps the previous Undo…. Backups get smaller too. |
| R43-5 | medium | After a restore, Undo… opened a card saying "as it was before that import", though restoring that backup redoes the import. | A backup records what it was made before. The card reads "Redo the import…", "as it was after that import", with a **Redo** button. |
| R43-6 | medium | Cancel on the Undo… card removed the Undo… button, because the button lived in the note line Cancel clears. | The button shows on its own when there's no note. |
| R43-7 | medium | Turning on Assist didn't reset the narrator, as the Narrate switch does. With Observe's page open, Assist turned on after a run fired that run's start and end cards together, and the end card said "preempted 0 times". | Assist resets the narrators when it turns narration on. |
| R43-8 | medium | Narration turned on mid-run counted the run's preemptions from that moment (3 of 6 in the reviewer's test). | The hub keeps the counter at each run's start, and narration turned on mid-run counts from it. |

Lows fixed:
- The export checks each piece of a file before writing it, so a refused export leaves no readable copy of the key.
- Backups are compressed fast, not small: an import waits for its backup.
- Dropped lab pages also detach their guide card, Lab 1's readiness card and the keys step.
- The duplicate-name check uses the same comparison as the rest of the import, so it is case-sensitive on Linux.
- Putting files back after a failure catches every error, not only I/O errors.
- Closing the window during an import shows "Tokenpath closes when the import ends."
- Narration counts preemptions from a new source's first poll, not against the old source's counter. A counter that
  goes down (a restarted server) counts from zero.
- The preemption card said a chunked prefill needs one block per chunk; it is a block per 16 tokens, 32 for 512.
- The chat-path fit was 5.1% off at 206 tokens. 2.95 ms + 1.55 µs per token is within 4% at all five lengths.
- The simulator numbers in the roadmap were measured again: over 12 runs, 2 to 6 preemptions (4 at the median),
  queues of 16–19 and 6.8–7.1 s. The roadmap also notes a third difference from the recording: the simulator starts
  the other client and the agents together.
- The `preemptions` variable's description says what it counts before any run.

Low left as it is:
- If the app is killed in the moment after its last file moves and before it deletes its mark, the next start undoes a
  complete import. Start here says so, and importing the file again brings it back.

Checks after the fixes:
- Tests: InferenceLabs 270 (4 skipped without WSL), Observatory 273 (3 skipped without a server), InferenceSizer 73.
- The content checks pass.
- Taking out each fix fails its test: the backup-place check, skipping identical files, the recovery, the masked name,
  checking before writing, the redo wording, the Undo… button after Cancel, Assist's reset, the run-start count and
  both counter re-bases.

## Round 44: the round 43 fixes

Two fresh reviewers read 65598c9. **Two high issues and five medium**, all from round 43's recovery and Assist fixes,
all fixed. Each fix has a test, and each of those tests fails when its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R44-1 | high | Undo failed after an import that only added files, the usual case on a new machine: "Could not find a part of the path …\.import-…\import.json". The stage folder was made only by unpacking a file, and that backup holds none. Its Undo… button then disappeared. | The import makes and locks its stage folder before anything else. Test: on an empty `runs/`, import, undo (everything it added is gone, with its folders) and redo. |
| R44-2 | high | A recovery that failed left its mark in place, so a later start could apply the old backup over work done since. The same happened to an import that stopped and couldn't put everything back. | Recovery is tried once. On failure the stage's mark is renamed and the stage moves to `runs/backups/stopped-import-…`, where nothing applies it. An import that stops part-way does the same at once. Test: a failed recovery says where the files went, and a later start leaves "my work since" alone. |
| R44-3 | medium | Killing the app during a recovery could leave the half-imported state, with a message saying it had been undone. The recovery wrote a mark of its own, and the two marked stages could be processed in either order. | A recovery writes no backup and no mark. The import's own mark stays until the recovery has finished, so a recovery cut off is done again. An unmarked stage holding set-aside files is kept in `runs/backups/`, not deleted. Tests cover both stages, and check that no recovery backup is written. |
| R44-4 | medium | Following the failure message ("Import progress… with that file puts it back") said "Nothing changed". The import ran the recovery first and dropped its result. | Imports no longer run the recovery; only start-up does. |
| R44-5 | medium | When the backup a mark named was missing or damaged, the message still pointed to it and repeated at every start. Recovery also stopped at the first stage that failed. | The message points only to what exists: the backup if it's there, and the folder holding what was set aside. Every stage is handled. |
| R44-6 | medium | A second Tokenpath window's recovery could delete or apply the first window's import while it ran. | An import holds a lock in its stage. Recovery leaves locked stages alone, and an import refuses while another window's import runs. Test: a held stage is left as it is and a second import is refused; once it's let go, it's recovered. |
| R44-7 | medium | Picking a scenario turned narration on without resetting it, as Assist had done before R43-7. The cards of a run that was already over showed after the scenario's card. | Scenarios turn narration on the same way Assist does. Test: after a run with narration off, the scenario's card shows, then nothing from the old run. |

Lows fixed:
- **Keys:** every import and export message masks what looks like a key, including paths in errors from the system.
  A Hugging Face token shows as `hf_…` with none of its characters.
- **Locked files:**
  - A file another program holds is opened before the backup is written. The message names it and says what to close.
  - A file that can't be read to compare counts as changed.
- **Backups:** each backup is flushed to disk before an import's mark names it.
- **Wording:** the recovery message says "an import or restore".
- **Narration turned on mid-run:**
  - A card on the preemption count no longer fires for preemptions that already happened. It stays quiet for the
    rest of that run. A card on what is true now, such as a queue, still shows.
  - A failed poll just before a run no longer loses the count the run starts from.
- **Roadmap:**
  - The simulator's preemptions vary more than it said: 2 to 8 over two sets of 12 runs, median 3 or 4.
  - The long answers' head start was about 40 tokens, some 0.2 s of decoding, not 0.4 s.

Lows left as they are:
- `runs/backups/` is compared by its full path, so a real backup reached through a junction, a link or `subst` is
  refused. That fails safe: the app's own Undo… and recovery use the plain path.
- Start-up recovery runs before the window shows, with nothing on screen while it works. A recovery killed in turn is
  done again at the next start.
- Killing the app in the moment after an import's last move and before it deletes its mark: unchanged from round 43.

Checks after the fixes:
- Tests: InferenceLabs 275 (4 skipped without WSL), Observatory 275 (3 skipped without a server), InferenceSizer 73.
- The content checks pass.
- Taking out each fix fails its test. Checked for:
  - making the stage first;
  - recovery's own backup;
  - moving a failed recovery away, and not retrying it;
  - the live-stage check, and the second-import refusal;
  - masking;
  - naming a locked file;
  - the scenario's reset;
  - the quiet preemption card, and the count kept across a failed poll.

## Round 45: the whole import design, and narration

Two fresh reviewers: one read the whole import, undo and recovery design, not only the last diff; one read narration.
**One high issue and four medium**, all fixed. Each fix has a test, and each of those tests fails when its fix is
taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R45-1 | high | Suppose a sync tool grabbed a file the import had just set aside. The import then failed, and couldn't put that file back or move its stage out of the way (Windows refuses to move a folder holding an open file). The stage stayed in `runs/` with its live mark, so the next start silently applied the backup over work done since, with no copy kept. | An import that stops retires its mark before anything else, so no start applies it. Every recovery also backs up what it replaces (`before-recovery-…`). Test (Windows): the sync tool is simulated; "my work since" survives the next start, and the stage moves to `runs/backups/`. |
| R45-2 | medium | After Undo then Redo, the Undo… card said "Redo" but would undo the import. Every restore's backup was labelled as made before a restore. | A redo's backup is `before-redo-…` and restoring it undoes the import again; the card says so. The redo card's title reads "Redo the import (…)?". Test: import, undo, redo, undo, with each backup's label checked. |
| R45-3 | medium | After a failed poll, with narration already on, a new run's starting count was lost. The end card could say "preempted 0 times". Round 44 had fixed this only for narration turned on mid-run. | A new run counts from the hub's reading when it started. |
| R45-4 | medium | Round 44's "stays quiet for the rest of this run" broke after one failed poll: the card then fired for preemptions that had already happened. | When narration comes on, it notes the server's counter. Cards that read `preemptions` wait until it goes up; a failed poll in between changes nothing. This covers combined conditions too. |
| R45-5 | medium | Narration turned on after story 3's first preemption never showed the story's preemption card, though five more preemptions followed. | The first new preemption fires the card, with the run's total. Test: that replay shows the card, and the end card says "preempted 6 times". |

Lows fixed:
- A zip whose list of files is damaged says "This progress file is damaged" instead of a system message. The preview
  and the import both say it.
- The mark is written through a temporary file and flushed to disk before any file moves. A mark that can't be read
  points to the newest backup.
- Undo… stays after a failure that put everything back, and after an export.
- `Reset` no longer reads the hub twice, which could lose an event that came between the two readings.

Lows left as they are:
- Two windows passing the live-stage check at the same instant: their backups' temporary files collide and one import
  fails; nothing is lost.
- The instant between creating a stage and locking it, and between retiring a mark and moving the stage.

Checks after the fixes:
- Tests: InferenceLabs 279 (4 skipped without WSL), Observatory 277 (3 skipped without a server), InferenceSizer 73.
- The content checks pass.
- Taking out each fix fails its test. Checked for:
  - retiring the stopped import's mark;
  - the redo label;
  - the damaged-list message;
  - the newest-backup pointer;
  - the narration gate, both closed and never opening;
  - a run's start count after a failed poll.
- One full Observatory run failed one test, right after the InferenceLabs suite had run. That test wasn't identified.
  The nine runs after it passed. The Assist test's wait for the next run's card was lengthened in case it was that one.

## Round 46: the import design and narration again

Two fresh reviewers, on the same two areas. They found **no high issue and three medium**, all fixed. Each fix has a
test, and each of those tests fails when its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R46-1 | medium | A notebook damaged on this machine (a power cut mid-save) went into the backup as it was, and the backup was then checked as strictly as a progress file from elsewhere. Undo… and start-up recovery both refused it, so nothing could be put back without copying files by hand. | A backup puts this machine's files back byte for byte; a notebook it can't read is left out of the preview only. A progress file from elsewhere must still be readable. Tests: undo, and a recovery, with a damaged notebook. |
| R46-2 | medium | Restoring the `before-recovery` backup that a recovery points to made a backup labelled as a restore's. **Undo…** then offered "Redo the import", but would undo it. The note after it said "removed 1 file the import had added", though the file was the learner's own Lab 1 notebook that the recovery had put back. | A recovery's backup restored is a redo, and its backup undoes the import again. The note names what added the files it removed: the import, the restore or the recovery. Test: recovery, redo, undo, with each state checked. |
| R46-3 | medium | After a failed poll, Assist's line said "Preemption: the KV cache ran out of blocks…" when none had happened: it read the missing number as 0, so the next reading looked like a new preemption. This predates round 45, which fixed the same path for the cards only. | Assist counts only readings. Test: a failed poll, then the same count, gives no preemption line; a higher one does. |

Lows fixed:
- Another Tokenpath window open on the same `runs/`: a lab page there kept its old notebook and could save it over the
  imported one. Each window now holds a lock file in `runs/`. An import refuses while another window's lock is held,
  and removes one left by a window that crashed. The lock never goes into an export. Test.
- On a new machine, the undo card named no lab whose notebook it removes; it now names each. Test.
- A manifest giving a key twice showed the generic error dialog; it now says the file can't be read. Test.
- The message of a failed start-up recovery waited until Start here was opened. The app now opens there after one.
  Test.
- Room for the backup is checked before it is written, not only room to unpack. `getting-started.md` now says that
  backups and stopped imports stay in `runs/backups/` until deleted.
- A server restarted during a run, before narration came on: the card fired at once for preemptions already past.
  Now it waits for the next one. Test.
- The narrator reads the source before its counter, so a reconnect between the two can't give it the old server's
  count.
- The card authors' docs (`CONTRIBUTING.md`, `narration.json`) say how a card on `preemptions` behaves when
  narration comes on part-way.

Lows left as they are:
- One `runs/` folder can still be imported into from two windows of the same process; Tokenpath opens one window per
  process.

Checks after the fixes:
- Tests: InferenceLabs 285 (4 skipped without WSL), Observatory 279 (3 skipped without a server), InferenceSizer 73.
- The content checks pass.
- Taking out each fix fails its test. Checked for:
  - backup notebooks parsed strictly (undo and recovery);
  - the recovery backup's label;
  - the window check;
  - the duplicate-key check;
  - the first page after a recovery;
  - the lab names on the undo card;
  - Assist reading a failed poll as 0;
  - a restart before narration came on.

## Round 47: Assist as a whole, and the import's window lock

Two fresh reviewers: one read Assist's whole line, not only recent changes; one read the import design with round 46's
window lock. They found **one high issue and three medium**, all fixed. Each fix has a test, and each of those tests
fails when its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R47-1 | high | In Simulated with 16 agents, the decode line said every sequence gets a token "every 92.1 ms", explained as weights plus KV reads. The simulator's step was then 13.1 ms: the 92 ms was the last poll's mean, whose steps were prefill chunks. The line then held that number for about 2 s. | In Simulated the pace is the engine's last step, a decode step (a step with prefill picks the Prefill line). Elsewhere, when the last reading's steps also computed prompts, the line says so, and doesn't blame the KV cache. A line whose main number moves by more than a quarter is refreshed after 1 s, not 2.5. Tests, including the 92/13 case. |
| R47-2 | medium | "Idle: nothing in flight" showed while requests were out. In the sample replay it showed beside the cards about the first request for about 3.7 s at ¼×, because the server's metrics showed them only at t 0.92 s. A failed poll read as idle too, and in replays the line said "Run agents, or pick a scenario". | Requests sent but not yet in the server's reading are named as such. No reading is "no reading". A replay's idle line says it is the recording's. Tests, including Assist over the sample and story 3 replays. |
| R47-3 | medium | With the cache 90% full, the line stated "a new request can only start when a running one finishes": story 3's own card says otherwise (R42-6), and the server's metrics don't say why a request waits. | It says "most likely for free blocks", with R42-6's rule. Test: no line over story 3 says the old claim. |
| R47-4 | medium | On Windows, a progress file could name a file here by another spelling. One case was the short name `lab1/NOTEBO~1.JSO`; the preview showed "runs only, the notebook here stays", gave no warning about edited commands, and the import replaced the notebook. Undo then put the content back under the short name, so Lab 1 opened empty. The other was `lab1/Notebook.json`, which also passed the preview. | Short names are refused, and so is any spelling of `notebook.json` but that one. On Windows, a file whose name here is spelled otherwise is refused before anything changes. Tests. |

Lows fixed:
- The preemption line holds 2.5 s with that moment's numbers, so it can no longer read "0 waiting, 12% full" under
  "ran out of blocks". A queue whose head was preempted is a state, worded as such.
- A new line waits 1 s before replacing the one shown, so nothing flickers past unread. A preemption, or a line
  saying nothing is happening, gives way at once.
- In Simulated, a wait line's counts are this moment's, like its reason. "0.0 ms" never shows when no pace has been
  read.
- The slow-time test compared simulated time with a fixed bound, which a busy machine could break. It now uses the
  ratio to the wall time measured. It may be round 45's unidentified failure.
- The docs-shot tool's copy of `runs/` no longer trips on an open window's lock.
- Two Tokenpath starts recovering the same cut-off import: each now holds the stage while it recovers it, and the
  window lock is taken before. Test, which takes the stage right after recovery lists it.
- Backups are never written over: two in the same second get different names, even from two windows. Not tested.
- Recovering a cut-off undo: its backup records what was cut off, and the labels after it follow. Test.
- A backup's notebook is read as the lab reads it (its byte-order mark sets the encoding), so a UTF-16 notebook
  can't hide its edited commands from the preview. Test.
- The guide said an import "waits" while another window is open; it refuses. The message no longer says "import"
  when the learner was restoring.

Checks after the fixes:
- Tests: InferenceLabs 292 (4 skipped without WSL), Observatory 284 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass.
- Taking out each fix fails its test. Checked for:
  - Assist: the pace, the mixed note, the "sent" line, the minimum time, an idle line giving way, the preemption
    hold, this moment's counts, the refresh on a big move, the old full-cache claim;
  - the import: short names, `notebook.json`'s spelling, a file spelled otherwise here, the recovery's stage lock,
    a cut-off undo's label, the notebook's encoding.

## Round 48: Assist over every recording, and the import's new checks

Two fresh reviewers: one replayed all four bundled recordings and ran Simulated with Assist on, logging each line
beside the engine's state; one read the import design with round 47's checks. They found **one high issue and one
medium**, both in Assist, and both fixed. The import had none. Each fix has a test, and each of those tests fails when
its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R48-1 | high | Stories 1 and 2: while the 12,000-token prompt prefilled, Assist said "One sequence decoding … 7.6 ms per token", beside a card saying the server was prefilling it. It then said the steps computed "about 197 prompt tokens/s" (story 2: 81), when they computed thousands. vLLM's prompt counter credits a prompt only when its prefill ends, and the window's hit rate belonged to other requests. | The hub counts the prompt tokens admitted whose prefill hasn't ended: the prefix cache is queried at admission, the prompt counter credited at the end. In the recordings this is 12,000 exactly while the long prompt prefills, and 0 after. While requests wait it is unknown, since each try queries again (story 3). Steps that decoded nothing are prefill too. A server's lines quote no prompt rate; the simulator's quote its last step's prompt tokens. A server's first reading claims neither prefill nor decode. Tests: Assist over stories 1 and 2 says Prefill all through the long prompt's prefill; the hub's count over story 2's readings. |
| R48-2 | medium | Lines about a moment that passes ("4 requests sent…", "the next just arrived") were held a full second: past the moment, and at ¼× past whole short calls. In replays a held line outlasted the recording's state; a 2× replay held each line two recorded seconds. | Those lines give way at once. A line's hold counts in wall seconds, or the clock's when it runs faster. In Simulated, requests on their way are "on their way into the engine's queue", not "not yet in the server's last reading". Tests. |

Lows fixed:
- "so a sequence about gets a token every…" is "a sequence gets a token about every…" again.
- In Simulated each replica's running count is this moment's, like the total, so a line never splits one moment's
  total by another moment's counts.
- Assist starts over when the source changes (a replay, its end, a connect), so the last mode's line, or a
  preemption from it, never carries over. Test.
- In Simulated the pace says what it is: "the last step took X ms", not a per-token figure that can differ from the
  page's ITL mean.
- A preemption's line gives way to the run's end after 1 s.
- "couldn't be read just now" is "aren't available right now", true also for a server that never reports.
- The replay test's check for the old full-cache claim couldn't fail, since that text no longer exists. It is gone,
  and a unit test checks the wording that replaced it. The test now reads the line and the requests in flight
  together, and counts samples instead of summing wall time.
- A held preemption line refreshed by a new preemption, now tested.
- Import:
  - A recovered stage whose mark couldn't be deleted (read-only, or held) was applied again at the next start, over
    work done since. The mark is now retired. Test.
  - A folder spelled otherwise (`observe/Sessions/`) still replaced a file on Windows. Each existing folder in a
    path is checked now. Test.
  - A file of the learner's named like a short name exported fine, then made the other machine refuse the whole
    file. The export now names it. Test.
  - A failed recovery's message offered a damaged backup as the way back, and named an empty `old` folder. It now
    offers only a backup that reads, and names `old` only when it holds files. Test.
  - A failed backup write no longer deletes a file another window wrote under the planned name. Not tested: there
    is no hook for that instant.

Checks after the fixes:
- Tests: InferenceLabs 296 (4 skipped without WSL), Observatory 292 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Taking out each fix fails its test. Checked for:
  - Assist: the pending-prompt signal, steps that decoded nothing, the first reading's line, the passing moments,
    the clock's hold, the run's end after a preemption, the hub's count while requests wait, the reset on a new
    source, the simulator's per-replica counts, a quoted prompt rate;
  - the import: the export's name check, folder spellings, the retired mark, the readable backup, the `old`
    folder.

## Round 49: Assist after a queue drains, and the import's last lows

Two fresh reviewers again. One ran Assist over the four bundled recordings at 1× and 4×, over all six Simulated
scenarios (three also at ¼×), and over Simulated runs recorded and replayed. It logged each line beside the true
state, and fed the hub readings built by hand. The other tried round 48's import checks against real `runs/` names and
both directions between Linux and Windows. **Assist had one high issue and two medium; the import had none.** All are
fixed, each with a test that fails when its fix is taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R49-1 | high | The sample's queue drains at 1.43 s. Assist then said "Prefill: the engine is computing a prompt…" for a second, while 3 requests decoded and 13 agents ran a tool. A replayed Simulated recording did the same. The pending count is unknown after a queue, and the fallback guessed a prefill from the prompt counter. That counter only grows when a prefill *ends*, so the guess was wrong at every queue drain. | The fallback is gone. A prompt credited during a reading has finished its prefill, so with tokens decoded the line is decode, with the note that a prefill also ended. |
| R49-2 | medium | A request held back by a full cache is queried again at each try. If such a wait started and ended between two readings that both showed no queue, the extra queries stayed in the count: "Prefill: 6,825 prompt tokens…" for three readings while tokens decoded at 800/s. | The count is measured from a reading known to have nothing pending: nothing running or waiting, or queries back to equal credits. It holds only while no retry can have happened: no queue, no preemption, and the cache under 90% at each reading. Otherwise it is unknown until the next such reading. Stories 1 and 2 stay under 50% of the cache and still show 12,000 exactly. Tests with readings built by hand cover each case. |
| R49-3 | medium | "Decode: 2 sequences share each step" stayed up while readings said 16, then 9, up to 2.5 s. At 4× a whole round was described as 2 sequences. A refresh looked only at the pace. | A change of more than a quarter in how many requests run refreshes the line after its second. Test. |

Lows fixed:
- Assist:
  - The pending count read 8,000 for a 12,000-token prompt after a queue (prompts from the queue credited against it). It stays unknown now until a reading known to have nothing pending. Test.
  - "…will recompute it when there's room. 0 requests waiting" now says "Nothing waiting by then: it is already running again". Test.
  - Preemption lines filled about 95% of story 3, and a queue's reason showed for 30 ms. A preemption's line now holds 2.5 s from its first preemption (later ones refresh its numbers, not its time). The line after it keeps its second before the next preemption takes over. Test.
  - In Simulated, "The next is a request vLLM preempted" came before the "Preemption:" line: the count came from the 500 ms poll, the reason from this moment. The count is this moment's now. Test.
  - "1 request running… whether it is prefilling", and "both sequences on replica 2". Test.
  - `prefill_tokps` is described as prompt tokens *credited* per second, credited when a prefill ends.
  - The replay test checks Prefill from 0.3 s after the long prompt's first reading, a margin for a lagging replay. It now also checks the sample shows no Prefill from 1.6 to 2.9 s.
- Import:
  - A failed recovery offered the newest other backup as "most likely made just before it". Every other backup is older and would undo an earlier import too. It is offered only when the mark can't say which backup is this one's. Test.
  - A mark that is valid JSON but not an object made the window fail at every start. Its recovery now fails with a message, and the window opens whatever a recovery throws. Test.
  - A mark held open by another program while its recovery succeeded was applied again at the next start. Deleting the stage removed the rest first. A recovered stage now gets a marker, and the stage is deleted only once its mark is gone. Test, Windows.
  - Export's message for a refused name showed any key in that name whole on screen. It is masked. Test.
  - A damaged lab notebook exported, and the other machine then refused the whole file. Export now names it. Test.
  - A backup with a damaged file inside was still offered as the way back. The message now names the damaged file instead of calling the backup "not a progress file". Test.
  - The search for a readable backup opens them newest first and stops at the first that reads.

Checks after the fixes:
- Tests: InferenceLabs 303 (4 skipped without WSL), Observatory 296 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Taking out each fix fails its test. Checked for:
  - Assist and the hub: the old fallback, re-anchoring when queries equal credits, the full cache, a preemption, the idle base, the running count, the preemption hold, the line after a preemption, the simulator's count, the "nothing waiting" wording;
  - the import: the earlier backup, the mark's shape (with the wider catch out too), deleting around a held mark, the recovered marker, the damaged file, the notebook check, the masked name.

## Round 50: no high issue; a preemption that could vanish, and a count a stopped request inflated

Two fresh reviewers. One drove Assist on a virtual clock over the 4 bundled recordings and the learner's own 6, at 1×
and 4×, plus 7 Simulated scenarios through the controller. The other checked round 49's import change. **No high
issue. Assist had two medium; the import had none.** All are fixed, each with a test that fails when its fix is
taken out.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R50-1 | medium | Round 49's gate could lose a preemption, a regression. The line after a preemption held its second, but a preemption counts as "now" for only 0.75 s, so one arriving early in that second never showed. Every refresh of the line restarted the gate. In Simulated burst at 1×, preemption 9 never reached the line. | A preemption stays due until its line has shown (at most 1.75 s), and the second counts from the line's first showing. A preemption line past its hold also gives way to the queue's line while preemptions keep coming, so a burst at ¼× no longer shows "Preemption" for 8 s straight. Tests. |
| R50-2 | medium | A request stopped before its first token was queried at admission and never credited. The pending count kept that prompt, trusted, and said "12,000 prompt tokens… haven't finished prefill" while only AIPerf decoded. The simulator behaves so; for vLLM 0.19 it was suspected, since no recording has an abort. | An agent request that ends before its first token makes the count unknown until the next reading known to have nothing pending. A request another client stops isn't seen; the hub's comment says so. Test. |

Lows fixed:
- Assist:
  - With the count unknown on a server (after a queue, a preemption or a nearly full cache), a decode line now adds that a prompt in prefill may share these steps, rather than claiming pure decode. Test.
  - The cache level that makes the count unknown is 85%, not 90%. With the 3070's cache of about 20,000 tokens and 2,048-token chunks, a try can fail above about 90%; 85% leaves room. Test.
  - "ran out of blocks… KV cache 15% full" now says "at that reading": the blocks may be freed by then. Test.
- Import:
  - Export's advice for a damaged notebook said "save it again", but the app has no save. It now says to change anything in the lab, so it is written again. A notebook over 16 MB gets its own message. Test.
  - With the mark unreadable and the newest backup damaged, an earlier import's backup was still offered. Only the newest is considered now. Test.
  - "its backup it can't be read as a zip", followed by a second sentence saying the same, is one clear sentence. Test.
  - A long name was cut before it was masked, so part of a key could show. Names are masked first, then cut, everywhere. Test.
  - Anything one stage throws inside a recovery is caught there: the other stages are still checked, and the message no longer promises a retry that won't happen. The window's fallback text is masked. Test.
  - Export refused `calculator/Notebook.json`, which the import accepts. The spelling is checked in lab folders only, as the import does. Test.

Checks after the fixes:
- Tests: InferenceLabs 306 (4 skipped without WSL), Observatory 299 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Taking out each fix fails its test. Checked for:
  - Assist and the hub: the preemption due until shown, the gate from the line's first showing, the give-way after the hold, the 85% cutoff, the stopped request, the unknown-prefill note, the KV figure's moment. Three of the first tests passed with their fix taken out; they were rewritten until they failed.
  - the import: the newest backup only, mask before cut, lab-folder spelling, the size message, the zip sentence, the per-stage catch.

## Round 51: a preemption is one event, shown once with its own reading

Two fresh reviewers. One replayed all 10 recordings (4 bundled, the learner's 6) through the real hub and narrators on
a virtual clock, at 1×, ¼× and 4×. It also drove 7 Simulated scenarios at 1×, ¼× and 0.1×, and replayed what they
recorded. The other checked round 50's change to the import's recovery loop. **Assist had one high issue and one
medium; the import had none, for the fourth round running.** Round 50's preemption timing was the cause of both, so it
was replaced rather than patched again:
- Each preemption is now one event.
- It is due until its line shows, and is told with the numbers of the reading that counted it.
- Once shown, it never comes back.
- It expires if it can't show within 1.75 s of hub time.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R51-1 | high | The same preemption came back as if new, whenever the hub clock ran slow or stood still. A narration card that pauses (the preemption cards do, and Assist turns narration on) gave 7 "Preemption" lines in 20 s for one preemption. Simulated kv-pressure at 0.1× showed preemption 1 three times. Story 3 at ¼× showed "The run is over", then the old preemption, then "The run is over" again. The give-way after the hold applied only while the preemption line was up; once the next line showed, the 0.75 s window made the same preemption "now" again. | The redesign above: whether a preemption is shown no longer depends on a time window. Test: one preemption shows exactly once at 1×, ¼×, 0.2×, 0.1× and with the clock paused. Round 50's code fails at 0.2×, 0.1× and paused. |
| R51-2 | medium | A preemption shown late took the reading current when it showed. At the end of story 3 it said "Nothing waiting by then: it is already running again, KV cache 0% full", with nothing running. | The line uses its preemption's own reading: what waited, what ran, and the cache. With nothing running or waiting there, it says the request has finished since. Test. |

Lows fixed:
- Assist:
  - The note when a prefill can't be seen gave reasons ("after a queue, a preemption or a nearly full cache") that were wrong in other cases: a stopped request, the first readings after connecting, no prefix cache. It now gives no reason. Test.
  - With no prefix cache (Lab 3's `--no-enable-prefix-caching`, or the no-prefix-cache scenario), the query counter stays at 0. The hub then reported 0 prompts pending during a 12,000-token prefill. It now reports none known. Test.
  - The flag for a request stopped before its first token is read and cleared in one step, so one that lands between the two is never lost.
- Import:
  - A recovery that failed with an error outside the four expected kinds left its stage marked, so the next start would apply it again over newer work. Any failure now retires the mark and keeps the stage. Test, through a hook that throws what no input can.
  - The window's fallback text promises a check at the next start again. That is true there: only a failure to list `runs/` reaches it, and nothing was retired. Its pointer to `runs/backups/` is gone, because it didn't apply in that case.
  - The test for a mark naming an impossible path is renamed for what it checks: the failure branch, not the per-stage catch. A new test covers a stage that can't be moved aside because a file in it is held open: it stays where it is, the message names it there, and nothing is applied at the next start. The per-stage catch is still not tested; no input that reaches it has been found.

Checks after the fixes:
- Tests: InferenceLabs 308 (4 skipped without WSL), Observatory 305 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Every earlier Assist test passes unchanged on the new design.
- Round 50's Assist fails the new preemption tests (0.2×, 0.1×, paused, late numbers) and the note test. Taking out the no-prefix-cache rule, or the clearing of a shown preemption, fails a test. Narrowing the recovery's catch again fails its test.

## Round 52: a refreshed preemption line gets its second

One fresh reviewer stress-tested round 51's redesign. It replayed every bundled recording and the learner's 6 at 1×,
¼×, 0.1× and 4× with pausing cards. It also ran Simulated kv-pressure, burst and two-replica runs live and replayed,
and synthetic preemption patterns from 0.1× to 8× with the clock paused. A short second part checked round 51's import
change. **No high issue. Assist had one medium; the import had none, for the fifth round running.** Across all of it,
no preemption showed twice, and nothing was held forever while the clock was paused.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R52-1 | medium | A later preemption refreshes the preemption line after a second, but the hold counted from the line's first showing. A refresh late in the hold stayed up only for what was left of it, sometimes one tick, and that preemption never came back. Story 3's sixth preemption at 1× lands 2.50 s into the hold. Simulated kv-pressure's refreshed lines stayed up 0.4 s. | The line gives way only when its hold is over *and* it has been up a second since its last refresh. The queue's line still shows between bursts. Test. |

Lows fixed:
- A preemption could expire before it was shown. Counted just after a late refresh, it waits for that line's second and then the next line's, about 1.9 s, past the old 1.75 s. Expiry is now 2.5 hub seconds, so in practice only a replay that jumps ahead drops one. Tests: the longest wait shows with its own numbers; a jump past 2.5 recorded seconds drops it.
- Two test comments still named round 50's 0.75 s window.

Checks after the fixes:
- Tests: InferenceLabs 308 (4 skipped without WSL), Observatory 305 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Each change fails a test when taken out: giving way without the refresh's second, no expiry, and the old 1.75 s expiry.
- Import: after `Apply` returns, everything is either guarded or can't throw. So the wider catch never retires a recovery that worked, and the window's fallback text is true.

## Round 53: a pace said as the batch's that set it

One fresh reviewer read every sentence Assist can produce, in Live, Simulated and replays, at every speed and with
the clock paused. It replayed the 4 bundled recordings, the learner's 6 and 9 Simulated recordings, and ran all 6
scenarios live. **Assist had one high issue and one medium; the preemption timing redesigned in round 51 held up.**
No preemption was shown twice or lost. The high issue wasn't from a recent change: the decode line has paired these
numbers since it was written.

| # | Severity | What was wrong | Fix |
|---|---|---|---|
| R53-1 | high | In Live and replays, the decode line paired the running count at the end of a reading with that reading's mean pace. When a batch drained during the reading, the pace was another batch's. At 1.93 s the bundled sample told 2 running requests that each got a token every 16.3 ms. Over that reading about 14 decoded on average (843 tok/s × 16.3 ms), and the two that remained got one every 5–6 ms. | Tokens per second × the mean time per token is how many decoded on average over the reading, idle time included. Idle time lowers that average but not the pace, so only an average clearly above the running count shows that a bigger batch set the pace. Then the line says it as the reading's: "about 14 sequences were decoding on average, more than now, and a token came every 16.3 ms: that reading's pace, not this batch's". A batch that grew comes with a prefill ending, and the mixed note already gives that pace as the reading's. Checked against the sample's own counters at all 8 readings. Tests, including an idle gap between two rounds, where the pace stays the batch's own. |
| R53-2 | medium | With two replicas, Simulated's Prefill line gave both replicas' last steps as one step's prompt tokens: 3,955, past the 2,048-token budget of one step. | With two replicas it says "the two replicas' last steps computed N prompt tokens between them". Their decode line says the step time is the slower replica's, which is what the controller reports. Tests. |

Lows fixed:
- A reading that counted several preemptions was told as one. Story 3's reading at 6.98 s counted two, so the learner saw 5 Preemption lines beside a card saying 6. The line now says how many ("paused 2 running requests"). A preemption counted while another still waited to be shown is told with it, not dropped. Tests.
- The older test labelled "the sample's reading at 1.43 s" used made-up numbers. It now uses the recording's, and two other tests' readings were made consistent (900 tok/s at 4.4 ms is about 4 sequences, not 7).
- The recording replay test checks no numbers, as the reviewer found. The pace rule is tested on the sample's real readings instead.

My first fix treated a lower average as another batch's pace too. Replaying the sample showed it was wrong: at 2.43 s the server was idle between two rounds of 2, and the line said "about 1 sequence shared each step". The idle-gap test now covers that, and the first fix fails it.

Checks after the fixes:
- Tests: InferenceLabs 308 (4 skipped without WSL), Observatory 307 (3 skipped without a server), InferenceSizer 73.
- The content checks and the docs-picture tests pass. The Assist and recording tests passed three runs in a row.
- Each change fails a test when taken out: the window pace, the two-replica prefill wording, the two-replica step wording, the preemption count, and keeping a waiting preemption in the count.

## After round 53: Assist quotes a pace only in Simulated

The review loop stopped here. Rounds 48–53 found a high or medium issue in Assist every round. Most of them came from
one source: in Live and replays, a server's counters give only the mean over the last reading, whatever batch ran
then, and Assist kept pairing that mean with this moment's batch. Round 53's fix, which says a pace as the reading's
when a bigger batch set it, was correct but one more inference on the same counters. So the claim is gone instead:
- Live and replays: the decode lines say what a step reads and point to the engine layer's ITL mean for the pace
  over the last reading. They quote no milliseconds. The mixed note stays without its number: a prefill that ended
  during the last reading computed prompt chunks in some of its steps.
- Simulated keeps its exact pace, the engine's last step, and with two replicas the slower replica's step.

Tests: no Live or replay line quotes a pace (the sample's drained batch at 1.93 s, one sequence alone, two replicas),
the pointer is there, and Simulated still gives its step. Removing the pointer fails three tests. All suites pass:
InferenceLabs 308 (4 skipped without WSL), Observatory 307 (3 skipped without a server), InferenceSizer 73, with the
content checks and the docs-picture tests.
