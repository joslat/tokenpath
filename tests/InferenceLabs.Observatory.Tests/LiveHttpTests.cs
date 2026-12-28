using System.Diagnostics;
using System.Text.Json;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// The live HTTP path (probe, SSE streaming, /metrics polling, external-load estimate) against
/// tools/observe/fake_vllm.py on 127.0.0.1. Skipped when Python is not installed.
/// </summary>
public class LiveHttpTests
{
    internal sealed class FakeServer : IDisposable
    {
        readonly Process _p;
        public string Endpoint { get; }

        FakeServer(Process p, string endpoint) { _p = p; Endpoint = endpoint; }

        public static FakeServer Start(params string[] args)
        {
            string script = Path.Combine(AppContext.BaseDirectory, "fake_vllm.py");
            Assert.True(File.Exists(script), "fake_vllm.py was not copied next to the tests");
            var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
            psi.ArgumentList.Add("-I");
            psi.ArgumentList.Add(script);
            psi.ArgumentList.Add("--port");
            psi.ArgumentList.Add("0");
            foreach (var a in args) psi.ArgumentList.Add(a);
            Process p;
            try { p = Process.Start(psi)!; }
            catch (System.ComponentModel.Win32Exception) { Assert.Skip("python is not on PATH"); throw; }
            var line = p.StandardOutput.ReadLineAsync();
            if (!line.Wait(TimeSpan.FromSeconds(15)) || line.Result is not { } text || !text.StartsWith("listening on ", StringComparison.Ordinal))
            {
                try { p.Kill(); } catch (InvalidOperationException) { }
                Assert.Fail("fake server did not start: " + p.StandardError.ReadToEnd());
                throw new InvalidOperationException();
            }
            return new FakeServer(p, text["listening on ".Length..].Trim());
        }

        public void Dispose()
        {
            try { if (!_p.HasExited) _p.Kill(); } catch (InvalidOperationException) { }
            _p.Dispose();
        }
    }

    static ObservatoryOptions Options(string endpoint) => new()
    {
        Endpoint = endpoint,
        Mode = ObservatoryMode.Live,
        UseNvidiaSmi = false,
        TraceFolder = Path.Combine(Path.GetTempPath(), "observe-tests", "live"),
        Agent = new Agent.DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(50) },
    };

    [Fact]
    public async Task ProbesStreamsAndPollsAPlainVllm()
    {
        using var server = FakeServer.Start("--itl-ms", "3");
        var ct = TestContext.Current.CancellationToken;
        Assert.StartsWith("http://127.0.0.1:", server.Endpoint);

        using (var http = new HttpClient())
        {
            var probe = await ServerProbe.ProbeAsync(http, server.Endpoint, ct);
            Assert.True(probe.Ok, probe.Message);
            Assert.Equal("Qwen/Qwen3-0.6B", probe.Model);
            Assert.False(probe.IsNim);
            Assert.Equal("0.19.1-fake", probe.Version);
        }

        using var c = new ObservatoryController(Options(server.Endpoint));
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        Assert.Equal(ObservatoryMode.Live, c.Mode);
        Assert.True(c.Hub.Server.Connected);
        Assert.False(c.Hub.Server.IsNim);
        Assert.False(c.Hub.Server.InContainer);                              // plain vLLM runs from a venv, not in Docker
        Assert.Equal("Qwen/Qwen3-0.6B", c.Hub.Server.Model);

        await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(60), ct);
        Assert.All(c.Hub.Lanes, l => Assert.Equal(LaneStatus.Done, l.Status));
        Assert.All(c.Hub.Lanes, l => Assert.Equal(5, l.Spans.Count));
        Assert.All(c.Hub.Lanes, l => Assert.Equal(2, l.Usages.Count));       // the usage chunk arrived for both calls
        var answer = c.Hub.Lanes[0].Spans[4];
        Assert.Equal(160, answer.Tokens);

        await Task.Delay(700, ct);                                            // one more poll after the run
        var m = c.Hub.Metrics;
        Assert.NotNull(m);
        Assert.Equal("/metrics", m!.Path);
        Assert.Equal(4 * (80 + 160), m.GenerationTokens);
        Assert.Equal(8, m.RequestSuccess);
        Assert.Equal(20000, m.KvCapacityTokens);
        Assert.NotNull(c.Hub.LastHitRate);                                    // the shared system prompt hit the fake prefix cache

        // What the agent sent: streaming with usage, thinking off.
        using var http2 = new HttpClient();
        using var last = JsonDocument.Parse(await http2.GetStringAsync(server.Endpoint + "/debug/last", ct));
        var body = last.RootElement;
        Assert.True(body.GetProperty("stream").GetBoolean());
        Assert.True(body.GetProperty("stream_options").GetProperty("include_usage").GetBoolean());
        Assert.False(body.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        Assert.Equal("system", body.GetProperty("messages")[0].GetProperty("role").GetString());
    }

    [Fact]
    public async Task DetectsANimAndItsV1Metrics()
    {
        using var server = FakeServer.Start("--nim");
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Options(server.Endpoint));
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        Assert.True(c.Hub.Server.IsNim);
        Assert.True(c.Hub.Server.InContainer);                               // a NIM runs in Docker
        Assert.Equal("NIM", c.Hub.Server.Kind);
        for (int i = 0; i < 40 && c.Hub.Metrics is null; i++) await Task.Delay(100, ct);
        Assert.Equal("/v1/metrics", c.Hub.Metrics!.Path);
        Assert.Equal(0, c.Hub.Metrics.Running);
    }

    [Fact]
    public async Task AServerThatStopsShowsOfflineAndComesBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var server = FakeServer.Start();
        string endpoint = server.Endpoint;
        using var c = new ObservatoryController(Options(endpoint));
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        for (int i = 0; i < 40 && c.Hub.Metrics is null; i++) await Task.Delay(100, ct);
        Assert.NotNull(c.Hub.Metrics);

        server.Dispose();                                                     // killed in its terminal, say
        for (int i = 0; i < 150 && c.Hub.Server.Connected; i++) await Task.Delay(100, ct);
        var s = c.Hub.Server;
        Assert.False(s.Connected, "a dead server must not stay LIVE");
        Assert.Equal(ObservatoryMode.Live, s.Mode);                           // still watching that address
        Assert.Contains("stopped answering", s.Message);
        Assert.Null(c.Hub.Metrics);

        // Our agents fail with plain words while it is down.
        await c.RunAgentsAsync(1).WaitAsync(TimeSpan.FromSeconds(30), ct);
        var lane = Assert.Single(c.Hub.Lanes);
        Assert.Equal(LaneStatus.Failed, lane.Status);
        Assert.Contains("server", lane.Error);

        // Started again on the same port: back to Live by itself.
        using var again = FakeServer.Start("--port", new Uri(endpoint).Port.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.Equal(endpoint, again.Endpoint);
        for (int i = 0; i < 100 && !c.Hub.Server.Connected; i++) await Task.Delay(100, ct);
        Assert.True(c.Hub.Server.Connected);
        Assert.Contains("answering again", c.Hub.Server.Message);
        for (int i = 0; i < 40 && c.Hub.Metrics is null; i++) await Task.Delay(100, ct);
        Assert.NotNull(c.Hub.Metrics);
    }

    [Fact]
    public async Task SwitchingToLiveDropsTheSimulatedGpu()
    {
        using var server = FakeServer.Start();
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Options(server.Endpoint));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        for (int i = 0; i < 40 && c.Hub.Gpu is null; i++) await Task.Delay(50, ct);
        Assert.True(c.Hub.Gpu?.Simulated);
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);
        await Task.Delay(700, ct);
        Assert.Null(c.Hub.Gpu);                                               // no simulated card on a Live page
        Assert.Contains("nvidia-smi not used", c.Hub.GpuStatus);
    }

    [Fact]
    public async Task TrafficThatIsNotOursShowsAsAnExternalClient()
    {
        using var server = FakeServer.Start("--itl-ms", "20");
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Options(server.Endpoint));
        await c.ConnectAsync(mode: ObservatoryMode.Live, ct: ct);

        // Six streams from "someone else" (an AIPerf sweep, say), none of them our agents.
        using var other = new OpenAiBackend(server.Endpoint);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var load = Enumerable.Range(0, 6).Select(_ => Task.Run(async () =>
        {
            var req = new ChatRequest("Qwen/Qwen3-0.6B", [new ChatMessage("user", "load")], 400);
            try { await foreach (var _ in other.StreamAsync(req, stop.Token)) { } }
            catch (OperationCanceledException) { }
        }, ct)).ToArray();

        bool seen = false;
        for (int i = 0; i < 50 && !seen; i++)
        {
            await Task.Delay(100, ct);
            seen = c.Hub.External.Active && c.Hub.External.InSystem >= 4;
        }
        stop.Cancel();
        await Task.WhenAll(load);
        Assert.True(seen, $"external load not detected: {c.Hub.External}");
        Assert.Equal(0, c.Hub.InFlight);
    }

    [Fact]
    public async Task LiveShotAgainstTheFakeServer()
    {
        using var server = FakeServer.Start("--itl-ms", "8", "--max-running", "6");
        using var rig = new ShotRig(Options(server.Endpoint) with { UseNvidiaSmi = true });
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Live, ct: TestContext.Current.CancellationToken);
        Assert.Equal(ObservatoryMode.Live, rig.Hub.Server.Mode);
        rig.RunFor(1.2);
        _ = rig.Controller.RunAgentsAsync(16);
        Assert.True(rig.RunUntil(() => (rig.Hub.Metrics?.Waiting ?? 0) >= 4 && rig.Scene.Requests.Any(r => r.Phase == Rendering.VisPhase.Running), 30));
        rig.RunFor(0.3);
        rig.Save("11-live-fake-vllm");
        rig.Controller.StopAgents();
    }
}
