using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Watching a benchmark live in AIPerf's dashboard (roadmap item 2, stage 2).</summary>
public class AiperfLiveTests
{
    const string Bench = "HF_HUB_OFFLINE=1 aiperf profile --model m --url http://127.0.0.1:8000 --ui simple --artifact-dir runs/x\necho done";

    [Fact]
    public void The_live_flags_go_on_every_aiperf_profile_and_a_free_port_is_found_in_Ubuntu()
    {
        var s = AiperfLive.Inject(Bench, 9311);
        var lines = s.Split('\n');
        Assert.StartsWith("IL_AIPERF_PORT=9311; while (: > /dev/tcp/127.0.0.1/$IL_AIPERF_PORT)", lines[0]);
        Assert.Equal("printf '\\036IL_AIPERF_LIVE=%s\\n' \"$IL_AIPERF_PORT\"", lines[1]);
        Assert.Equal("HF_HUB_OFFLINE=1 aiperf profile --api-port \"$IL_AIPERF_PORT\" --stats-interval 5 --model m --url http://127.0.0.1:8000 --ui simple --artifact-dir runs/x", lines[2]);
        Assert.Equal("echo done", lines[3]);

        // Nothing to do without AIPerf's benchmark, or when the command picks its own API port.
        Assert.Equal("echo hi", AiperfLive.Inject("echo hi"));
        var own = "aiperf profile --api-port 9999 --model m";
        Assert.Equal(own, AiperfLive.Inject(own));
    }

    [Fact]
    public void The_port_marker_is_taken_out_of_the_output()
    {
        Assert.Equal(((int?)9301, "before\nafter\n"), AiperfLive.TakeMarker($"before\n{AiperfLive.Marker}9301\nafter\n"));
        Assert.Equal(((int?)null, "plain output\n"), AiperfLive.TakeMarker("plain output\n"));
        Assert.Equal(((int?)9302, ""), AiperfLive.TakeMarker($"{AiperfLive.Marker}9302\n"));
    }

    [Fact]
    public void A_marker_split_over_chunks_is_put_back_together()
    {
        var m = AiperfLive.Marker;
        foreach (int cut in new[] { 1, 3, m.Length, m.Length + 2 })
        {
            var all = $"starting\n{m}9305\nAIPerf begins\n";
            int at = "starting\n".Length + cut;
            var r = new AiperfLive.MarkerReader();
            var shown = r.Feed(all[..at]) + r.Feed(all[at..]) + r.Flush();
            Assert.Equal(9305, r.Port);
            Assert.Equal("starting\nAIPerf begins\n", shown);
        }
        // Text that only looks like the start of the marker is passed on, not lost.
        var plain = new AiperfLive.MarkerReader();
        Assert.Equal("a\u001e and more\n", plain.Feed("a\u001e") + plain.Feed(" and more\n") + plain.Flush());
        Assert.Null(plain.Port);
    }

    [Fact]
    public void Benchmarks_of_a_mock_record_no_GPU_readings_and_those_on_your_GPU_do()
    {
        foreach (var lab in ContentLoader.LoadLabs())
            foreach (var s in lab.AllSteps.Where(s => s.Command.Contains("aiperf profile")))
            {
                bool mock = lab.Id is "lab7" or "lab8" or "lab9";
                bool yourGpu = lab.Id is "lab2" or "lab3" or "lab4" or "lab5";
                if (mock) Assert.True(s.Command.Contains("--no-gpu-telemetry"), $"{lab.Id} {s.Id}: a mock uses no GPU");
                if (yourGpu) Assert.True(s.Command.Contains("--gpu-telemetry pynvml"), $"{lab.Id} {s.Id}: runs on your GPU");
            }
    }

    static LabDef Lab(string id) => ContentLoader.LoadLabs().Single(l => l.Id == id);

    [AvaloniaFact]
    public void Every_AIPerf_step_has_the_switch_and_it_is_remembered()
    {
        using var tmp = new TempRuns();
        var app = new AppState(new Glossary());
        var lab = new LabView(Lab("lab1"), app);
        var w = new Window { Width = 1400, Height = 900, Content = lab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var switches = lab.GetVisualDescendants().OfType<CheckBox>().Where(c => c.Name?.StartsWith("AiperfLiveSwitch_") == true).ToList();
        Assert.Equal(Lab("lab1").AllSteps.Count(s => s.Aiperf && AiperfLive.Applies(s.Command)), switches.Count);
        Assert.All(switches, c => Assert.False(c.IsChecked));
        switches[0].IsChecked = true;
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1", Notebook.Load("lab1").Params["aiperf_live"]);
        Assert.All(switches, c => Assert.True(c.IsChecked));      // one switch for the lab
        switches[^1].IsChecked = false;
        Dispatcher.UIThread.RunJobs();
        Assert.All(switches, c => Assert.False(c.IsChecked));
        Assert.False(Notebook.Load("lab1").Params.ContainsKey("aiperf_live"));
        // The live link shows only while a live run's page answers.
        Assert.All(lab.GetVisualDescendants().OfType<Button>().Where(b => b.Name?.StartsWith("AiperfLive_") == true), b => Assert.False(b.IsVisible));
        w.Close();
    }

    /// <summary>
    /// End to end in Ubuntu: a slow mock server, a real AIPerf run with the live flags, and its live page reached from
    /// Windows through WSL's port forwarding. Set TOKENPATH_WSL_TESTS=1 (needs WSL and ~/.venvs/inferencelabs).
    /// </summary>
    [Fact]
    public async Task A_live_run_serves_AIPerfs_page_to_Windows_while_it_lasts()
    {
        if (Environment.GetEnvironmentVariable("TOKENPATH_WSL_TESTS") != "1") Assert.Skip("set TOKENPATH_WSL_TESTS=1 to run AIPerf in WSL");
        var ct = TestContext.Current.CancellationToken;
        var root = Paths.ToWsl(Paths.Root);
        int mockPort = AiperfDashboard.FreeWindowsPort(18731);
        var bench = $"aiperf profile --model mock-llm --url http://127.0.0.1:{mockPort} --endpoint-type chat --streaming --tokenizer builtin " +
                    "--isl 200 --osl 60 --extra-inputs ignore_eos:true --concurrency 2 --request-count 24 --no-gpu-telemetry --ui simple --artifact-dir \"$D\"";
        var script = $"""
            D=$(mktemp -d /tmp/tokenpath-live.XXXXXX); trap 'kill $M 2>/dev/null; rm -rf "$D"' EXIT
            python3 '{root}/tools/mock_llm_server.py' --port {mockPort} --base-ms 40 --prefill-tok-per-s 20000 --itl-ms 25 --batch-slope 0.08 >/dev/null 2>&1 & M=$!
            sleep 1
            {AiperfLive.Inject(bench, AiperfDashboard.FreeWindowsPort(AiperfLive.FirstPort))}
            """.Replace("\r\n", "\n");
        var runner = new WslRunner(Paths.Distro);
        int? port = null;
        var output = new System.Text.StringBuilder();
        runner.Output += (chunk, _) =>
        {
            var (p, rest) = AiperfLive.TakeMarker(chunk);
            port ??= p;
            lock (output) output.Append(rest);
        };
        var run = runner.RunAsync(ScriptBuilder.Build(script, root));
        var until = DateTime.UtcNow.AddSeconds(30);
        while (port == null && DateTime.UtcNow < until && !run.IsCompleted) await Task.Delay(200, ct);
        Assert.True(port != null, "no port marker: " + output);
        Assert.True(await AiperfLive.WaitReadyAsync(port!.Value, () => !run.IsCompleted, TimeSpan.FromSeconds(60), ct), "AIPerf's API never answered from Windows:\n" + output);
        using (var http = new HttpClient())
        {
            var page = await http.GetStringAsync(AiperfLive.Url(port.Value), ct);
            Assert.Contains("<html", page, StringComparison.OrdinalIgnoreCase);
            var metrics = await http.GetStringAsync($"http://127.0.0.1:{port.Value}/api/metrics", ct);
            Assert.StartsWith("{", metrics.TrimStart());
        }
        Assert.Equal(0, await run.WaitAsync(TimeSpan.FromSeconds(120), ct));
        Assert.DoesNotContain(AiperfLive.Marker, output.ToString());
    }
}
