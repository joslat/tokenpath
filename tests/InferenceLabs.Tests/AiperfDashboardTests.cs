using System.Text.RegularExpressions;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>The report's "AIPerf's dashboard": its plot configuration, the runs it shows, and the script it runs.</summary>
public class AiperfDashboardTests
{
    static string Fixture => Path.Combine(Paths.Root, "tests", "InferenceLabs.Tests", "Fixtures", "aiperf-run");

    /// <summary>The names in one of the composed config's default lists (the "    - name" lines under its key).</summary>
    static List<string> Defaults(string yaml, string key)
    {
        var lines = yaml.Split('\n');
        int i = Array.FindIndex(lines, l => l.Trim() == key + ":");
        Assert.True(i >= 0, key + " missing");
        var names = new List<string>();
        for (int j = i + 1; j < lines.Length && lines[j].StartsWith("    - "); j++) names.Add(lines[j][6..].Trim());
        return names;
    }

    /// <summary>The chart names defined under one section of plot_config.yaml (four-space keys ending in a colon).</summary>
    static HashSet<string> Defined(string yaml, string section)
    {
        var lines = yaml.Replace("\r\n", "\n").Split('\n');
        int i = Array.FindIndex(lines, l => l.Trim() == section + ":");
        var names = new HashSet<string>();
        for (int j = i + 1; j < lines.Length; j++)
        {
            if (Regex.IsMatch(lines[j], @"^\s{0,2}\S")) break;               // the next section
            var m = Regex.Match(lines[j], @"^    ([a-z0-9_]+):\s*$");
            if (m.Success) names.Add(m.Groups[1].Value);
        }
        return names;
    }

    [Fact]
    public void A_dashboard_is_stale_when_the_runs_differ_from_the_ones_it_shows()
    {
        var dash = new AiperfDashboard();
        var a = new[] { new DashboardRun("baseline", "/r/a") };
        Assert.True(dash.IsStale(a));                                   // never started
        typeof(AiperfDashboard).GetProperty("Runs")!.SetValue(dash, a.ToList());
        Assert.False(dash.IsStale(new[] { new DashboardRun("baseline", "/r/a") }));
        Assert.True(dash.IsStale(new[] { new DashboardRun("baseline", "/r/b") }));   // a newer run of the step
        Assert.True(dash.IsStale(new[] { new DashboardRun("baseline", "/r/a"), new DashboardRun("long", "/r/c") }));
    }

    [Fact]
    public void Lab_1_gets_its_own_first_charts_and_no_per_GPU_chart_without_readings()
    {
        var yaml = AiperfDashboard.ComposeConfig("lab1", gpu: false);
        Assert.DoesNotContain("# tokenpath:", yaml);
        Assert.Equal(new[] { "ttft_vs_input_length", "ttft_vs_throughput", "latency_vs_throughput" }, Defaults(yaml, "multi_run_defaults"));
        Assert.Equal(new[] { "ttft_over_time", "ttft_timeline", "latency_over_time" }, Defaults(yaml, "single_run_defaults"));
    }

    [Fact]
    public void Per_GPU_charts_appear_only_when_a_run_has_GPU_readings()
    {
        var with = AiperfDashboard.ComposeConfig("lab2", gpu: true);
        var without = AiperfDashboard.ComposeConfig("lab2", gpu: false);
        Assert.Contains("pareto_curve_throughput_per_gpu_vs_interactivity", Defaults(with, "multi_run_defaults"));
        Assert.Contains("gpu_utilization_and_throughput_over_time", Defaults(with, "single_run_defaults"));
        Assert.DoesNotContain(Defaults(without, "multi_run_defaults"), n => n.Contains("gpu"));
        Assert.DoesNotContain(Defaults(without, "single_run_defaults"), n => n.Contains("gpu"));
        Assert.Contains("itl_vs_throughput", Defaults(without, "multi_run_defaults"));
    }

    [Fact]
    public void A_lab_without_its_own_list_gets_the_default_one()
    {
        var yaml = AiperfDashboard.ComposeConfig("lab7", gpu: true);
        Assert.Equal("interactivity_vs_throughput", Defaults(yaml, "multi_run_defaults")[0]);
    }

    [Fact]
    public void Every_chart_plots_json_names_is_defined_in_the_plot_config()
    {
        var yaml = File.ReadAllText(Path.Combine(Paths.Content, "aiperf", "plot_config.yaml"));
        var multi = Defined(yaml, "multi_run_plots");
        var single = Defined(yaml, "single_run_plots");
        Assert.Contains("ttft_vs_input_length", multi);
        Assert.Contains("ttft_timeline", single);
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(Paths.Content, "aiperf", "plots.json")));
        var root = doc.RootElement;
        var lists = new List<System.Text.Json.JsonElement> { root.GetProperty("default") };
        foreach (var lab in root.GetProperty("labs").EnumerateObject()) lists.Add(lab.Value);
        foreach (var l in lists)
        {
            foreach (var n in l.GetProperty("multi").EnumerateArray()) Assert.Contains(n.GetString()!, multi);
            foreach (var n in l.GetProperty("single").EnumerateArray()) Assert.Contains(n.GetString()!, single);
        }
        foreach (var n in root.GetProperty("gpu").EnumerateArray()) Assert.True(multi.Contains(n.GetString()!) || single.Contains(n.GetString()!), n.GetString());
    }

    [Fact]
    public void The_script_links_runs_under_their_names_and_writes_only_into_its_temporary_folder()
    {
        // A run folder as this system writes it, and as the labs' bash sees it (WSL's /mnt/c on Windows; itself on Linux).
        bool win = OperatingSystem.IsWindows();
        string root = win ? @"C:\repo\runs" : "/repo/runs", shell = win ? "/mnt/c/repo/runs" : "/repo/runs";
        var runs = new List<DashboardRun>
        {
            new("baseline", Path.Combine(root, "lab1", "baseline", "20261221-185615")),
            new("knee-c4", Path.Combine(root, "lab2", "it's here", "concurrency_4")),
        };
        var cmd = AiperfDashboard.BuildCommand(runs, "visualization:\n  multi_run_defaults:\n    - a\n", 8061);
        Assert.Contains($"ln -s '{shell}/lab1/baseline/20261221-185615' \"$V\"/'baseline'", cmd);
        Assert.Contains($"ln -s '{shell}/lab2/it'\"'\"'s here/concurrency_4' \"$V\"/'knee-c4'", cmd);
        Assert.Contains("aiperf plot \"$V\"/'baseline' \"$V\"/'knee-c4' --dashboard --theme dark --host 127.0.0.1 --port \"$PORT\"", cmd);
        Assert.Contains("--config \"$V/plot_config.yaml\" --output \"$V/out\"", cmd);
        Assert.Contains("PORT=8061\n", cmd);
        Assert.Contains("trap 'rm -rf \"$V\"' EXIT", cmd);
        Assert.Equal(2, Regex.Matches(cmd, "TOKENPATH_PLOT_CONFIG").Count);
        Assert.DoesNotContain("--output '/mnt/", cmd);
        Assert.Throws<ArgumentException>(() => AiperfDashboard.BuildCommand(runs, "x\nTOKENPATH_PLOT_CONFIG\n"));
    }

    [Fact]
    public void The_port_comes_from_the_scripts_own_marker_line()
    {
        Assert.Equal(8052, AiperfDashboard.ParsePort("\u001eIL_DASH_PORT=8052"));
        Assert.Null(AiperfDashboard.ParsePort("Dashboard ready: http://127.0.0.1:8050"));
    }

    [Fact]
    public void Runs_are_one_per_step_and_one_per_level_of_a_sweep_in_concurrency_order()
    {
        var tmp = Directory.CreateTempSubdirectory("tp-dash-").FullName;
        try
        {
            string Run(string dir)
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "profile_export_aiperf.json"), "{}");
                return dir;
            }
            var single = Run(Path.Combine(tmp, "a"));
            var sweep = Path.Combine(tmp, "b");
            foreach (var c in new[] { 16, 1, 4 }) Run(Path.Combine(sweep, $"concurrency_{c}"));
            Directory.CreateDirectory(Path.Combine(sweep, "aggregate"));
            Directory.CreateDirectory(Path.Combine(sweep, "concurrency_8")); // no summary: not a run
            var runs = AiperfDashboard.RunsFor(new[] { ("baseline", single), ("knee", sweep), ("never", Path.Combine(tmp, "missing")) });
            Assert.Equal(new[] { "baseline", "knee-c1", "knee-c4", "knee-c16" }, runs.Select(r => r.Name));
            Assert.False(AiperfDashboard.HasGpuReadings(runs));
            File.WriteAllText(Path.Combine(sweep, "concurrency_4", "gpu_telemetry_export.jsonl"), "");
            Assert.False(AiperfDashboard.HasGpuReadings(runs)); // an empty file is no readings
            File.WriteAllText(Path.Combine(sweep, "concurrency_4", "gpu_telemetry_export.jsonl"), "{\"gpu\":0}\n");
            Assert.True(AiperfDashboard.HasGpuReadings(runs));
        }
        finally { Directory.Delete(tmp, true); }
    }

    static void Pump()
    {
        Dispatcher.UIThread.RunJobs();
        Avalonia.Headless.AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Dispatcher.UIThread.RunJobs();
    }

    [AvaloniaFact]
    public void The_bar_waits_for_a_run_then_offers_the_dashboard_over_them()
    {
        var dash = new AiperfDashboard();
        var runs = new List<DashboardRun>();
        var bar = new AiperfDashboardBar("lab1", () => runs, dash);
        var w = new Window { Width = 900, Height = 300, Content = bar };
        w.Show();
        Pump();
        var open = bar.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AiperfDashboardOpen");
        var stop = bar.GetVisualDescendants().OfType<Button>().First(b => b.Name == "AiperfDashboardStop");
        string Status() => string.Join(" ", bar.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));
        Assert.False(open.IsEnabled);
        Assert.False(stop.IsVisible);
        Assert.Contains("once this lab has a benchmark run", Status());

        runs.Add(new DashboardRun("baseline", Fixture));
        runs.Add(new DashboardRun("cal-4000", Fixture));
        var what = bar.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == "What it runs");
        what.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Pump();
        Assert.True(open.IsEnabled);
        Assert.Contains("this lab's 2 runs", Status());
        Assert.Contains("aiperf plot \"$V\"/'baseline' \"$V\"/'cal-4000' --dashboard", Status());
        w.Close();
    }

    /// <summary>
    /// The real thing, in WSL: starts AIPerf's dashboard over the fixture run, waits until it answers, then stops it.
    /// About 20 seconds; runs only with TOKENPATH_WSL_TESTS=1 (it needs WSL with Lab 1's AIPerf venv).
    /// </summary>
    [Fact]
    public async Task The_dashboard_starts_in_WSL_answers_and_stops()
    {
        if (Environment.GetEnvironmentVariable("TOKENPATH_WSL_TESTS") != "1") { Assert.Skip("set TOKENPATH_WSL_TESTS=1 to start the real dashboard in WSL"); return; }
        var dash = new AiperfDashboard();
        string? opened = null;
        dash.OpenBrowser = url => opened = url;
        var runs = AiperfDashboard.RunsFor(new[] { ("fixture", Fixture) });
        var start = dash.StartAsync("lab1", runs);
        var until = DateTime.UtcNow.AddSeconds(150);
        while (dash.State != DashboardState.Running && !start.IsCompleted && DateTime.UtcNow < until) await Task.Delay(500, TestContext.Current.CancellationToken);
        Assert.True(dash.State == DashboardState.Running, $"state {dash.State}: {dash.Detail}\n{string.Join("\n", dash.RecentLines)}");
        Assert.Equal(dash.Url, opened);
        using (var http = new HttpClient())
            Assert.Contains("AIPerf", await http.GetStringAsync(dash.Url + "/_dash-layout", TestContext.Current.CancellationToken));
        await dash.StopAsync();
        await Task.WhenAny(start, Task.Delay(15000, TestContext.Current.CancellationToken));
        Assert.Equal(DashboardState.Off, dash.State);
        Assert.False(File.Exists(Path.Combine(Fixture, "plot_config.yaml")));
        Assert.Equal(2, Directory.GetFiles(Fixture).Length); // nothing written into the run folder
    }
}
