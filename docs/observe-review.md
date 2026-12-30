# Observe page review (2026-12-28)

## Summary

18 findings: **0 blockers, 7 major, 11 minor.** Excluded, as asked: no way to start a server from Observe, the silent fallback to Simulated when Connect finds nothing, the hosted build.nvidia.com mode, and the thin `DrawWiring` routes.

The most important:

1. **The layout breaks at the app's minimum window size.** At 1100x720 the canvas is about 829x558, not 1100x720. Five of 16 lanes hide under the waterfall but can still be clicked. The transcript disappears, batch slots are 1.25 px wide, text overlaps, and the power gauge is hidden (O-1).
2. **`AgentLoopTests.StopCancelsTheAgents` fails 6 runs out of 6 on this PC.** A race in the simulator lets a cancelled request keep running (O-2).
3. **A Connect with an empty or invalid endpoint leaves the page dead.** The old badge stays, the message stays at "Looking for a server…", and Run does nothing (O-3).
4. **A Connect that is still running when the page is detached or disposed restarts the poller, and nvidia-smi, afterwards** (O-4).
5. **When the server dies, Live stays green.** `Connected` is never set to false, so the OFFLINE badge can never show (O-5).
6. **The Docker layer is drawn as active for plain vLLM.** Labs 2–5 run vLLM from a WSL venv, and the new Start button does too (O-6).
7. **`localhost` with an IPv4-only server costs about 2 s per new connection on Windows.** With the repo's fake server, metrics never arrive and every agent's TTFT gains about 2 s. The saved real-vLLM trace suggests your current vLLM path is not affected (O-7).

### How this was checked

- **Copy.** I worked on a copy of `src`, `tests`, `content` and `tools` in the scratchpad (`…\scratchpad\observe-review`), made at 17:2x. It built cleanly; the suite gave 51 passed, 1 failed (O-2), 1 skipped.
- **Probes.** Temporary probe tests live only in the copy (`tests/InferenceLabs.Observatory.Tests/ReviewProbeTests*.cs`). They drive the controller, the simulator and `tools/observe/fake_vllm.py` on 127.0.0.1.
- **Renders.** `ShotRig` rendered at the canvas sizes you actually get:
  - 829x558 for a 1100x720 window (270 px nav, 56 px app header, a two-row Observe header).
  - 1429x893 for a 1700x1020 window.

  The app's own `--snapshot --lab observe --width 1100 --height 720` confirmed the real geometry. Renders are in `…\scratchpad\observe-review\shots\`.
- **Not run.** No vLLM, GPU, Docker or external service.
- **Line numbers.** They refer to the repo as of 17:5x. You have since changed `ObservatoryController.cs` (+2 lines), `ObservatoryView.cs` (the server bar) and `ObservatoryPainter.cs` (`DrawWiring`). I re-read those diffs, and every finding below still applies to the current code.

---

## Major

### O-1 · major · Layout breaks at the minimum window (1100x720 → canvas ≈ 829x558)

**Where:** `Rendering/ObservatoryLayout.cs:75-86` (left column), `:93-110` (label zone, queue, slot grid); `Rendering/ObservatoryPainter.cs:870-880` (GPU gauges), `:954` (`Swatch`), `:1077` (card title), `:183-188` (legend), `:416-417` (transcript header); `tests/…/RenderShotsTests.cs:86-97`.

**What's wrong:** at the smallest window the app allows (`MinWidth = 1100`, `MinHeight = 700`), the page does not hold together:

- **Left column, 16 agents.** The lanes end at y=332 but the waterfall starts at y=262, so lanes A12–A16 are painted under the waterfall. `LaneAt` still returns them, so a click on the waterfall silently changes the followed agent. The live transcript box gets a height of −90 and is not drawn at all.
- **Engine slab.** The slot grid is 65 px wide for 16 columns, so each slot is **1.25 px** wide. The continuous-batching picture, the core of the page, is unreadable. "running batch · one slot per sequence" overlaps the "vLLM engine" label, and "KV cache u…" is cut.
- **GPU slab.** The gauges sit at `slab.Top + 50 … +96` in a 70 px slab. The utilisation bar lands on the border, and the power gauge is drawn under the card strip.
- **Memory legend.** "KV cache 2.1 GiB · 31% used" is dropped, the most important label. Shorter ones ("other 1.3 GiB") are still drawn, because `Swatch` *skips* an item that doesn't fit and carries on with the next.
- **Cards.** Titles overlap their values: "Re4running", "Tokens per s…2 tok/s", "Prefix-cache…ot reported".
- **Legend.** "other clients" and "GPU work per step" are drawn past the right edge.
- **Transcript header.** The status label runs into "click a lane to follow another agent". This also happens at larger sizes with longer labels.

**Evidence:**
- Measured layout at 829x558: `lanesBottom=332`, `waterfallTop=262`, `textbox.Height=-90`, `slot0.Width=1.25`, `slotGrid.Width=65`.
- Renders: `shots/r1-829x558-16.png`, `r1-829x558-idle.png`, `r2-829x558-1agent.png`, `app-1100x720.png` (the real app, headless).
- At 1429x893 everything fits (`r1-1429x893-16.png`).
- The existing size test renders 1100x720 *as the canvas*, which is 33% wider than what a 1100x720 window gives it, so it passes.

**Root cause:**
- The fixed minimums add up to more than the space available. Left: lane header 18 + 16×14 + text 72 + waterfall 92 + split 76 + gaps 30 = 512 > 346. Right: `labelW` has a 190 px floor and `QueueBox` a 96 px floor, leaving 65 px for 16 columns.
- Nothing clamps the rectangles against each other.
- Drawing positions are absolute offsets (`slab.Top + 50f`, `ly + 45`) rather than fractions of the slab.

**Fix:**
- **Left column.** In the `ObservatoryLayout` constructor, budget top-down:
  - Start with `wfH = 92, splitH = 76`.
  - If `laneHeader + Lanes*14 + minText + wfH + splitH + 30 > Left.Height`, first shrink to `wfH = 64` and `splitH = 56`.
  - Then drop the transcript: `TextBox = SKRect.Empty`, and the painter prints "transcript hidden: window too small".
  - Finally cap the visible lanes at `VisibleLanes = floor(space/14)` and draw "+N more" in the last row.
  - `LaneAt` must test only visible lanes.
  - Assert `LanesArea.Bottom <= TextBox.Top <= Waterfall.Top`.
- **Right column.**
  - Make the label zone shrink: `labelW = Math.Clamp(Stack.Width * 0.31f, 120f, 260f)`.
  - Below `Stack.Width < 560`, put each layer's label on the first line *inside* the slab and give the content zone the full width.
  - Make `SlotColumns` per layout: `cols = SlotGrid.Width >= 16*12+15*3 ? 16 : 8`, rows = 32/cols. Size `SlotOwner` to 32 as today.
- **GPU slab.**
  - `float y = slab.Top + MathF.Min(50f, slab.Height * 0.36f)`.
  - Draw the power gauge only `if (y + 46 <= slab.Bottom - 4)`. Otherwise fold power into the utilisation line: "56% · 130 W".
- **`Swatch`.** Return a "didn't fit" flag and `break` (stop drawing) instead of skipping, and emit the KV segment first.
- **Cards.** Measure the value first, then `DrawFit(title, …, r.Width - 24 - valueW - 8)`.
- **Legend.** Stop when `x + w > L.Stack.Right`, or wrap to a second line.
- **Transcript header.** `DrawFit(label, …, box.Width - 24 - w - hintW - 12)`.
- **Tests.** Change `OtherSizesKeepTheirLayout` to `[InlineData(829, 558)]` and `[InlineData(1429, 893)]`. Assert the rectangle invariants above, plus `L.Slots[0].Width >= 8`.

### O-2 · major · Stop does not always abort a simulated request; `StopCancelsTheAgents` is red

**Where:** `Simulation/SimulatedBackend.cs:125-131`; `tests/…/AgentLoopTests.cs:114-125`.

**What's wrong:**
- **Red test.** `StopCancelsTheAgents` failed in the full run (`Actual: 3`) and in **6 of 6** isolated runs (`Actual: 1`). It asserts that the simulator holds 0 requests after Stop.
- **Cancelled requests keep running.** When the race hits, the cancelled request keeps decoding in the simulated engine: one probe saw 45 more tokens over 218 ms. It holds its KV blocks, and it is counted as `finished_reason="stop"` instead of `"abort"`. The UI's claim, "their streams close and the server aborts the requests", is then false in Simulated mode.

**Evidence:**
- R10 probe: right after Stop, "in engine=1, kv=11%, aborts=15", then "drained after 218 ms: gen=46, aborts=15". 15 of the 16 requests were aborted.
- With the fix below applied to the copy, the test passed 6 of 6; after reverting it, it fails 6 of 6 again.

**Root cause:** the abort relies on `using var reg = ct.Register(() => Abort…)`. But `ReadAllAsync(ct)` observes the same token. Cancelling first runs the channel's callback, which is registered later and so runs first. That callback throws `OperationCanceledException` into the iterator on a thread-pool thread, and the iterator then disposes `reg`. If the dispose wins, `reg` is unregistered before `Cancel()` reaches it, so `Abort` never runs.

**Fix:** abort in a `finally` that runs on any early exit (cancel, consumer disposal, exception). `Abort` already ignores requests that are done.
```csharp
bool completed = false;
try
{
    await foreach (var e in channel.Reader.ReadAllAsync(ct).ConfigureAwait(false))
        yield return e;
    completed = true;
}
finally
{
    if (!completed) lock (_lock) _engine.Abort(r.Id);
}
```
Keep the `ct.Register` only to complete the channel; remove `Abort` from it.

### O-3 · major · A failed Connect (empty or invalid endpoint) leaves the page stuck

**Where:** `ObservatoryController.cs:70-98`; `Sources/OpenAiBackend.cs:146-176` (`ProbeAsync`); `Controls/ObservatoryView.cs:213-240`, `:267`.

**What's wrong:** clearing the endpoint box, or typing a typo like `http://exa mple:8000`, and pressing Connect or Live makes `ConnectAsync` throw *after* `TearDown()`:
- an empty endpoint throws `InvalidOperationException` ("An invalid request URI was provided");
- a typo or `http://[::1` throws `UriFormatException`.

Afterwards:
- the poller, the backend and the simulator are gone;
- `Hub.Server` still says `Mode=Simulated, Connected=true` with the message "Looking for a server at …" frozen;
- the view keeps `_connected = true`, so **Run agents stays enabled and does nothing**: `RunAgentsAsync` returns because `_backend is null`, with no batch and no message.

**Evidence:** R4 probe, three bad endpoints, each followed by `mode=Simulated connected=True msg='Looking for a server at …' metrics=null sim=null runTaskCompleted=True batch=0`.

**Root cause:**
- `ProbeAsync` catches only `OperationCanceledException`, `HttpRequestException` and `JsonException`.
- `NormaliseEndpoint` never validates.
- `ConnectAsync` tears down before it knows the new endpoint is usable.
- The view's `catch` doesn't reset `_connected`.

**Fix:**
1. Validate before touching state: in `ConnectAsync`, before `StopAgentsAsync`:
```csharp
string next = OpenAiBackend.NormaliseEndpoint(endpoint ?? Endpoint);
if (!Uri.TryCreate(next, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.Host.Length == 0)
    throw new ArgumentException($"'{endpoint}' is not an http(s) address like http://localhost:8000.");
```
2. In `ProbeAsync`, also catch `UriFormatException`, `InvalidOperationException` and `ArgumentException`, and return `ProbeResult(false, …, "… is not a valid address")`. Also use `id.ValueKind == JsonValueKind.String` before `GetString()`, because a numeric `id` throws today.
3. In `ConnectAsync`, wrap everything after `TearDown()` in `try/catch`. On any exception, set `Hub.Server = new ServerInfo { Mode = mode ?? ObservatoryMode.Live, Endpoint = Endpoint, Connected = false, Message = "Could not connect: " + e.Message }`, then rethrow.
4. In `ObservatoryView.Connect`'s `catch`, set `_connected = false;` so Run is disabled and the badge shows OFFLINE.

### O-4 · major · Detaching or disposing during a Connect restarts the poller and nvidia-smi afterwards (process leak)

**Where:** `ObservatoryController.cs:209-213` (`Suspend`), `:215-225` (`Dispose`), `:86` and `:100-125` (`StartLive`); `Sources/NvidiaSmi.cs:65-80`; `Controls/ObservatoryView.cs:202-208`.

**What's wrong:**
- `Suspend()` and `Dispose()` don't take `_switch` and don't cancel a running `ConnectAsync`.
- If the page is left, or the window closed, while the probe is in flight, `TearDown()` runs first. The probe takes 0–4 s: 2.5 s for nothing at all, or 4 s for `localhost`, see O-7. `ConnectAsync` then continues and `StartLive` starts the poller, plus **nvidia-smi `-lms 500`**, for a page that is no longer there.
- After `Dispose`, `_smi` was set to null, so `_smi ??= new NvidiaSmiMonitor(Hub)` creates a new monitor that nobody will ever stop. nvidia-smi then outlives the app: Windows does not kill child processes when the parent exits.
- The same orphan happens on any crash, since `Dispose` never runs.
- `ReadDriverVersion` calls `StandardOutput.ReadToEnd()` *before* `WaitForExit(5000)`. A hung nvidia-smi, which happens when the driver is busy, therefore blocks forever and is never killed.

**Evidence:** R6 probe: `ConnectAsync` started, `Suspend()` called at once, and 1.5 s and 2.5 s later the hub's metrics timestamp was still advancing ("still polling: True"). With `UseNvidiaSmi` on, the default in the app, the same `StartLive` path starts nvidia-smi.

**Root cause:** there is no generation or cancellation guard between the probe and the start, and `Suspend`/`Dispose` are not serialised with `ConnectAsync`.

**Fix:**
```csharp
CancellationTokenSource? _connectCts;
int _generation;

public async Task ConnectAsync(string? endpoint = null, ObservatoryMode? mode = null, CancellationToken ct = default)
{
    int gen = Interlocked.Increment(ref _generation);
    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
    _connectCts = cts;
    await _switch.WaitAsync(cts.Token).ConfigureAwait(false);
    try
    {
        …
        var probe = await ServerProbe.ProbeAsync(_http, Endpoint, cts.Token).ConfigureAwait(false);
        if (_disposed || gen != Volatile.Read(ref _generation)) return;   // the page went away meanwhile
        …
    }
    catch (OperationCanceledException) when (gen != Volatile.Read(ref _generation) || _disposed) { }
    finally { _switch.Release(); }
}

public void Suspend() { Interlocked.Increment(ref _generation); _connectCts?.Cancel(); _agents?.Cancel(); TearDown(); }
// Dispose: the same two lines first; StartLive: `if (_disposed) return;` before creating _smi.
```
For nvidia-smi:
- Put it in a Win32 job object with `JOB_OBJECT_LIMIT_KILL_ON_JOB_CLOSE` (`CreateJobObject`, `SetInformationJobObject`, `AssignProcessToJobObject` right after `p.Start()`), so it dies with the app even on a crash.
- In `ReadDriverVersion`, use `var read = p.StandardOutput.ReadToEndAsync(); if (!p.WaitForExit(5000)) { p.Kill(); return; }` and then `read.Result`.

### O-5 · major · When a Live server dies, the page keeps saying LIVE (green); the OFFLINE badge can never show

**Where:** `Model/ObservatoryHub.cs:20` and the two `Connected = true` sites (`ObservatoryController.cs:114`, `:139`), which are the only writes; `Rendering/ObservatoryPainter.cs:146-149`; `Sources/MetricsPoller.cs:34-38`; `Controls/ObservatoryView.cs:267`.

**What's wrong:** the fake server was killed mid-run with 4 agents streaming:
- The lanes correctly show "failed: Unable to read data from the transport connection: … forcibly closed by the remote host.." (note the double period).
- But the badge stays **LIVE** in NVIDIA green.
- The banner says "polling /metrics every 500 ms" for over 2 s, because the first failing poll takes 2 s on Windows. It then switches to "/metrics and /v1/metrics not reachable" while the badge stays green.
- Run agents stays enabled, and every new run fails at once with "No connection could be made because the target machine actively refused it".
- Your new `LabServer` fallback (Ready → not Ready, so switch to the simulator) covers the server *the app started*. It does not cover a server started in a terminal, a NIM, the hosted mode you are adding, or a server whose process is alive but not answering.

**Evidence:** R5 probe and renders `shots/r5-server-died.png` (LIVE, "polling…", "server says (/metrics, 2.4 s ago)") and `r5b-rerun-dead-server.png` (LIVE with "not reachable").

**Root cause:** nothing turns failed polls or refused connections into "the server is gone". `OFFLINE` is dead code.

**Fix:**
- In `MetricsPoller.PollOnceAsync`, count consecutive failures. At 2 (about 1–4 s):
```csharp
_hub.Server = _hub.Server with { Connected = false, Message = $"The server at {_hub.Server.Endpoint} stopped answering ({DateTime.Now:HH:mm:ss}). Start it again, then press Live." };
```
  On the next success, set `Connected = true` again.
- In `DemoAgent.RunAsync`'s `catch`, map `HttpRequestException { InnerException: SocketException { SocketErrorCode: ConnectionRefused } }` and `HttpIOException` to "the server went away (connection closed)".
- In the view: `_run.IsEnabled = _connected && Hub.Server.Connected && !_connecting && !running;`.
- In the scene: when `!Hub.Server.Connected`, set the target activity of layers 1–7 to 0, so the stack goes dark instead of glowing.

### O-6 · major (teaching) · The Docker layer is drawn as active for plain vLLM, which runs from a WSL venv

**Where:** `Rendering/ObservatoryScene.cs:433` (`target[4] = busy * 0.85f`); `Rendering/ObservatoryPainter.cs:611`, `:682`, `:1159`; `Model/StackLayers.cs:28-29`.

**What's wrong:**
- Labs 2, 3 and 4, and Lab 5's "Serve the model with vLLM" step, which is the step your new **Start vLLM** button runs, all start `~/.venvs/vllm/bin/vllm serve` directly in WSL. Only the NIM (Lab 5, which can't start on this driver) runs in Docker.
- Yet the stack lights "Docker + GPU toolkit" whenever the engine is busy, shows "docker run --gpus all · kernels pass straight through", and the GPU-work particles flow through it. That holds in Live against plain vLLM and in Simulated, whose own NIM text says "the simulator models plain vLLM".
- The agent's own system prompt says the opposite: "vLLM 0.19.1 runs directly in WSL".
- For someone learning the stack, knowing *when* the container toolkit is in the path is exactly the point. The NIM layer already has a "bypassed" state; Docker needs one too.

**Evidence:** `grep` over `content/labs`: `docker run` appears only in lab5.json (4 times, for the NIM and a `--gpus all` smoke test). `venvs/vllm/bin/vllm serve` appears in lab2 (4), lab3 (2), lab4 (3) and lab5 (1). Renders `r5-server-died.png` and `r1-1429x893-16.png` show the Docker slab lit with the `docker run` text.

**Root cause:** the bypass logic exists only for `StackLayers.Nim`.

**Fix:**
- Add `public bool InContainer { get; init; }` to `ServerInfo`, set to `Options.ServerInContainer ?? nim` in `StartLive` and to `false` in `StartSimulated`.
- In the painter (both sites):
```csharp
bool bypassed = layer.Id switch { StackLayers.Nim => !server.IsNim, StackLayers.Docker => !server.InContainer, _ => false };
```
  When the Docker layer is bypassed, show: "bypassed: vLLM runs from ~/.venvs/vllm straight in WSL; a NIM (Lab 5) runs in Docker".
- In the scene: `target[4] = Hub.Server.InContainer ? busy * 0.85f : 0f;`.
- Hover: "Docker + GPU toolkit (bypassed here)".

### O-7 · major (scoped) · `localhost` to an IPv4-only server costs about 2 s per new connection on Windows: metrics never arrive and TTFT is inflated

**Where:** `ObservatoryController.cs:12` and `src/InferenceLabs/MainWindow.cs:306` (default `http://localhost:8000`); your new `Services/LabServer.cs` (`Endpoint => $"http://localhost:{Port}"`); `Sources/OpenAiBackend.cs:113-115` (2 s metrics timeout), `:153` (2.5 s probe), `:199`/`:217` (1.5 s); `tools/observe/fake_vllm.py:283` (binds 127.0.0.1 only).

**What's wrong:** .NET resolves `localhost` to `::1` first, and on Windows a refused connect takes about 2 s before it falls back to 127.0.0.1. Against the repo's own fake server on its documented setup (`--port 8000`, page default `http://localhost:8000`), measured here:
- A plain GET takes 2,047 ms instead of 39 ms.
- `ProbeAsync` takes **4.1 s** and loses the version, because `/version`'s 1.5 s timeout is shorter than the fallback.
- **Metrics never arrive.** Each poll's 2 s `CancelAfter` kills the connect just before it succeeds, so the status stays "/metrics and /v1/metrics not reachable" for good.
- **Every agent's TTFT gains about 2 s:** plan TTFT 2,076 ms against about 20 ms through 127.0.0.1. The waterfall shows this as "queue + prefill (TTFT)": a wrong lesson, presented as a measurement.

**Scope:** the saved real-vLLM trace from today (`%TEMP%\observe-tests\real\observe-20261228-165809-16agents-live.json`, endpoint `http://localhost:8000`) has A3's plan TTFT at 500 ms and answer TTFTs from 38 ms. So WSL's localhost relay probably also answers on `::1`, and your current vLLM path is likely *not* hit. It still breaks the fake server. It may break any IPv4-only listener and WSL mirrored networking. And the 2/2.5/1.5 s timeouts leave no margin.

**Evidence:** R9 and R11 probes: "GET localhost: ok in 2047 ms", "ProbeAsync(localhost): ok=True in 4055 ms", "connect took 4122 ms … version=null", then 10 s of "metrics=null", and agents' plan TTFTs of 2,076–2,130 ms.

**Root cause:**
- Sequential IPv6-then-IPv4 connects (no Happy Eyeballs in `SocketsHttpHandler`) meet Windows' slow refused-connect.
- The per-request timeouts include the connect time.
- The fake server speaks HTTP/1.0, so every request is a new connection (O-18).

**Fix (either):**
- **(a), simplest.** In `NormaliseEndpoint`, rewrite the host `localhost` to `127.0.0.1` (`new UriBuilder(e) { Host = "127.0.0.1" }` when `u.IsLoopback && u.Host == "localhost"`). Use `127.0.0.1` in `LabServer.Endpoint` and in `MainWindow`. WSL2's NAT forwarding and mirrored mode both answer on 127.0.0.1.
- **(b).** Build the controller's client on `new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(3), ConnectCallback = … }`, where the callback connects to all resolved addresses in parallel and keeps the first.

Either way:
- Give the metrics fetch its own `ConnectTimeout`, so the 2 s read budget does not include the connect.
- Raise `/version` and `/v1/metadata` to 2.5 s.

---

## Minor

### O-8 · minor · Spans of a stopped or failed call are thrown away, so the run "measured nothing"

**Where:** `Model/ObservatoryHub.cs:303-321` (`CallFailed`), `:211-220` (`EndBatch`).

**What's wrong:**
- `CallFailed` records no span.
- An agent stopped during its tool step never gets its tool span, because `ToolFinished` never runs.
- So after **Stop**, or when the server dies, "A1: spans of this run" is empty, "Where the agents' time went" says "nothing measured yet", and the trace JSON has `spans: []`. That holds even after 0.5 s of queueing and streaming for 16 agents. Stopping a 16-agent run to look at the queue is exactly when you want those bars.

**Evidence:** `shots/r3-after-stop.png` and `r5-server-died.png`.

**Fix:** in `CallFailed`, under the lock, before setting the status:
```csharp
double first = l.FirstTokenAt ?? now;
l.Spans.Add(new AgentSpan(agent, step, SpanKind.QueuePrefill, l.CallStartedAt, first, 0, l.EstimatedPromptTokens) { Cut = true });
if (l.FirstTokenAt is double f) l.Spans.Add(new AgentSpan(agent, step, SpanKind.Decode, f, l.LastTokenAt ?? now, l.CallTokens) { Cut = true });
```
In `EndBatch`, if a lane is `RunningTool`, add its tool span up to `now`. Add `bool Cut` to `AgentSpan`. The painter then draws cut spans hatched, and `TraceWriter` writes `"cut": true`.

### O-9 · minor (teaching) · TTFT p50, prefix-hit rate and ITL keep showing old windows as if current

**Where:** `Model/ObservatoryHub.cs:163-167`, `:189-190`; `Rendering/ObservatoryPainter.cs:1066-1067`, `:668`, `:1146-1147` (CardHelp: "in the last poll window").

**What's wrong:**
- `TtftP50Ms` and `PrefixHitPercent` add `LastTtftP50` and `LastHitRate`, the last window that *had* observations, on every poll.
- 3 s after a run, the hub's window has no TTFT and no hit rate, yet the cards still read "TTFT p50 20 ms" and "47%" and plot flat lines, while the help says "in the last poll window".
- Before the first window, the hit rate falls back to the **lifetime** ratio `hits/queries`, which is a different quantity under the same label.
- The engine's "ITL x ms" is held the same way.

**Evidence:** R7 probe: `window.ttft=(null) window.hit=(null) series ttft last=20 hit last=47.45`. Also `shots/r3-after-stop.png`: 375 ms and 54% after Stop.

**Fix:**
- Plot real gaps: `TtftP50Ms.Add(window?.TtftP50 is double t ? t * 1000 : double.NaN)`, and the same for the hit rate.
- Keep `Last*` with a timestamp (`LastTtftAt`) for the headline, and draw it in `Palette.Soft` with "last: 375 ms · 12 s ago" when the current window has none.
- Drop the lifetime fallback, or label it "since server start".

### O-10 · minor (teaching) · "TTFT p50" per 0.5 s window is a bucket guess, and the page mixes client and server TTFT without saying so

**Where:** `Model/Metrics.cs:7-26`, `:118`; `Rendering/ObservatoryPainter.cs:1066`, CardHelp `:1146`, waterfall legend `:459`.

**What's wrong:**
- With vLLM 0.19.1's buckets (…, 0.1, 0.25, …), a single 120 ms TTFT in a window reads **175 ms**, because linear interpolation lands in the middle of the 100–250 ms bucket.
- A 0.5 s window holds 0–16 observations, so the "p50" mostly reports bucket midpoints. In `r2-829x558-1agent.png` the card says 175 ms while the agent's own TTFT on the waterfall is 158 ms.
- The two numbers are also different quantities:
  - The card is **server** TTFT: from when vLLM received the request, after HTTP and tokenization, to its first token.
  - The waterfall is **client** TTFT: from send to the first SSE content chunk, which adds HTTP, chat template, tokenization, detokenization and SSE delivery.
- Both are explained as "queueing plus prefill".

**Evidence:** R8 probe ("p50 of one 120 ms TTFT = 175 ms"); render r2.

**Fix:**
- Add `TtftMean = ttft.Sum / ttft.Count`, which is exact, to `MetricsWindow`, and make it the card's headline: "TTFT (server) mean 120 ms". Show the p50 as "p50 in 100–250 ms bucket".
- Say in CardHelp: "server-side: from arrival at the engine to the first token; the client's TTFT on the left also includes HTTP and tokenization."
- Rename the waterfall legend to "client TTFT (queue + prefill + HTTP)".

### O-11 · minor · While the first probe runs, the banner claims SIMULATED and "No server: a model of one replica · (blank model)"

**Where:** `ObservatoryController.cs:85`; `Model/ObservatoryHub.cs:12` (default `Mode = Simulated`); `Rendering/ObservatoryPainter.cs:145-160`.

**What's wrong:**
- During the first Connect, which can take 2.5–4 s, `Hub.Server` is the default, with `Mode = Simulated`. The page shows the amber **SIMULATED** badge and "No server: a model of one replica · ·on an RTX 3070 · tokens, metrics and GPU numbers all come from the model", with an empty model and nothing simulated yet.
- On a reconnect from Live, it keeps the old **LIVE** badge and model after the poller has been torn down.

**Evidence:** `shots/app-1100x720.png` (the real app, headless, during its first probe).

**Fix:** at `ConnectAsync:85`, set a full state:
```csharp
Hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Endpoint = Endpoint, Connected = false, Message = … }
```
Then add a `Connecting` flag to `ServerInfo`, and have the painter draw a neutral "CONNECTING" badge and the line "Looking for a server at …". This may overlap with your messaging work.

### O-12 · minor · Low contrast: `Dim` text and `Line`/`GridLine` outlines

**Where:** `Rendering/Palette.cs:12`, `:15`, `:35`. `Palette.Dim` has 34 uses in `ObservatoryPainter.cs`, most at 10.5 px: the lane header, the Docker/WSL/driver lines, "server says … ago", "preemptions 0", "last prefill …", card hints, "no other clients seen". `Palette.Line` is used for the empty batch-slot outlines, the queue box, the KV meter track and the memory-bar outline. `GridLine` is the sparkline baselines.

**What's wrong:** computed WCAG ratios:

| Colour | Use | Ratio on the backgrounds | Needed |
|---|---|---|---|
| `Dim` #6f7b69 | small informative text | 3.70 (lit slab #17220f) to 4.36 (Bg) | 4.5:1 |
| `Line` #2a3622 | slot outlines (the capacity picture) | 1.30–1.53 | 3:1 for meaningful graphics |
| `GridLine` #2b3326 | sparkline baselines | 1.26–1.48 | 3:1 |

**Fix:**
- `Dim = #838f7c`: 4.86:1 at worst, still clearly dimmer than `Soft`.
- Add `Palette.Outline = #607354` (3.21:1 at worst) for slot outlines, the queue box, the KV meter track and the sparkline baseline, and keep `Line` for panel borders only.

### O-13 · minor · A stale GPU sample survives a mode switch, or nvidia-smi exiting

**Where:** `ObservatoryController.cs:100-125` (`StartLive` doesn't clear `Hub.Gpu`); `Sources/NvidiaSmi.cs:47`; `Rendering/ObservatoryPainter.cs:871-875` (`GpuStatus` is shown only when `g is null`).

**What's wrong:**
- Switching Simulated → Live without nvidia-smi leaves the simulated card on a Live page: the R13 probe gave `mode=Live gpu=NVIDIA GeForce RTX 3070 simulated=True gpuStatus=simulated GPU (no nvidia-smi)`. The page draws "RTX 3070 (simulated)" with simulated memory, utilisation and power.
- If nvidia-smi exits mid-session, `GpuStatus` becomes "nvidia-smi stopped", but the last sample stays on screen as if it were live.

**Fix:**
- In `StartLive`, call `Hub.SetGpu(null)` (make the parameter nullable) and set `Hub.GpuStatus = "nvidia-smi starting…"`.
- In `DrawGpu`, treat `hub.Now - g.At > 2.0` as stale: draw the values in `Palette.Dim` with "(stale: " + `GpuStatus` + ")".

### O-14 · minor (teaching) · "GPU utilisation" is nvidia-smi's "a kernel was running", not compute use

**Where:** `Rendering/ObservatoryPainter.cs:878`, `:1243`; `Model/StackLayers.cs:34-35`.

**What's wrong:**
- `utilization.gpu` is the share of the sample period in which *at least one kernel* was executing.
- A decode-bound 0.6B model shows close to 100% while the SMs mostly wait on memory.
- Next to a "decode is bandwidth-bound" lesson, the bare label "GPU utilisation 56%" invites the classic wrong reading. It is a classic misreading.

**Fix:**
- Label it "GPU busy (a kernel running)".
- Add to the GPU hover: "nvidia-smi's utilization = time with ≥1 kernel running, not how much of the GPU it uses; decode at 100% busy can still be mostly waiting for memory. The bandwidth floor (weights ÷ 448 GB/s) is the number that matters."

### O-15 · minor (teaching) · The tool step's time is a fixed 600 ms sleep, shown as measured CPU time

**Where:** `Agent/DemoAgent.cs:14`, `:37`; `Rendering/ObservatoryPainter.cs:336` ("tool on CPU · 610 ms"), `:593-595`.

**What's wrong:**
- The tool itself takes microseconds; the 600 ms is `Task.Delay`.
- With one agent, the split reads "tool 51%", and the insight concludes "The tool dominates: the GPU does nothing for an agent while its tool runs." That conclusion comes from an invented number (`r2-829x558-1agent.png`).

**Fix:**
- Show "tool · 600 ms demo pause" in the lane, the waterfall and the split legend, using `Options.Agent.ToolDelay`.
- When the tool share wins, say "the tool step here is a fixed 600 ms pause, standing in for a real tool call".
- Put `"tool_delay_ms": 600` in the trace.

### O-16 · minor · Leaving the page cancels the run and forgets the chosen mode

**Where:** `Controls/ObservatoryView.cs:185-208`; `ObservatoryController.cs:209-213`.

**What's wrong:** `OnDetachedFromVisualTree` calls `Suspend()`, which cancels running agents. Re-attaching calls `Connect(Options.Mode)`, and `Options.Mode` is `null` from `MainWindow`. So:
- a 16-agent run stops if you glance at a lab;
- coming back re-probes and picks Live or Simulated by itself, overriding an explicit "Simulated" while a server is up, or an explicit "Live";
- the sparkline history is wiped (`ResetServerSeries`).

**Fix:**
- Remember the last explicit choice (`_mode = mode ?? _mode` in `Connect`) and use `Connect(_mode ?? Options.Mode)` on attach.
- On detach, keep a running batch going: stop only the poller and nvidia-smi, or show "the run was stopped because you left Observe".

### O-17 · minor (in-progress code) · New `async` click handlers can crash the app

**Where:** `Controls/ObservatoryView.cs:126` (`_srvStop.Click += async …`) and `:128` (`_srvCheck.Click += async …`).

**What's wrong:**
- These are `async void` lambdas without `try/catch`.
- `LabServer.CheckAsync` → `WslRunner.Capture` can throw: `Win32Exception` if `wsl.exe` can't start, `IOException` writing stdin to a bash that already exited.
- There is no `Dispatcher.UIThread.UnhandledException` handler anywhere in `src` (grep), so such an exception takes the app down.
- The automatic path (`CheckServer`) already catches; the buttons don't.

**Fix:** route both buttons through one helper:
```csharp
async void Guard(Func<Task> action, string what)
{
    try { await action(); }
    catch (Exception ex) when (ex is not OutOfMemoryException) { _note = $"Couldn't {what}: {ex.Message}"; }
    if (!_disposed) Refresh();
}
```

### O-18 · minor (tool) · `fake_vllm.py` miscounts aborts on Windows and closes every connection

**Where:** `tools/observe/fake_vllm.py:269`, `:140` (`Handler`), `:283`.

**What's wrong:**
- On Windows, a client that disconnects mid-stream raises `ConnectionAbortedError` (WinError 10053), which the `except (BrokenPipeError, ConnectionResetError)` misses. The thread prints a traceback and `request_success{finished_reason="abort"}` never increments: the R12 probe printed four tracebacks.
- `BaseHTTPRequestHandler` speaks HTTP/1.0, so every `/metrics` poll and every probe GET is a new TCP connection. Real vLLM (uvicorn) keeps them alive, and this magnifies O-7.
- It binds 127.0.0.1 only, while the page defaults to `localhost`.

**Fix:**
- `except (BrokenPipeError, ConnectionResetError, ConnectionAbortedError):`
- `protocol_version = "HTTP/1.1"` on `Handler`, with `self.close_connection = True` at the start of `stream()`, since SSE has no Content-Length.
- A `--host` option (default `127.0.0.1`), and a docstring note to point Observe at `http://127.0.0.1:<port>`.

---

## Checked and fine (not findings)

- **Stop in Live closes the HTTP streams at once.** The fake's `running` dropped to 0 and `generation_tokens` stopped within 300 ms (R12). There is no 2 s response drain.
- **No false "other client" detection.** 16 of our agents against the fake, with 6 slots and a queue, never set `External.Active` (R14).
- **vLLM 0.19.1 facts.** These match your listed facts: `kv_cache_usage_perc` as a fraction (×100 once), `ModelMatches` on the HF cache folder, the `cache_config_info` labels, counters read without the `_created` series, histograms subtracted per window with a reset guard, `inter_token_latency_seconds` with the old name only as a fallback, and `/version` plus `owned_by: vllm` detection.
- **Client-side ITL.** The waterfall's (last − first) ÷ (tokens − 1) is the right definition: TTFT is excluded.
- **Simulator prefix-cache accounting.** It matches V1: tokens are queried at every admission, including after a preemption, and freed cached blocks count as free in KV usage.

## Evidence files (scratch copy only)

- Probes: (a scratch folder outside the repo), `ReviewProbeTests2.cs` … `ReviewProbeTests5.cs`
- Renders: (a scratch folder outside the repo) (`app-1100x720.png`, `r1-829x558-*.png`, `r1-1429x893-*.png`, `r2-829x558-1agent.png`, `r3-after-stop.png`, `r5-server-died.png`, `r5b-rerun-dead-server.png`)

## Resolution

Fixed in the code on 2026-12-28; build 0 warnings, 0 errors; all tests pass (Observatory 87 + 1 skipped without `OBSERVE_LIVE`, InferenceSizer 60). New tests: `LayoutTests.cs`, `ReviewFixTests.cs`, two in `LiveHttpTests.cs`; `OtherSizesKeepTheirLayout` now renders 829x558 and 1429x893 and checks the rectangle invariants.

- **O-1 fixed.** `ObservatoryLayout` budgets the left column top-down (transcript to 2 lines, then compact waterfall/split, then transcript hidden with a note in the lane header, then a "+N more: x waiting, y streaming" row; `LaneAt` sees drawn lanes only). On the right the engine and GPU slabs keep 118/84 px (pass-through slabs shrink to one line, 16 px at worst), the label zone floors at 140 px with short layer labels, the queue at 56 px, and the batch is 16x2 or 8x4 slots per layout (`SlotCount` = 32). GPU gauges move with the slab and fold power into the busy line when short; the memory legend lists KV first, wraps and stops at the slab edge; cards measure the value first and fall back to short titles; the title legend, KV caption, queue caption, transcript hint and waterfall summaries pick the longest text that fits. Checked at 829x538, 829x558, 1429x893, 1700x1020 (idle, 1 agent, 16 agents, hover) and by `LayoutTests` at 7 sizes (829x538 to 2400x1300) x 4 lane counts. The review's "label inside the slab below 560 px" idea was not needed.
- **O-2 fixed.** `SimulatedBackend.StreamAsync` completes the channel when the token is cancelled and aborts the request in a `finally`; `StopCancelsTheAgents` passes 6/6 in isolation (was 0/6).
- **O-3 fixed.** `OpenAiBackend.CheckEndpoint` validates before any state change: Live with a bad address throws `ArgumentException` and the view only shows the message, keeping what runs; Simulated ignores a bad address; `ServerProbe` returns "not a valid address" instead of throwing.
- **O-4 fixed.** `ConnectAsync` carries a generation and a cancellable token; `Suspend` and `Dispose` bump it and cancel the probe, so nothing starts afterwards (tests for both). nvidia-smi joins a kill-on-close job object (`Sources/ChildProcessJob.cs`), and `ReadDriverVersion` reads asynchronously with a 5 s deadline.
- **O-5 fixed.** `MetricsPoller` counts polls with no answer (refused, reset, or nothing within the deadline): after 2 the server is OFFLINE (red badge, red banner line, dark stack, "server not answering" in the engine), Run agents is disabled with that message, and the next answer goes back to LIVE by itself. This covers any server; the Local server bar's own switch to the simulator for the app's server is unchanged. Failed calls say "the server is not answering (connection refused)" or "the server closed the connection (did it stop?)".
- **O-6 fixed.** `ServerInfo.InContainer` (`Options.ServerInContainer ?? IsNim`, false in the simulator); the Docker slab is hatched as bypassed with "bypassed: in these labs vLLM runs from ~/.venvs/vllm straight in WSL; only a NIM runs in Docker" (shorter forms when narrow) and a hover note; its activity stays 0, and particles and wires are clipped out of bypassed slabs (a faint dashed wire shows the path skipping them).
- **O-7 fixed.** `NormaliseEndpoint` rewrites `localhost` to `127.0.0.1`; defaults (`ObservatoryOptions`, `LabServer.Endpoint`, the view's placeholder) use `http://127.0.0.1:{port}`. All Observe HTTP goes through `ObserveHttp`: a 3 s connect timeout of its own, and each request's read deadline starts once connected; `/version` and `/v1/metadata` wait 2.5 s.
- **O-8 fixed.** Stopping or failing a call records the part that ran (queue + prefill, decode, tool) as spans with `Cut = true`; lanes and the waterfall draw them dimmer with an end tick and "(cut)", and the trace marks them.
- **O-9 fixed.** Idle windows are gaps (NaN) in the TTFT and prefix-hit sparklines; the lifetime hit-rate fallback is gone; the headlines keep the last value with its time, in a softer colour with "last value, N s ago"; the engine's ITL is the current window's only; single points draw as dots.
- **O-10 fixed.** The card is "TTFT mean (server)": the exact window mean (sum ÷ count); the p50 is shown only as its bucket ("p50 in the 100–250 ms bucket"). Help text says it is measured from the request reaching the engine, and that the waterfall's "client TTFT (queue + prefill + HTTP)" is longer.
- **O-11 fixed.** `ConnectAsync` sets a full Live `ServerInfo` with `Connecting = true` before probing; the banner shows a neutral CONNECTING badge and "Looking for a server at …".
- **O-12 fixed.** `Palette.Dim` is #838f7c; new `Palette.Outline` (#607354) for slot outlines, the queue box, meter tracks, the memory bar and chart baselines; `Line` stays for panel borders.
- **O-13 fixed.** `StartLive`/`StartSimulated` clear the GPU sample and set an honest `GpuStatus`; a sample older than 2 s is drawn dimmed as "stale (N s old): <status>".
- **O-14 fixed.** "GPU busy (a kernel running)", and the GPU hover explains nvidia-smi's utilization and points at the bandwidth floor.
- **O-15 fixed.** Lanes say "tool (600 ms demo pause)", the waterfall "tool · 600 ms demo pause", the split "tool (600 ms demo pause)", and when the tool wins: "The tool wins only because its step is a fixed 600 ms demo pause, standing in for a real tool call." The trace has `tool_delay_ms`.
- **O-16 fixed.** Detaching pauses only the poller, nvidia-smi and the simulated GPU sampler (`Suspend`); the backend and a running batch keep going and `Resume` restarts the sources on attach. If nothing is up, attach connects in the mode last asked for (`_mode`), not the options' default.
- **O-17 fixed.** The async buttons (Stop server, Check again, and the automatic check) go through one `Guard` helper that turns an exception into a status note. The host's `App` handles `Dispatcher.UIThread.UnhandledException`: it logs to the trace and `runs/app-errors.log`, marks it handled and shows a small message window.
- **O-18 fixed.** `fake_vllm.py` counts `ConnectionAbortedError` as an abort, speaks HTTP/1.1 keep-alive (reads every POST body first; a stream sends `Connection: close`), and has `--host` (default 127.0.0.1) and a note to use `http://127.0.0.1:<port>`.

## Later rounds

Round 25 reviewed Observe again with the rest of the repository; its findings (R25-O1, the decode floor for a model other
than the 0.6B, and the lows) are logged with the others in [guide-review.md](guide-review.md#round-25-the-whole-repository).
