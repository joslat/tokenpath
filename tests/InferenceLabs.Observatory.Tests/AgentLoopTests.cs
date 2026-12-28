using System.Text.Json;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

public class AgentLoopTests
{
    static ObservatoryOptions Options(string traces, int ms = 60) => new()
    {
        Mode = ObservatoryMode.Simulated,
        UseNvidiaSmi = false,
        TraceFolder = traces,
        Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(ms) },
    };

    static string TempFolder()
    {
        string dir = Path.Combine(Path.GetTempPath(), "observe-tests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void TheSharedSystemPromptIsLong()
    {
        int tokens = Simulation.PseudoTokenizer.Count(AgentScript.SystemPrompt);
        Assert.InRange(tokens, 1000, 1500);
        Assert.Contains("decode", AgentScript.SystemPrompt, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheToolComputesTheDecodeFloor()
    {
        var r = AgentScript.Analyse(AgentScript.CaseLog(0), 1.2e9, 448e9);
        Assert.Equal(24, r.Samples);
        Assert.Equal(1.2e9 / 448e9 * 1000, r.DecodeFloorMs, 3);       // ≈ 2.68 ms
        Assert.Contains("decode_floor=", r.ToString());
        Assert.Contains("verdict_hint=", r.ToString());
    }

    [Fact]
    public async Task OneAgentRunsPlanToolAnswer()
    {
        string traces = TempFolder();
        using var c = new ObservatoryController(Options(traces));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);
        await c.RunAgentsAsync(1).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        var lane = c.Hub.Lanes.Single();
        Assert.Equal(LaneStatus.Done, lane.Status);
        Assert.Null(lane.Error);
        var kinds = lane.Spans.Select(s => (s.Step, s.Kind)).ToList();
        Assert.Equal(
        [
            (AgentStep.Plan, SpanKind.QueuePrefill), (AgentStep.Plan, SpanKind.Decode),
            (AgentStep.Tool, SpanKind.Tool),
            (AgentStep.Answer, SpanKind.QueuePrefill), (AgentStep.Answer, SpanKind.Decode),
        ], kinds);
        // Spans are ordered in time and do not overlap.
        for (int i = 1; i < lane.Spans.Count; i++) Assert.True(lane.Spans[i].Start >= lane.Spans[i - 1].End - 1e-6);
        var planDecode = lane.Spans[1];
        var answerDecode = lane.Spans[4];
        Assert.InRange(planDecode.Tokens, 10, 80);
        Assert.InRange(answerDecode.Tokens, 10, 160);
        Assert.True(lane.Spans[2].Duration >= 0.05);                  // the artificial tool delay is visible
        Assert.Contains("decode_floor=", lane.ToolResult);
        Assert.False(string.IsNullOrWhiteSpace(lane.Answer));
        // The answer call shares the system prompt with the plan call: the server reuses it.
        Assert.True(lane.Spans[3].CachedTokens > 1000, $"answer call cached {lane.Spans[3].CachedTokens} tokens");

        Assert.NotNull(c.Hub.LastTracePath);
        Assert.True(File.Exists(c.Hub.LastTracePath));
        using var doc = JsonDocument.Parse(await File.ReadAllTextAsync(c.Hub.LastTracePath!, TestContext.Current.CancellationToken));
        var root = doc.RootElement;
        Assert.Equal("inference-labs.observe.trace/1", root.GetProperty("kind").GetString());
        Assert.Equal("Simulated", root.GetProperty("mode").GetString());
        var run = root.GetProperty("runs")[0];
        Assert.Equal(5, run.GetProperty("spans").GetArrayLength());
        Assert.Equal(2, run.GetProperty("usage").GetArrayLength());
        Assert.True(run.GetProperty("spans")[1].GetProperty("itl_ms").GetDouble() > 0);
    }

    [Fact]
    public async Task SixteenAgentsQueueAndHitThePrefixCache()
    {
        string traces = TempFolder();
        using var c = new ObservatoryController(Options(traces, ms: 300));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        var run = c.RunAgentsAsync(16);
        int maxWaiting = 0, maxRunning = 0;
        while (!run.IsCompleted)
        {
            var sim = c.Simulator!;
            maxWaiting = Math.Max(maxWaiting, sim.Inspect(e => e.WaitingCount));
            maxRunning = Math.Max(maxRunning, sim.Inspect(e => e.RunningCount));
            await Task.Delay(5, TestContext.Current.CancellationToken);
        }
        await run;
        Assert.All(c.Hub.Lanes, l => Assert.Equal(LaneStatus.Done, l.Status));
        Assert.True(maxRunning >= 8, $"batch never grew: {maxRunning}");
        Assert.True(maxWaiting >= 2, $"no queue: {maxWaiting}");
        double hits = c.Simulator!.Inspect(e => e.PrefixHits / e.PrefixQueries);
        Assert.True(hits > 0.3, $"prefix hit rate {hits:P0}");
        // Waiting shows up in TTFT: the slowest first token is much later than the fastest.
        var ttfts = c.Hub.Lanes.SelectMany(l => l.Spans).Where(s => s.Kind == SpanKind.QueuePrefill && s.Step == AgentStep.Plan).Select(s => s.Duration).ToList();
        Assert.True(ttfts.Max() > 2 * ttfts.Min());
        Assert.Single(Directory.GetFiles(traces, "observe-*-16agents-simulated.json"));
    }

    [Fact]
    public async Task StopCancelsTheAgents()
    {
        using var c = new ObservatoryController(Options(TempFolder(), ms: 2000));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        var run = c.RunAgentsAsync(4);
        await Task.Delay(400, TestContext.Current.CancellationToken);
        c.StopAgents();
        await run.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.All(c.Hub.Lanes, l => Assert.Equal(LaneStatus.Stopped, l.Status));
        Assert.Equal(0, c.Hub.InFlight);
        Assert.Equal(0, c.Simulator!.Inspect(e => e.RunningCount + e.WaitingCount));
    }

    [Fact]
    public async Task AutoModeFallsBackToTheSimulatorWhenNoServerAnswers()
    {
        // Port 9 on loopback (discard) is closed on a normal machine: the probe fails fast.
        using var c = new ObservatoryController(Options(TempFolder()) with { Mode = null, Endpoint = "http://127.0.0.1:9" });
        await c.ConnectAsync(ct: TestContext.Current.CancellationToken);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);
        Assert.Contains("simulator", c.Hub.Server.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SimulatedMetricsLookLikeVllm()
    {
        var hub = new ObservatoryHub();
        using var sim = new Simulation.SimulatedBackend(null, () => hub.Now);
        var text = await sim.FetchAsync(TestContext.Current.CancellationToken);
        Assert.NotNull(text);
        var m = VllmMetrics.Read(PrometheusText.Parse(text!.Value.Text), 0, model: "Qwen/Qwen3-0.6B");
        Assert.Equal(0, m.Running);
        Assert.Equal(0, m.KvUsage);
        Assert.Equal(20000, m.KvCapacityTokens);
        Assert.NotNull(m.Ttft);
    }
}
