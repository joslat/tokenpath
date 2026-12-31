# Observe

An agent on the left, the server it calls on the right: requests go down, tokens come back up.

<img src="img/observe.png" width="900" alt="Observe with 16 agents">

1. **Live or simulated:** the endpoint, and 1, 4 or 16 agents. With no server it runs a model of one, and says SIMULATED.
   **on RTX 3070 ▾** picks the card it models: the 3070 as the labs measured it, your own card if Setup found another
   GeForce card, an L40S, A100, H100, H200 or B200 from `content/gpus/`, an imaginary card, or one you design with three
   sliders (**Design an imaginary card…**), which
   predicts what you'll see before it runs. Only the card changes, with vLLM's scheduler limits for it (1,024
   sequences on a card of 70 GiB or more). On an H100, a 0.6B model reads its weights in
   0.36 ms, so the fixed ~1 ms per step becomes most of each token: a bigger card helps a small model less than its
   bandwidth suggests.
   **Scenario ▾** runs a classic situation on that card, after a card that says what to watch: KV cache pressure and
   preemption, prefix caching off, one long prompt holding up everyone's first token, a burst of 64 requests, and two
   replicas behind a round-robin or a KV-aware router. They're in `content/observe/scenarios.json`, so adding one is
   adding an entry.
   **1 replica ▾** (Simulated only) puts two engines behind a router, as in Lab 7: each with its own batch, KV cache
   and prefix-cache hit rate, shown under its KV meter. Round-robin sends requests in turn; KV-aware sends each to the
   replica that already caches the longest start of its prompt. In the two router scenarios (12,000-token caches,
   16 agents run three times), round-robin gets 62–67% prefix hits and splits 8 to 10 agents per run over both
   replicas; KV-aware routing gets 81–88% and splits 0 to 2.
   **Assist** slows the simulator (0.1×, ¼× or ½×; a replay keeps its speed), turns narration on, and adds a
   **Now:** line that explains every moment, not only first occurrences: why requests wait, what a step reads, when
   a preemption happens.
2. **Road to Live:** each step to a live server: WSL, start-up, GPU, uv, vLLM, model, server. The next one is lit, with its button.
3. **The agent:** plan → tool → answer for each agent, and where its time went.
4. **The server, layer by layer:** from AIPerf down to GPU memory. Watch the queue, the running batch and the KV cache.
5. **Live numbers:** tokens per second, requests, the KV cache (the GPU memory that holds each request's context), TTFT (time to first token) and prefix-cache hits, from the server's `/metrics` (here, from the simulator).

<img src="img/hero-observe.png" width="600" alt="The engine close up: waiting queue, running batch and KV cache">

With 16 agents the batch fills and the KV cache climbs. When a step's token budget or the KV cache can't take a new request, it waits in the queue: the replay below caught 7 waiting at only 44% KV, so it was the token budget, not memory, holding them back while 16 long prompts were prefilled.

## Replay a run, slowly, with narration

<img src="img/observe-replay.png" width="900" alt="A recorded live run replayed, held on the narration card 'A queue forms'">

A real run: 16 agents against vLLM on an RTX 3070, recorded with **● Record** and played back from **Replay ▾**.

- **¼× ½× 1×:** how fast it plays. **Pause** holds the frame.
- **Narrate:** cards explain what just happened, next to the part it happened in. The important ones hold the replay until you press **Continue ▸**.
- Your own recordings go to `runs/observe/sessions/`. The app ships with this one, so the replay works without a GPU.
- **Stories:** recordings with their own narration, listed in **Replay ▾** as "Story · …". Three ship, all real runs on
  the 3070:
  - Four agents arriving just after another client's 12,000-token prompt: head-of-line blocking (528 ms to a first
    token, 6 to 8× later than with nothing ahead).
  - The same run with `--long-prefill-token-threshold 1024`: what the cap trades for it.
  - Sixteen agents and four long answers in a KV cache cut to 6,000 tokens: 6 preemptions.

  A story is a session file plus a `.story.json` beside it in `content/observe/recordings/`.
- **● GIF**, during a replay, records the scene as an animated GIF in `runs/observe/sessions/gifs/`, for a README, a
  post or a slide. It stops by itself at the replay's end, or when you start another replay; pressed after the end,
  it plays the replay again. Narration cards aren't in the GIF, so turn Narrate off to play straight through. Up to
  90 s, pauses included; a busy 20 s clip is about 1.5 MB.
- **Replay ▾ → Compare two runs…** puts two recordings on the same charts (tokens per second, requests waiting, KV
  cache, each call's TTFT), with a table and a few sentences on what differs: one user against sixteen, or prefix
  caching off against on.

## AIPerf beside the server

<img src="img/observe-aiperf.png" width="900" alt="Observe with simulated AIPerf at concurrency 8: the client layer names it, and the panel puts its numbers beside the server's">

When AIPerf benchmarks the server you're watching, Observe names it in the client layer ("AIPerf · concurrency 8 ·
62 %") and the panel at the bottom left becomes **Two views of the same requests**: AIPerf's TTFT, ITL, tokens/s and
prompt tokens beside the server's own, over the same seconds. The comparison starts when AIPerf starts counting:
during its warmup the client layer says *warming up (not counted)*, because the server sees those requests and AIPerf
doesn't. The differences teach:

- **TTFT higher at the client:** the network, HTTP, the chat template and tokenizing, before the engine sees the request.
- **The server generates more than AIPerf receives:** another client shares it, such as your agents.
- **Prompt tokens differ:** the chat template's role markers, or a tokenizer that isn't the model's.

How Observe finds it: a lab step's **Watch live** switch starts AIPerf with `--api-port`, from 9300 up. In a terminal,
add `--api-port 9300` yourself. Observe looks on ports 9300–9309 while Live. In Simulated, **Other client** plays an
AIPerf-like client, measured the way AIPerf measures. Recordings keep it, so a replay shows it too.

## A guided tour

<img src="img/walkthrough.png" width="900" alt="The walkthrough card on Observe's queue and batch">

Press **? Tour** (or F1) on any page. A card frames each part in turn: **← Back**, **Next →**, Esc to close.

[← Calculator](calculator.md) · [Tour](README.md)
