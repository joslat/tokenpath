using System.Diagnostics;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Replay;

namespace InferenceLabs.Observatory.Tests;

/// <summary>The hub's clock, recording a session, and playing it back (slowly, with the recorded durations).</summary>
public class ReplayTests
{
    internal static string TempFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "observe-tests", "replay", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    internal static ObservatoryOptions Sim(string sessions, int toolMs = 80, string? content = null) => new()
    {
        Mode = ObservatoryMode.Simulated,
        UseNvidiaSmi = false,
        TraceFolder = null,
        SessionsFolder = sessions,
        ContentFolder = content,
        Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(toolMs) },
    };

    /// <summary>One agent, two calls and a tool, 0.41 s long; ids 1000 and 1001 as the recording hub named them.</summary>
    internal const string OneAgentSession = """
        {"kind":"inference-labs.observe.session","format":1,"app":"test","recorded_at":"2026-12-28T20:10:00Z","mode":"Live","model":"Qwen/Qwen3-0.6B","server":"vLLM 0.19.1","gpu":"NVIDIA GeForce RTX 3070","agents":1,"batches":1,"duration_s":0.41,"events":14}
        {"t":0,"e":"server","mode":"Live","endpoint":"http://127.0.0.1:8000","model":"Qwen/Qwen3-0.6B","kind":"vLLM","version":"0.19.1","nim":false,"container":false,"connected":true,"message":"Found vLLM 0.19.1.","metrics_path":"/metrics","metrics_status":"polling /metrics every 500 ms"}
        {"t":0,"e":"tool_pause","ms":100}
        {"t":0.05,"e":"batch","agents":1}
        {"t":0.06,"e":"call","id":1000,"agent":0,"step":"plan","prompt":1400,"max":80}
        {"t":0.16,"e":"tok","id":1000,"text":"Hello"}
        {"t":0.20,"e":"tok","id":1000,"text":" world"}
        {"t":0.21,"e":"done","id":1000,"usage":{"prompt":1400,"completion":2,"cached":0},"text":"Hello world"}
        {"t":0.21,"e":"tool","agent":0}
        {"t":0.31,"e":"tool_done","agent":0,"result":"kv_and_decode_floor: ok"}
        {"t":0.31,"e":"call","id":1001,"agent":0,"step":"answer","prompt":1500,"max":160}
        {"t":0.35,"e":"tok","id":1001,"text":"Done"}
        {"t":0.40,"e":"done","id":1001,"usage":{"prompt":1500,"completion":1,"cached":1400},"text":"Done"}
        {"t":0.40,"e":"agent_done","agent":0,"status":"done","error":null}
        {"t":0.41,"e":"end_batch"}
        """;

    internal static string WriteSession(string folder, string text, string name = "session.jsonl")
    {
        string path = Path.Combine(folder, name);
        File.WriteAllText(path, text.ReplaceLineEndings("\n"));
        return path;
    }

    /// <summary>What a run looks like, to compare a recording with its replay.</summary>
    internal sealed record LaneShape(LaneStatus Status, (AgentStep Step, SpanKind Kind, double Duration, int Tokens)[] Spans, double Total, string Answer);

    internal static LaneShape[] Shape(ObservatoryHub hub)
    {
        lock (hub.Sync)
            return hub.Lanes.Select(l => new LaneShape(l.Status,
                l.Spans.Select(s => (s.Step, s.Kind, s.Duration, s.Tokens)).ToArray(),
                (l.FinishedAt ?? double.NaN) - l.StartedAt, l.Answer)).ToArray();
    }

    /// <summary>A session file stores times to the microsecond, so each end of a span is off by up to half of one and a
    /// duration by up to 1 µs, plus floating-point noise. 2 µs is that bound with room; a real replay error is far larger.</summary>
    internal const double FileRounding = 2e-6;

    internal static void AssertSameRun(LaneShape[] recorded, LaneShape[] replayed, double tolerance)
    {
        Assert.Equal(recorded.Length, replayed.Length);
        for (int i = 0; i < recorded.Length; i++)
        {
            var a = recorded[i];
            var b = replayed[i];
            Assert.Equal(a.Status, b.Status);
            Assert.Equal(a.Spans.Select(s => (s.Step, s.Kind, s.Tokens)), b.Spans.Select(s => (s.Step, s.Kind, s.Tokens)));
            for (int k = 0; k < a.Spans.Length; k++)
                Assert.True(Math.Abs(a.Spans[k].Duration - b.Spans[k].Duration) <= tolerance,
                    $"agent {i + 1} span {k} ({a.Spans[k].Kind}): recorded {a.Spans[k].Duration:0.0000} s, replayed {b.Spans[k].Duration:0.0000} s (off by {Math.Abs(a.Spans[k].Duration - b.Spans[k].Duration):E3})");
            Assert.True(Math.Abs(a.Total - b.Total) <= tolerance, $"agent {i + 1}: done in {a.Total:0.000} s, replayed {b.Total:0.000} s");
            Assert.Equal(a.Answer, b.Answer);
        }
    }

    // ---- the clock ----

    [Fact]
    public void TheClockRunsAtItsSpeedAndStandsStillWhenPaused()
    {
        double wall = 10;
        var clock = new HubClock(() => wall);
        Assert.Equal(0, clock.Now, 9);
        wall = 11;
        Assert.Equal(1, clock.Now, 9);                     // real time by default
        Assert.Equal(1, clock.Rate);

        clock.Speed = 0.25;
        Assert.Equal(1, clock.Now, 9);                     // changing speed never jumps
        wall = 15;
        Assert.Equal(2, clock.Now, 9);                     // four wall seconds, one hub second

        clock.Paused = true;
        Assert.Equal(0, clock.Rate);
        wall = 100;
        Assert.Equal(2, clock.Now, 9);                     // paused: stands still
        clock.Paused = false;
        Assert.Equal(2, clock.Now, 9);
        wall = 104;
        Assert.Equal(3, clock.Now, 9);                     // resumes at the speed it had

        clock.RealTime();
        wall = 105;
        Assert.Equal(4, clock.Now, 9);
        clock.Speed = 1000;
        Assert.Equal(HubClock.MaxSpeed, clock.Speed);
        clock.Speed = 0;
        Assert.Equal(HubClock.MinSpeed, clock.Speed);      // a speed of 0 is a pause, not a speed
    }

    [Fact]
    public void AHubRunsInRealTimeByDefault()
    {
        var hub = new ObservatoryHub();
        Assert.Equal(1, hub.Clock.Speed);
        Assert.False(hub.Clock.Paused);
        double a = hub.Now;
        Thread.Sleep(30);
        Assert.InRange(hub.Now - a, 0.02, 1);
    }

    // ---- reading session files ----

    [Fact]
    public void MalformedLinesAreSkippedWithAReason()
    {
        string folder = TempFolder();
        string text = OneAgentSession + """

            this is not json
            {"t":1.0,"e":"warp","id":3}
            {"e":"tok","id":1000,"text":"no time"}
            {"t":1.1,"e":"call","agent":0,"step":"plan"}
            {"t":1.2,"e":"agent_done","agent":0,"status":"dancing"}
            [1,2,3]

            """;
        var session = ObserveSession.Load(WriteSession(folder, text));
        Assert.Equal(14, session.Events.Count);
        Assert.Equal(6, session.Skipped.Count);
        var reasons = session.Skipped.ToDictionary(s => s.Line, s => s.Reason);
        Assert.Contains("warp", reasons[17]);
        Assert.Contains("\"t\"", reasons[18]);
        Assert.Contains("\"id\"", reasons[19]);
        Assert.Contains("dancing", reasons[20]);
        Assert.Contains("object", reasons[21]);
        Assert.True(reasons.ContainsKey(16));               // the line that isn't JSON at all
        Assert.Equal(ObservatoryMode.Live, session.Header.Mode);
        Assert.Equal("NVIDIA GeForce RTX 3070", session.Header.Gpu);
        Assert.Contains("live · 1 agent · Qwen3-0.6B", session.Header.Describe());
    }

    [Fact]
    public void AFileThatIsNotASessionSaysSo()
    {
        string folder = TempFolder();
        var e = Assert.Throws<InvalidDataException>(() => ObserveSession.Load(WriteSession(folder, "{\"kind\":\"something else\"}\n")));
        Assert.Contains("Not an Observe session", e.Message);
        var newer = Assert.Throws<InvalidDataException>(() => ObserveSession.Load(WriteSession(folder, "{\"kind\":\"inference-labs.observe.session\",\"format\":9}\n", "newer.jsonl")));
        Assert.Contains("format 9", newer.Message);
        Assert.Null(ObserveSession.ReadHeader(WriteSession(folder, "", "empty.jsonl")));
    }

    [Fact]
    public void TheScrubberDropsPathsCredentialsAndKeys()
    {
        string dirty = @"failed at C:\Users\someone\models\x.bin and /home/someone/.cache with http://user:secret@10.0.0.2:8000/v1?api_key=abc123 Bearer nvapi-ABCDEF123 hf_abcdefghijklmnop";
        string clean = Scrub.Text(dirty);
        Assert.DoesNotContain("someone", clean);
        Assert.DoesNotContain("secret", clean);
        Assert.DoesNotContain("abc123", clean);
        Assert.DoesNotContain("nvapi-", clean);
        Assert.DoesNotContain("hf_abc", clean);
        Assert.Contains("10.0.0.2:8000", clean);
        Assert.Equal("polling /metrics every 500 ms", Scrub.Text("polling /metrics every 500 ms"));
        Assert.Equal("The server at http://127.0.0.1:8000 is answering again.", Scrub.Text("The server at http://127.0.0.1:8000 is answering again."));
        Assert.Equal("http://10.0.0.2:8000", Scrub.Endpoint("http://user:secret@10.0.0.2:8000/v1?key=x"));
    }

    // ---- playing back ----

    [Fact]
    public async Task ASlowReplayKeepsTheRecordedDurations()
    {
        var ct = TestContext.Current.CancellationToken;
        var session = ObserveSession.Load(WriteSession(TempFolder(), OneAgentSession));
        var hub = new ObservatoryHub();
        using var player = new SessionPlayer(hub, session, speed: 0.5);
        Assert.Equal(0, player.Start, 9);
        Assert.Equal(0.41, player.Duration, 9);
        var wall = Stopwatch.StartNew();
        player.Begin();
        Assert.Equal(ObservatoryMode.Replay, hub.Server.Mode);
        Assert.Equal(ObservatoryMode.Live, hub.Server.RecordedMode);
        Assert.Equal(ObservatoryMode.Live, hub.Server.Source);
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        // Half speed: 0.41 recorded seconds take about 0.82 s of wall time.
        Assert.InRange(wall.Elapsed.TotalSeconds, 0.75, 3);
        Assert.True(player.Ended);
        Assert.True(hub.Clock.Paused);                     // the last frame holds
        Assert.True(hub.Replay!.Ended);

        var lane = Assert.Single(Shape(hub));
        Assert.Equal(LaneStatus.Done, lane.Status);
        double[] want = [0.10, 0.04, 0.10, 0.04, 0.0];
        Assert.Equal(want.Length, lane.Spans.Length);
        for (int i = 0; i < want.Length; i++) Assert.Equal(want[i], lane.Spans[i].Duration, 6);
        Assert.Equal(0.35, lane.Total, 6);                 // "done in 0.35 s", as recorded
        Assert.Equal("Done", lane.Answer);
        Assert.Equal(TimeSpan.FromMilliseconds(100), hub.ToolPause);
        lock (hub.Sync) Assert.Equal(1400, hub.Lanes[0].Spans[3].CachedTokens);
    }

    [Fact]
    public async Task The_hub_is_ready_for_the_narration_before_the_first_event_plays()
    {
        // Observe resets its narration in Begin's callback. If the player's thread could apply the run's start
        // before it, "A run starts" would never fire, as happened on a slow CI runner.
        var ct = TestContext.Current.CancellationToken;
        var session = ObserveSession.Load(WriteSession(TempFolder(), OneAgentSession));
        var hub = new ObservatoryHub();
        using var player = new SessionPlayer(hub, session, speed: 4);
        int batchSeen = -1;
        bool replaying = false;
        player.Begin(() =>
        {
            Thread.Sleep(300);                             // a slow machine; the recorded run starts 0.05 s in
            batchSeen = hub.BatchId;
            replaying = hub.Server.Mode == ObservatoryMode.Replay;
        });
        Assert.True(replaying);                            // the hub was already set up for the replay
        Assert.Equal(0, batchSeen);                        // and nothing had played yet
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(1, hub.BatchId);
    }

    [Fact]
    public async Task RequestIdsAreRemappedAndStrayOnesIgnored()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new ObservatoryHub();
        hub.BeginBatch(1);
        for (int i = 0; i < 5; i++) hub.CallStarted(0, AgentStep.Plan, 10, 10);   // this hub already used ids 1 to 5
        while (hub.Events.TryDequeue(out _)) { }
        string text = OneAgentSession + "\n{\"t\":0.38,\"e\":\"tok\",\"id\":999,\"text\":\"stray\"}\n";
        var session = ObserveSession.Load(WriteSession(TempFolder(), text));
        using var player = new SessionPlayer(hub, session, speed: 4);
        player.Begin();
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);

        Assert.Equal(1, player.Ignored);                   // the token for a request that never started
        var sent = hub.Events.Where(e => e.Kind == VisualEventKind.RequestSent).Select(e => e.RequestId).ToList();
        Assert.Equal(2, sent.Count);
        Assert.DoesNotContain(1000L, sent);
        Assert.DoesNotContain(1001L, sent);
        Assert.True(sent.All(id => id > 5));               // new ids from the hub's own counter
        var tokenIds = hub.Events.Where(e => e.Kind == VisualEventKind.Tokens).Select(e => e.RequestId).Distinct().ToList();
        Assert.Equal(sent, tokenIds);                      // tokens follow their request's new id
        var lane = Assert.Single(Shape(hub));
        Assert.Equal(5, lane.Spans.Length);
        Assert.Equal(LaneStatus.Done, lane.Status);
        lock (hub.Sync) Assert.Equal("PLAN  Hello world\nTOOL  kv_and_decode_floor: ok\nANSWER  Done", hub.Lanes[0].Transcript.ToString());
    }

    [Fact]
    public async Task WhileReplayingNoOtherSourceCanWrite()
    {
        var ct = TestContext.Current.CancellationToken;
        var hub = new ObservatoryHub();
        var session = ObserveSession.Load(WriteSession(TempFolder(), OneAgentSession));
        using var player = new SessionPlayer(hub, session, speed: 0.5);
        player.Begin();
        // A source that is still stopping (nvidia-smi's last line, a poll in flight) is dropped.
        hub.SetGpu(new GpuSample("live card", 99, 1, 2, 3, 4, hub.Now));
        hub.GpuStatus = "nvidia-smi stopped";
        hub.Server = hub.Server with { Message = "a stray live message" };
        Assert.Equal(0, hub.CallStarted(0, AgentStep.Plan, 1, 1));
        Assert.Null(hub.Gpu);
        Assert.NotEqual("nvidia-smi stopped", hub.GpuStatus);
        Assert.NotEqual("a stray live message", hub.Server.Message);
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        hub.EndReplay();
        Assert.False(hub.Clock.Paused);
        Assert.Equal(1, hub.Clock.Speed);
        hub.GpuStatus = "nvidia-smi every 500 ms";        // after the replay, sources write again
        Assert.Equal("nvidia-smi every 500 ms", hub.GpuStatus);
    }

    [Fact]
    public async Task RecordThenReplayASimulatedRunGivesTheSameRun()
    {
        var ct = TestContext.Current.CancellationToken;
        string sessions = TempFolder();
        string path;
        LaneShape[] recorded;
        using (var c = new ObservatoryController(Sim(sessions)))
        {
            await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
            await Task.Delay(700, ct);                     // a metrics poll or two before the run
            c.StartRecording();
            Assert.True(c.IsRecording);
            Assert.NotNull(c.Hub.RecordingSince);
            await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
            await Task.Delay(600, ct);                     // the last poll after the run
            path = c.StopRecording()!;
            Assert.False(c.IsRecording);
            Assert.Null(c.StopRecording());                // nothing more to save
            recorded = Shape(c.Hub);
        }
        Assert.Equal(sessions, Path.GetDirectoryName(path));
        Assert.Matches(@"^\d{8}-\d{6}(-\d+)?\.jsonl$", Path.GetFileName(path));
        string text = await File.ReadAllTextAsync(path, ct);
        Assert.DoesNotContain(Path.GetTempPath().TrimEnd('\\'), text);   // no file paths
        Assert.DoesNotContain(@":\\", text);

        var session = ObserveSession.Load(path);
        Assert.Empty(session.Skipped);
        Assert.Equal(ObservatoryMode.Simulated, session.Header.Mode);
        Assert.Equal(4, session.Header.Agents);
        Assert.Equal(1, session.Header.Batches);
        Assert.Equal("simulated vLLM", session.Header.Server);
        Assert.Equal("NVIDIA GeForce RTX 3070", session.Header.Gpu);
        Assert.Contains(session.Events, e => e is MetricsEvent);
        Assert.Contains(session.Events, e => e is GpuEvent { Sample.Simulated: true });

        // Replayed on a fresh controller: the simulator never starts, every source stays off.
        using var r = new ObservatoryController(Sim(TempFolder()));
        r.NarrateReplay = false;                           // no cards that wait for a click
        await r.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        await r.StartReplayAsync(path, speed: 4, ct);
        Assert.True(r.ReplayActive);
        Assert.Null(r.Simulator);
        Assert.False(r.HasBackend);
        Assert.Equal(ObservatoryMode.Replay, r.Mode);
        Assert.Equal(ObservatoryMode.Simulated, r.Hub.Server.RecordedMode);
        Assert.Throws<InvalidOperationException>(r.StartRecording);     // a replay is not recorded
        Assert.Same(Task.CompletedTask, r.RunAgentsAsync(4));         // nor runs agents
        await r.Player!.Completion.WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.False(r.IsReplaying);
        Assert.True(r.ReplayActive);                       // holding the last frame
        AssertSameRun(recorded, Shape(r.Hub), tolerance: FileRounding);
        Assert.NotNull(r.Hub.Metrics);
        Assert.NotNull(r.Hub.Gpu);

        // Live or Simulated leaves the replay.
        await r.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.False(r.ReplayActive);
        Assert.Equal(ObservatoryMode.Simulated, r.Mode);
        Assert.Equal(1, r.Hub.Clock.Speed);
        Assert.False(r.Hub.Clock.Paused);
        Assert.NotNull(r.Simulator);
    }

    /// <summary>
    /// Two replicas behind a KV-aware router, recorded and replayed: the server line names them, every call's route is
    /// in the file, the metrics keep a series per engine, and the replay draws the same run on the same replicas.
    /// </summary>
    [Fact]
    public async Task ARunOnTwoReplicasIsRecordedWithItsRoutesAndReplaysOnTheSameReplicas()
    {
        var ct = TestContext.Current.CancellationToken;
        string sessions = TempFolder();
        string path;
        LaneShape[] recorded;
        (int? Replica, int Used)[] routes;
        using (var c = new ObservatoryController(Sim(sessions)))
        {
            c.SelectSimulatedReplicas(2, Simulation.SimRouting.KvAware);
            await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
            await Task.Delay(700, ct);
            c.StartRecording();
            await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
            await Task.Delay(600, ct);
            path = c.StopRecording()!;
            recorded = Shape(c.Hub);
            lock (c.Hub.Sync) routes = c.Hub.Lanes.Select(l => (l.Replica, l.ReplicasUsed)).ToArray();
        }
        Assert.All(routes, r => Assert.NotNull(r.Replica));
        string text = await File.ReadAllTextAsync(path, ct);
        Assert.Contains("\"replicas\":2", text);
        Assert.Contains("\"routing\":\"kv-aware\"", text);
        Assert.Contains("\"engines\":[", text);

        var session = ObserveSession.Load(path);
        Assert.Empty(session.Skipped);
        Assert.Equal(8, session.Events.OfType<RouteEvent>().Count());           // 4 agents, two calls each
        Assert.Contains(session.Events, e => e is ServerEvent { Server: { Replicas: 2, Routing: "kv-aware" } });
        Assert.Contains(session.Events, e => e is MetricsEvent { Snapshot.Engines.Count: 2 });

        using var r = new ObservatoryController(Sim(TempFolder()));
        r.NarrateReplay = false;
        await r.StartReplayAsync(path, speed: 4, ct);
        Assert.Equal(2, r.Hub.Server.Replicas);
        Assert.Equal("kv-aware", r.Hub.Server.Routing);
        await r.Player!.Completion.WaitAsync(TimeSpan.FromSeconds(30), ct);
        AssertSameRun(recorded, Shape(r.Hub), tolerance: FileRounding);
        lock (r.Hub.Sync) Assert.Equal(routes, r.Hub.Lanes.Select(l => (l.Replica, l.ReplicasUsed)).ToArray());
        Assert.Equal(2, r.Hub.Metrics!.Engines!.Count);
    }

    /// <summary>A session from before replicas existed still loads and plays as one engine: nothing in it changes meaning.</summary>
    [Fact]
    public async Task AnOldOneEngineSessionStillLoadsAsOneEngine()
    {
        var ct = TestContext.Current.CancellationToken;
        var session = ObserveSession.Load(WriteSession(TempFolder(), OneAgentSession + """

            {"t":0.42,"e":"metrics","m":{"at":0.42,"path":"/metrics","running":1,"waiting":0,"kv":0.1,"pq":1400,"ph":0,"found":["num_requests_running"]}}
            """));
        Assert.Empty(session.Skipped);
        var server = Assert.Single(session.Events.OfType<ServerEvent>()).Server;
        Assert.Equal((1, (string?)null), (server.Replicas, server.Routing));
        Assert.Null(Assert.Single(session.Events.OfType<MetricsEvent>()).Snapshot.Engines);
        Assert.Empty(session.Events.OfType<RouteEvent>());

        var hub = new ObservatoryHub();
        using var player = new SessionPlayer(hub, session, speed: 8);
        player.Begin();
        Assert.Equal(1, hub.Server.Replicas);
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        var lane = Assert.Single(Shape(hub));
        Assert.Equal(LaneStatus.Done, lane.Status);
        lock (hub.Sync) Assert.Null(hub.Lanes[0].Replica);

        // Written back out, one engine adds no new keys: the file reads as it did.
        string again = SessionJson.WriteEvent(new ServerEvent(0, server), 0);
        Assert.DoesNotContain("replicas", again);
        Assert.DoesNotContain("routing", again);
    }

    [Fact]
    public async Task AnIdleLeadInIsSkipped()
    {
        var ct = TestContext.Current.CancellationToken;
        // The recording started 6 s before Run agents: the replay starts a second before the run.
        string text = OneAgentSession.Replace("\"t\":0.", "\"t\":6.", StringComparison.Ordinal);   // the server line stays at 0
        var session = ObserveSession.Load(WriteSession(TempFolder(), text));
        var hub = new ObservatoryHub();
        using var player = new SessionPlayer(hub, session, speed: 8);
        Assert.Equal(5.05, player.Start, 6);
        Assert.Equal(6.41 - 5.05, player.Duration, 6);
        player.Begin();
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(LaneStatus.Done, Assert.Single(Shape(hub)).Status);
    }

    [Fact]
    public async Task ARecordingInLiveModeReplays()
    {
        var ct = TestContext.Current.CancellationToken;
        using var server = LiveHttpTests.FakeServer.Start("--itl-ms", "3");
        string sessions = TempFolder();
        string path;
        LaneShape[] recorded;
        using (var c = new ObservatoryController(new ObservatoryOptions
        {
            Endpoint = server.Endpoint,
            Mode = ObservatoryMode.Live,
            UseNvidiaSmi = false,
            SessionsFolder = sessions,
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(50) },
        }))
        {
            await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
            Assert.Equal(ObservatoryMode.Live, c.Mode);
            for (int i = 0; i < 40 && c.Hub.Metrics is null; i++) await Task.Delay(50, ct);
            c.StartRecording();
            await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(60), ct);
            await Task.Delay(700, ct);
            path = c.StopRecording()!;
            recorded = Shape(c.Hub);
        }
        var session = ObserveSession.Load(path);
        Assert.Empty(session.Skipped);
        Assert.Equal(ObservatoryMode.Live, session.Header.Mode);
        Assert.StartsWith("vLLM", session.Header.Server);
        Assert.Equal(4, session.Header.Agents);
        var first = Assert.IsType<ServerEvent>(session.Events[0]);
        Assert.Equal(server.Endpoint, first.Server.Endpoint);   // scheme, host and port only

        var hub = new ObservatoryHub();
        using var player = new SessionPlayer(hub, session, speed: 4);
        player.Begin();
        await player.Completion.WaitAsync(TimeSpan.FromSeconds(30), ct);
        AssertSameRun(recorded, Shape(hub), tolerance: FileRounding);
        Assert.Equal(ObservatoryMode.Live, hub.Server.Source);
    }

    [Fact]
    public void A_model_served_from_a_local_folder_is_recorded_by_name_not_path()
    {
        Assert.Equal("Qwen/Qwen3-0.6B", Scrub.Model("/home/someone/.cache/huggingface/hub/models--Qwen--Qwen3-0.6B/snapshots/c1899de"));
        Assert.Equal("my-model", Scrub.Model("/home/someone/models/my-model/"));
        Assert.Equal("mine", Scrub.Model(@"C:\Users\someone\mine"));
        Assert.Equal("Qwen/Qwen3-0.6B", Scrub.Model("Qwen/Qwen3-0.6B"));
    }
}
