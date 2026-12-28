using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text.Json;
using Avalonia.Controls;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Controls;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Regression tests for the fixes of the Observe review (docs/observe-review.md, O-1 to O-18).</summary>
public class ReviewFixTests
{
    static ObservatoryOptions Sim(int toolMs = 60, string? traces = null) => new()
    {
        Mode = ObservatoryMode.Simulated,
        UseNvidiaSmi = false,
        TraceFolder = traces,
        Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(toolMs) },
    };

    /// <summary>A loopback port nothing listens on (bound, then released).</summary>
    static int ClosedPort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        int port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    static float Last(MetricSeries s)
    {
        var buf = new float[s.Capacity];
        int n = s.CopyTo(buf);
        return n > 0 ? buf[n - 1] : float.NaN;
    }

    // ---- O-3: a bad endpoint ----

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ftp://127.0.0.1:8000")]
    [InlineData("not a url")]
    public async Task ABadEndpointChangesNothingAndSaysWhy(string endpoint)
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Sim());
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        var before = c.Hub.Server;
        string was = c.Endpoint;

        var e = await Assert.ThrowsAsync<ArgumentException>(() => c.ConnectAsync(endpoint, ObservatoryMode.Live, ct));
        Assert.Contains("http", e.Message);
        var after = c.Hub.Server;                           // still the simulator, untouched (the poller may update its status line)
        Assert.Equal(ObservatoryMode.Simulated, after.Mode);
        Assert.True(after.Connected);
        Assert.Equal(before.Message, after.Message);
        Assert.Equal(before.Endpoint, after.Endpoint);
        Assert.Equal(was, c.Endpoint);
        Assert.True(c.HasBackend);

        // The simulator needs no address: a bad one is ignored, the old one kept.
        await c.ConnectAsync(endpoint, ObservatoryMode.Simulated, ct);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);
        Assert.Equal(was, c.Endpoint);
    }

    [Fact]
    public async Task TheProbeReportsABadAddressInsteadOfThrowing()
    {
        using var http = new HttpClient();
        var r = await ServerProbe.ProbeAsync(http, "nonsense", TestContext.Current.CancellationToken);
        Assert.False(r.Ok);
        Assert.Contains("http", r.Message);
    }

    // ---- O-7: localhost ----

    [Theory]
    [InlineData("http://localhost:8000", "http://127.0.0.1:8000")]
    [InlineData("http://LOCALHOST:8000/", "http://127.0.0.1:8000")]
    [InlineData("http://localhost", "http://127.0.0.1")]
    [InlineData("https://localhost:8443/v1", "https://127.0.0.1:8443")]   // the OpenAI base URL, typed with /v1
    [InlineData("localhost:8000", "http://127.0.0.1:8000")]
    [InlineData("http://127.0.0.1:8000/", "http://127.0.0.1:8000")]
    [InlineData("http://myserver:8000", "http://myserver:8000")]
    public void LocalhostBecomesIpv4Loopback(string input, string expected)
        => Assert.Equal(expected, OpenAiBackend.NormaliseEndpoint(input));

    [Fact]
    public void TheDefaultEndpointIsIpv4()
    {
        Assert.Equal("http://127.0.0.1:8000", new ObservatoryOptions().Endpoint);
        using var c = new ObservatoryController(Sim() with { Endpoint = "http://localhost:8001" });
        Assert.Equal("http://127.0.0.1:8001", c.Endpoint);
    }

    // ---- O-4: leaving the page during a Connect ----

    [Fact]
    public async Task SuspendDuringAConnectStartsNothingAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Sim() with { Mode = null, Endpoint = $"http://127.0.0.1:{ClosedPort()}" });
        var connect = c.ConnectAsync(ct: ct);            // probing a closed port takes a moment on Windows
        c.Suspend();
        await connect.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await Task.Delay(800, ct);
        Assert.False(c.HasBackend);
        Assert.Null(c.Simulator);                          // the fallback to the simulator was not started either
        Assert.Null(c.Hub.Metrics);
        Assert.False(c.Resume());                          // nothing to resume: the page connects again instead
    }

    [Fact]
    public async Task DisposeDuringAConnectStartsNothingAfterwards()
    {
        var ct = TestContext.Current.CancellationToken;
        var c = new ObservatoryController(Sim() with { Mode = null, Endpoint = $"http://127.0.0.1:{ClosedPort()}" });
        var connect = c.ConnectAsync(ct: ct);
        c.Dispose();
        await connect.WaitAsync(TimeSpan.FromSeconds(10), ct);
        await Task.Delay(500, ct);
        Assert.False(c.HasBackend);
        Assert.Null(c.Simulator);
    }

    [Fact]
    public void AChildProcessIsTiedToTheApp()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Windows job objects only");
        using var p = Process.Start(new ProcessStartInfo("cmd.exe", "/c ping -n 30 127.0.0.1 >nul") { UseShellExecute = false, CreateNoWindow = true })!;
        try
        {
            ChildProcessJob.Add(p);
            Assert.True(IsProcessInJob(p.Handle, IntPtr.Zero, out bool inJob));
            Assert.True(inJob, "nvidia-smi would outlive a crash of the app");
        }
        finally { p.Kill(entireProcessTree: true); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    static extern bool IsProcessInJob(IntPtr process, IntPtr job, [MarshalAs(UnmanagedType.Bool)] out bool result);

    // ---- O-5: plain words for a server that went away ----

    [Fact]
    public void AFailedCallSaysWhatHappenedInPlainWords()
    {
        var refused = new HttpRequestException("An error occurred while sending the request.", new SocketException((int)SocketError.ConnectionRefused));
        Assert.Equal("the server is not answering (connection refused)", DemoAgent.Describe(refused));
        var closed = new HttpRequestException("An error occurred while sending the request.", new IOException("The response ended prematurely."));
        Assert.Equal("the server closed the connection (did it stop?)", DemoAgent.Describe(closed));
        Assert.Equal("boom", DemoAgent.Describe(new InvalidOperationException("boom.")));
    }

    // ---- O-6: what is in the path ----

    [Fact]
    public async Task TheSimulatorModelsVllmOutsideDocker()
    {
        using var c = new ObservatoryController(Sim());
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        Assert.False(c.Hub.Server.IsNim);
        Assert.False(c.Hub.Server.InContainer);
    }

    // ---- O-8, O-9, O-15: what a run leaves behind ----

    [Fact]
    public async Task StoppedCallsKeepTheirSpansMarkedAsCut()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(Sim(toolMs: 3000));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        var run = c.RunAgentsAsync(4);
        // Wait until every agent is in its tool pause or later, then stop.
        for (int i = 0; i < 200 && !c.Hub.Lanes.All(l => l.Status == LaneStatus.RunningTool); i++) await Task.Delay(25, ct);
        await Task.Delay(200, ct);
        c.StopAgents();
        await run.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.All(c.Hub.Lanes, l =>
        {
            Assert.Equal(LaneStatus.Stopped, l.Status);
            var tool = Assert.Single(l.Spans, s => s.Kind == SpanKind.Tool);
            Assert.True(tool.Cut);
            Assert.InRange(tool.Duration, 0.1, 2.9);           // the part that ran, not the planned 3 s
        });
    }

    [Fact]
    public async Task IdleWindowsLeaveGapsButKeepTheLastValues()
    {
        var ct = TestContext.Current.CancellationToken;
        string traces = Path.Combine(Path.GetTempPath(), "observe-tests", Guid.NewGuid().ToString("N"));
        using var c = new ObservatoryController(Sim(traces: traces));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        await c.RunAgentsAsync(2).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.Equal(TimeSpan.FromMilliseconds(60), c.Hub.ToolPause);
        await Task.Delay(1600, ct);                            // three polls with no new request

        Assert.Null(c.Hub.Window?.TtftMean);
        Assert.True(float.IsNaN(Last(c.Hub.TtftMeanMs)), "an idle window should be a gap, not the old value again");
        Assert.True(float.IsNaN(Last(c.Hub.PrefixHitPercent)));
        Assert.NotNull(c.Hub.LastTtftMean);                    // the headline keeps the last value, with its time
        Assert.NotNull(c.Hub.LastTtftAt);
        Assert.NotNull(c.Hub.LastHitRate);
        Assert.True(c.Hub.Now - c.Hub.LastTtftAt!.Value >= 1.0);

        // The trace says the tool step is a demo pause of a known length.
        using var trace = JsonDocument.Parse(File.ReadAllText(c.Hub.LastTracePath!));
        Assert.Equal(60, trace.RootElement.GetProperty("tool_delay_ms").GetDouble());
    }

    // ---- O-10: an exact TTFT and an honest p50 ----

    [Fact]
    public void TheTtftMeanIsExactAndTheP50OnlyItsBucket()
    {
        double[] bounds = [0.001, 0.005, 0.01, 0.02, 0.04, 0.06, 0.08, 0.1, 0.25, 0.5, 0.75, 1.0, double.PositiveInfinity];
        var cum = bounds.Select(b => b >= 0.25 ? 1.0 : 0.0).ToArray();
        var one = new Histogram(bounds, cum, 0.12, 1);          // a single 120 ms TTFT
        Assert.Equal(0.12, one.Mean!.Value, 6);
        Assert.Equal(0.175, one.Quantile(0.5)!.Value, 6);        // the interpolated "p50" is a guess
        Assert.Equal((0.1, 0.25), one.BucketOf(0.5));
    }

    // ---- O-16: leaving the page and coming back ----

    [Fact]
    public async Task LeavingThePageKeepsTheRunAndTheMode()
    {
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new ObservatoryView(Sim(toolMs: 2500) with { Agents = 4 });
            var w = new Window { Width = 1200, Height = 800, Content = view };
            w.Show();
            for (int i = 0; i < 100 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            Assert.Equal(ObservatoryMode.Simulated, view.Hub.Server.Mode);
            _ = view.Controller.RunAgentsAsync(4);
            await ViewTests.Pump(w, 0.6);

            w.Content = null;                                    // away to a lab
            await ViewTests.Pump(w, 0.8);
            Assert.True(view.Controller.AgentsRunning, "leaving the page should not stop the run");
            Assert.Null(view.Hub.Metrics);                       // the poller is paused meanwhile

            w.Content = view;                                    // back
            for (int i = 0; i < 60 && view.Hub.Metrics is null; i++) await ViewTests.Pump(w, 0.05);
            Assert.NotNull(view.Hub.Metrics);
            Assert.Equal(ObservatoryMode.Simulated, view.Hub.Server.Mode);
            Assert.True(view.Controller.AgentsRunning);
            Assert.Equal(4, view.Hub.Lanes.Count);

            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }
}
