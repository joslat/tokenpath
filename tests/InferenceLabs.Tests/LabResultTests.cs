using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Labs 3 and 5's "Share your card's result": declared by a share block in the lab's report, saved to
/// community/results/&lt;lab&gt;, and turned into a table per lab.</summary>
public class LabResultTests
{
    static string Fixture => Path.Combine(Paths.Root, "tests", "InferenceLabs.Tests", "Fixtures", "aiperf-run");
    const string SetupGpu = "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6";

    static LabDef Lab(string id) => ContentLoader.LoadLabs().Single(l => l.Id == id);
    static ReportShare Share(string id) => Lab(id).Report.Single(b => b.Type == "share").Share!;

    /// <summary>A step's run folder: an AIPerf export, a hit-rate file, a server log or a console log, as asked.</summary>
    static string RunDir(string root, string lab, string step, double? ttft = null, double? tokS = null, string? hits = null,
        int? kv = null, string? console = null)
    {
        string dir = Path.Combine(root, lab, step);
        Directory.CreateDirectory(dir);
        if (ttft is double t)
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "profile_export_aiperf.json")))!.AsObject();
            json["time_to_first_token"]!["p50"] = t;
            if (tokS is double s) json["output_token_throughput"]!["avg"] = s;
            File.WriteAllText(Path.Combine(dir, "profile_export_aiperf.json"), json.ToJsonString());
        }
        if (hits is not null) File.WriteAllText(Path.Combine(dir, "hits.txt"), hits);
        if (kv is int k) File.WriteAllText(Path.Combine(dir, "server.log"), string.Create(System.Globalization.CultureInfo.InvariantCulture, $"INFO GPU KV cache size: {k:N0} tokens\nINFO Application startup complete.\n"));
        if (console is not null) File.WriteAllText(Path.Combine(dir, "console.log"), console);
        return dir;
    }

    static LabContext Lab3Measured(TempRuns tmp, bool many = true, bool setup = true)
    {
        if (setup) File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), JsonSerializer.Serialize(new ReadyReport { Gpu = SetupGpu }));
        var ctx = new LabContext(Lab("lab3"), new AppState(new Glossary()));
        AddLab3Runs(ctx, tmp, many);
        return ctx;
    }

    /// <summary>Lab 3 measured in its normal order, half an hour ago, one step a minute.</summary>
    static void AddLab3Runs(LabContext ctx, TempRuns tmp, bool many = true)
    {
        ctx.Notebook.ReportOpened = true;
        var t0 = DateTime.UtcNow.AddMinutes(-30);
        int i = 0;
        void Add(string step, string dir) => ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = t0.AddMinutes(i++), RunDir = dir, Params = ctx.ParamSnapshot() });
        Add("check", RunDir(tmp.Dir, "lab3", "check", console: "Lab 2's venv is here.\nvLLM 0.19.1\nQwen/Qwen3-0.6B is in the cache.\n"));
        Add("serve-cache", RunDir(tmp.Dir, "lab3", "serve-cache", kv: 20_000));
        Add("shared-cache", RunDir(tmp.Dir, "lab3", "shared-cache", ttft: 60, tokS: 900, hits: "prefix cache: 140,000 of 168,000 prompt tokens (83.3%)"));
        if (many) Add("many", RunDir(tmp.Dir, "lab3", "many", ttft: 240, tokS: 600, hits: "prefix cache: 50,000 of 192,000 prompt tokens (26.0%)"));
        Add("serve-nocache", RunDir(tmp.Dir, "lab3", "serve-nocache", kv: 20_000));
        Add("shared-nocache", RunDir(tmp.Dir, "lab3", "shared-nocache", ttft: 300, tokS: 700, hits: "prefix cache: 0 of 168,000 prompt tokens (0.0%)"));
    }

    static string Texts(Control c) => string.Join(" | ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    static (ReportView view, Window w) Show(LabContext ctx)
    {
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return (view, w);
    }

    [AvaloniaFact]
    public void Lab_3s_report_offers_its_result_and_saves_it_in_its_own_folder()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        var (view, w) = Show(ctx);
        Assert.Contains("Share your card's result", Texts(view));
        Assert.Contains("first tokens came 5.0× faster", Texts(view));
        var json = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab3\"") == true).Text!;
        var r = LabResult.Parse(json);
        Assert.Null(r.Problem(Share("lab3")));
        Assert.Equal(("NVIDIA GeForce RTX 3070", "rtx-3070", 8.0, "566.36", "vllm==0.19.1", "Qwen/Qwen3-0.6B"),
            (r.Card, r.CardId, r.MemoryGb, r.Driver, r.Engine, r.Model));
        Assert.Equal(4000, r.Settings["prefixTokens"]);
        Assert.Equal(16, r.Settings["prefixPool"]);
        Assert.Equal(20_000, r.Results["kvTokens"]);
        Assert.Equal(5.0, r.Results["ttftSpeedup"]);
        Assert.Equal(26.0, r.Results["hitRateManyPct"]);
        Assert.Equal(5.0, r.Results["prefixesFit"]);
        Assert.DoesNotContain(tmp.Dir, json);
        Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);

        var before = LabResult.Folder;
        string folder = Path.Combine(tmp.Dir, "community-results");
        LabResult.Folder = lab => Path.Combine(folder, lab);
        try
        {
            var view2 = new ReportView(ctx);
            w.Content = view2;
            Dispatcher.UIThread.RunJobs();
            var save = view2.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CardResultSave");
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            string target = Path.Combine(folder, "lab3", r.FileName());
            Assert.True(File.Exists(target));
            Assert.Equal(json, File.ReadAllText(target));
            var status = view2.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CardResultStatus");
            Assert.StartsWith("Saved community/results/lab3/rtx-3070-", status.Text);
        }
        finally { LabResult.Folder = before; }
        w.Close();
    }

    [AvaloniaFact]
    public void Without_step_4_Lab_3_says_what_is_missing()
    {
        using var tmp = new TempRuns();
        var (view, w) = Show(Lab3Measured(tmp, many: false));
        Assert.Contains("Not yet: From the cache, many prefixes isn't measured yet.", Texts(view));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "CardResultSave");
        w.Close();
    }

    [AvaloniaFact]
    public void Without_Setups_reading_of_the_card_nothing_is_offered()
    {
        using var tmp = new TempRuns();
        var (view, w) = Show(Lab3Measured(tmp, setup: false));
        Assert.Contains("Not yet: Setup hasn't read the card yet: run its checks.", Texts(view));
        w.Close();
    }

    /// <summary>Lab 5's sweep counts only against vLLM: the last server ready before it decides.</summary>
    [AvaloniaFact]
    public void Lab_5s_result_needs_the_sweep_to_have_run_against_vLLM_not_NIM()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), JsonSerializer.Serialize(new ReadyReport { Gpu = SetupGpu }));
        var ctx = new LabContext(Lab("lab5"), new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        var t0 = DateTime.UtcNow.AddMinutes(-30);
        void Add(string step, string dir, int minute) => ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = t0.AddMinutes(minute), RunDir = dir, Params = ctx.ParamSnapshot() });
        // Station 1 comes first, before any server: its reading is never checked against one.
        Add("gpu5", RunDir(tmp.Dir, "lab5", "gpu5", console: "decode floor: 1.2 GB / 448 GB/s = 2.69 ms\n"), -1);
        Add("check", RunDir(tmp.Dir, "lab5", "check", console: "vLLM 0.19.1\n"), 0);
        Add("vllm", RunDir(tmp.Dir, "lab5", "vllm", kv: 24_928), 1);
        string sweep = Path.Combine(tmp.Dir, "lab5", "sweep");
        foreach (var (users, ttft, tok) in new[] { (1, 30.0, 250.0), (4, 60.0, 900.0), (16, 400.0, 2400.0) })
        {
            string sub = Path.Combine(sweep, $"concurrency_{users}");
            Directory.CreateDirectory(sub);
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "profile_export_aiperf.json")))!.AsObject();
            json["time_to_first_token"]!["p50"] = ttft;
            json["inter_token_latency"]!["p50"] = 3.6;
            json["output_token_throughput"]!["avg"] = tok;
            File.WriteAllText(Path.Combine(sub, "profile_export_aiperf.json"), json.ToJsonString());
        }
        Add("nim", RunDir(tmp.Dir, "lab5", "nim"), 2);      // NIM became ready after vLLM, before the sweep
        Add("sweep", sweep, 3);

        var (view, w) = Show(ctx);
        Assert.Matches(@"Not yet: step \d+ ran against step \d+ \(Try to serve it through the NIM\), not step \d+ \(Serve the model with vLLM\): start step \d+, then run step \d+ again\.", Texts(view));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "CardResultSave");

        // vLLM started again after NIM, then the sweep: the result is offered.
        Add("vllm", RunDir(tmp.Dir, "lab5", "vllm"), 4);
        ctx.Notebook.Runs.RemoveAll(r => r.StepId == "sweep");
        Add("sweep", sweep, 5);
        var view2 = new ReportView(ctx);
        w.Content = view2;
        Dispatcher.UIThread.RunJobs();
        var text = view2.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab5\"") == true).Text!;
        var r = LabResult.Parse(text);
        Assert.Null(r.Problem(Share("lab5")));
        Assert.Equal(3.6, r.Results["itlOneUserMs"]);
        Assert.Equal(2400, r.Results["peakThroughputTokS"]);
        Assert.Equal(16, r.Results["topLevelUsers"]);
        Assert.Equal(300, r.Settings["ttftTargetMs"]);
        Assert.Equal(2.69, r.Results["floorMs"]);            // station 1 ran before any server, as the lab orders it
        Assert.Equal(4, r.Results["kneeUsers"]);             // TTFT 400 ms at 16 users is past the 300 ms target

        // A new target after the sweep changes nothing: the knee and the target are both the sweep's.
        ctx.Notebook.Params["ttft_slo"] = "500";
        var view3 = new ReportView(ctx);
        w.Content = view3;
        Dispatcher.UIThread.RunJobs();
        var r3 = LabResult.Parse(view3.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab5\"") == true).Text!);
        Assert.Equal((300.0, 4.0), (r3.Settings["ttftTargetMs"], r3.Results["kneeUsers"]));

        // Observe's Start vLLM runs step 11 again later, with another KV cache: the result, the KV tile and the KV
        // prediction row all keep the start that answered the sweep, and the header says so.
        Add("vllm", RunDir(tmp.Dir, "lab5", "vllm-observe", kv: 30_000), 9);
        var view4 = new ReportView(ctx);
        w.Content = view4;
        Dispatcher.UIThread.RunJobs();
        var r4 = LabResult.Parse(view4.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab5\"") == true).Text!);
        Assert.Equal(24_928, r4.Results["kvTokens"]);
        var all = Texts(view4);
        Assert.Contains("24,928", all);
        Assert.DoesNotContain("30,000", all);
        Assert.Contains("the start that answered them, even if it was started again since", all);
        Assert.Null(ctx.Pinned);
        w.Close();
    }

    /// <summary>The model and the KV cache come from the server start that answered the measurements: later starts (such
    /// as Observe's Start vLLM makes for Lab 5), with the same settings or others, change nothing in the result, nor in
    /// the report's sentences around it.</summary>
    [AvaloniaFact]
    public void Later_server_starts_leave_the_result_on_the_start_that_answered()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        // The same settings, with a slightly different KV cache (free memory differs at each start); then other settings.
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "serve-cache", StartedUtc = DateTime.UtcNow, RunDir = RunDir(tmp.Dir, "lab3", "serve-cache2", kv: 21_000), Params = ctx.ParamSnapshot() });
        ctx.Notebook.Params["max_len"] = "4096";
        ctx.Notebook.Params["model"] = "Qwen/Qwen3-1.7B";
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "serve-cache", StartedUtc = DateTime.UtcNow.AddSeconds(1), RunDir = RunDir(tmp.Dir, "lab3", "serve-cache3", kv: 19_000), Params = ctx.ParamSnapshot() });
        var (view, w) = Show(ctx);
        var r = LabResult.Parse(view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab3\"") == true).Text!);
        Assert.Null(r.Problem(Share("lab3")));
        Assert.Equal(("Qwen/Qwen3-0.6B", 20_000.0), (r.Model, r.Results["kvTokens"]));     // the start that answered steps 3 and 4
        Assert.Equal(5, r.Results["prefixesFit"]);                                         // 20,000 ÷ 4,000, not 19,000's
        Assert.Contains("competing for room for about 5.0,", Texts(view));                  // the summary above the JSON agrees
        Assert.DoesNotContain("about 4.8", Texts(view));
        Assert.DoesNotContain("4.75", Texts(view));                                          // nor the fit prediction row
        Assert.DoesNotContain("19,000", Texts(view));                                        // nor the KV tile
        Assert.Null(ctx.Pinned);                                                           // nothing stays pinned after the build
        w.Close();
    }

    /// <summary>A server that had stopped before a measured step started didn't answer it, even with no other server
    /// started since: its record carries its stop. One stopped after the measurements did.</summary>
    [AvaloniaFact]
    public void A_server_stopped_before_a_step_ran_did_not_answer_it()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        var serve = ctx.Notebook.Latest("serve-cache")!;
        serve.EndedUtc = ctx.Notebook.Latest("many")!.StartedUtc.AddSeconds(5);          // stopped after step 4: fine
        var (view, w) = Show(ctx);
        var r = LabResult.Parse(view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"lab\": \"lab3\"") == true).Text!);
        Assert.Null(r.Problem(Share("lab3")));

        serve.EndedUtc = ctx.Notebook.Latest("shared-cache")!.StartedUtc.AddSeconds(-5); // stopped before step 3
        var view2 = new ReportView(ctx);
        w.Content = view2;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Not yet: step 3 ran when no server of this lab was running: start step 2 (Start vLLM (prefix caching on, the default)), then run step 3 again.", Texts(view2));
        w.Close();
    }

    /// <summary>Records without a stop (older notebooks, a killed app) don't count as running forever: each ended at the
    /// latest when the next of the lab's servers started. So a step run after the last start stopped had no server.</summary>
    [AvaloniaFact]
    public void A_server_recorded_without_a_stop_ended_when_the_next_one_started()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);                                  // all its server records have no stop
        var t0 = ctx.Notebook.Latest("check")!.StartedUtc;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "serve-cache", StartedUtc = t0.AddMinutes(6), EndedUtc = t0.AddMinutes(7),
            RunDir = RunDir(tmp.Dir, "lab3", "serve-cache-again", kv: 20_000), Params = ctx.ParamSnapshot() });
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "shared-cache", StartedUtc = t0.AddMinutes(8),
            RunDir = RunDir(tmp.Dir, "lab3", "shared-cache-again", ttft: 60, tokS: 900, hits: "prefix cache: 140,000 of 168,000 prompt tokens (83.3%)"), Params = ctx.ParamSnapshot() });
        var share = Share("lab3");
        Assert.Null(ctx.AnsweredBy(share, ctx.Notebook.Latest("shared-cache")!));
        Assert.Equal(t0.AddMinutes(1), ctx.AnsweredBy(share, ctx.Notebook.Runs.First(r => r.StepId == "shared-cache"))!.StartedUtc);
        var (view, w) = Show(ctx);
        Assert.Contains("Not yet: step 3 ran when no server of this lab was running: start step 2 (Start vLLM (prefix caching on, the default)), then run step 3 again.", Texts(view));
        w.Close();
    }

    /// <summary>On the Run tab, a server started again since it answered the measurements says what the report reads:
    /// its card shows the latest start's number, as its console does, and the earlier start's beside it.</summary>
    [AvaloniaFact]
    public void A_server_started_again_says_on_its_card_which_start_the_report_reads()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), JsonSerializer.Serialize(new ReadyReport { Gpu = SetupGpu }));
        var lab = new LabView(Lab("lab3"), new AppState(new Glossary()));
        var w = new Window { Width = 1300, Height = 900, Content = lab };
        w.Show();
        lab.SelectTab("run");
        Dispatcher.UIThread.RunJobs();
        AddLab3Runs(lab.Ctx, tmp);
        lab.Ctx.RaiseRunCompleted("many");
        Dispatcher.UIThread.RunJobs();
        var serve = lab.Ctx.Steps.Single(s => s.Id == "serve-cache");
        Assert.DoesNotContain("the report reads", Texts(serve));                           // the latest start answered them

        lab.Ctx.Notebook.Runs.Add(new RunRecord { StepId = "serve-cache", StartedUtc = DateTime.UtcNow, RunDir = RunDir(tmp.Dir, "lab3", "serve-cache-later", kv: 19_000), Params = lab.Ctx.ParamSnapshot() });
        lab.Ctx.RaiseRunCompleted("shared-cache");
        Dispatcher.UIThread.RunJobs();
        var card = Texts(serve);
        Assert.Contains("measured: 4.75", card);
        Assert.Matches(@"the report reads 5, from this server's start at \d+ \w+ \d\d:\d\d, which answered steps 3 and 4", card);
        Assert.Null(lab.Ctx.Pinned);
        w.Close();
    }

    /// <summary>Steps 3 and 4 answered by two starts of step 2 can't share one KV cache figure.</summary>
    [AvaloniaFact]
    public void Steps_answered_by_different_server_starts_are_named()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        var three = ctx.Notebook.Latest("shared-cache")!.StartedUtc;
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "serve-cache", StartedUtc = three.AddSeconds(30), RunDir = RunDir(tmp.Dir, "lab3", "serve-cache-mid", kv: 21_000), Params = ctx.ParamSnapshot() });
        var (view, w) = Show(ctx);
        Assert.Contains("Not yet: steps 3 and 4 ran against different starts of step 2 (Start vLLM (prefix caching on, the default)), each with its own model, settings and KV cache (sized from the memory free at that start): run them again after one start.", Texts(view));
        w.Close();
    }

    /// <summary>Every step a result reads, and every server it maps, must have run with the result's model and shared
    /// settings: the whole lab done with one model, then steps 2 to 4 again with another, leaves steps 5 and 6 behind.</summary>
    [AvaloniaFact]
    public void Steps_left_from_another_model_or_setting_are_named_to_run_again()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        ctx.Notebook.Params["model"] = "Qwen/Qwen3-1.7B";
        var t = DateTime.UtcNow;
        void Again(string step, string dir, int s) => ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = t.AddSeconds(s), RunDir = dir, Params = ctx.ParamSnapshot() });
        Again("serve-cache", RunDir(tmp.Dir, "lab3", "serve-cache-b", kv: 18_000), 1);
        Again("shared-cache", RunDir(tmp.Dir, "lab3", "shared-cache-b", ttft: 70, tokS: 800, hits: "prefix cache: 140,000 of 168,000 prompt tokens (83.3%)"), 2);
        Again("many", RunDir(tmp.Dir, "lab3", "many-b", ttft: 250, tokS: 550, hits: "prefix cache: 40,000 of 192,000 prompt tokens (20.8%)"), 3);
        var (view, w) = Show(ctx);
        Assert.Contains("Not yet: step 5 (Start vLLM with prefix caching off) ran with the model Qwen/Qwen3-0.6B, not Qwen/Qwen3-1.7B (as step 2 ran for steps 3 and 4); step 6 differs in it or another setting: run steps 5 and 6 again with the same values.", Texts(view));

        // A shared setting changed for one step only (step 6 run again with 8 users): that step is named.
        ctx.Notebook.Params["model"] = "Qwen/Qwen3-0.6B";
        ctx.Notebook.Runs.RemoveAll(r => r.StartedUtc >= t || r.StepId == "shared-nocache");
        ctx.Notebook.Params["users"] = "8";
        Again("shared-nocache", RunDir(tmp.Dir, "lab3", "shared-nocache-c", ttft: 300, tokS: 700, hits: "prefix cache: 0 of 168,000 prompt tokens (0.0%)"), 3);
        ctx.Notebook.Params.Remove("users");
        var view2 = new ReportView(ctx);
        w.Content = view2;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Not yet: step 6 (The same agents, no cache) ran with \"Users at once\" 8, not 4 (as step 3 ran): run it again with the same values.", Texts(view2));

        // With the box itself moved on to 8, running step 6 again as it stands would repeat the mismatch: say to set it back.
        ctx.Notebook.Params["users"] = "8";
        var view3 = new ReportView(ctx);
        w.Content = view3;
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Not yet: step 6 (The same agents, no cache) ran with \"Users at once\" 8, not 4 (as step 3 ran): set \"Users at once\" back to 4 and run it again.", Texts(view3));
        w.Close();
    }

    /// <summary>Lab 3's numbers each need their own server: the cached ones the server with the cache on.</summary>
    [AvaloniaFact]
    public void Lab_3s_cached_numbers_must_come_from_the_server_with_the_cache_on()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        // Step 3 run again after step 5 started the server with the cache off: its numbers are the cache-off ones.
        ctx.Notebook.Runs.RemoveAll(r => r.StepId == "shared-cache");
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "shared-cache", StartedUtc = DateTime.UtcNow, RunDir = RunDir(tmp.Dir, "lab3", "shared-cache"), Params = ctx.ParamSnapshot() });
        var (view, w) = Show(ctx);
        Assert.Contains("Not yet: step 3 ran against step 5 (Start vLLM with prefix caching off), not step 2 (Start vLLM (prefix caching on, the default)): start step 2, then run step 3 again.", Texts(view));
        w.Close();
    }

    /// <summary>The engine's message names the lab's own vLLM check, by number and title.</summary>
    [AvaloniaFact]
    public void A_missing_engine_version_points_at_the_labs_own_check_step()
    {
        using var tmp = new TempRuns();
        var ctx = Lab3Measured(tmp);
        File.WriteAllText(Path.Combine(ctx.Notebook.Latest("check")!.RunDir, "console.log"), "Lab 2's venv is here.\n");
        var (view, w) = Show(ctx);
        Assert.Contains("such as vllm==0.19.1: run step 1 (Check vLLM and the model) again.", Texts(view));
        w.Close();
    }

    static LabResult Good => new()
    {
        Lab = "lab3", Card = "NVIDIA GeForce RTX 3070", CardId = "rtx-3070", MemoryGb = 8, Driver = "566.36",
        Engine = "vllm==0.19.1", Date = "2026-12-30", Model = "Qwen/Qwen3-0.6B",
        Settings = new(StringComparer.Ordinal) { ["prefixTokens"] = 4000, ["newTokens"] = 400, ["outputTokens"] = 100, ["users"] = 4, ["prefixPool"] = 16 },
        Results = new(StringComparer.Ordinal)
        {
            ["kvTokens"] = 20000, ["prefixesFit"] = 5, ["ttftCachedMs"] = 60, ["ttftUncachedMs"] = 300, ["ttftSpeedup"] = 5,
            ["hitRateOnePrefixPct"] = 83.3, ["hitRateManyPct"] = 26, ["throughputGainPct"] = 28.6,
        },
    };

    [Fact]
    public void A_lab_result_never_carries_a_path_an_unpinned_engine_or_a_key_the_lab_doesnt_declare()
    {
        var share = Share("lab3");
        Assert.Null(Good.Problem(share));
        Assert.Contains("local path", (Good with { Model = "/home/someone/models/Qwen3-0.6B" }).Problem(share));
        Assert.Contains("pinned vLLM release", (Good with { Engine = "git+https://token@github.com/vllm-project/vllm" }).Problem(share));
        Assert.Contains("unexpected characters", (Good with { Card = "RTX | 3070" }).Problem(share));
        var extra = new SortedDictionary<string, double>(Good.Results, StringComparer.Ordinal) { ["secret"] = 1 };
        Assert.Contains("unknown result secret", (Good with { Results = extra }).Problem(share));
        var missing = new SortedDictionary<string, double>(Good.Results, StringComparer.Ordinal);
        missing.Remove("hitRateManyPct");
        Assert.Contains("isn't measured yet", (Good with { Results = missing }).Problem(share));
        var noSetting = new SortedDictionary<string, double>(Good.Settings, StringComparer.Ordinal);
        noSetting.Remove("users");
        Assert.Contains("the setting Users at once is missing", (Good with { Settings = noSetting }).Problem(share));
        Assert.Equal("rtx-3070-qwen3-0.6b-2026-12-30.json", Good.FileName());
    }

    [Fact]
    public void The_community_tables_take_a_lab_result_and_reject_a_broken_one()
    {
        string root = Path.Combine(Path.GetTempPath(), "tokenpath-community-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tools", "community"));
            Directory.CreateDirectory(Path.Combine(root, "community", "results", "lab3"));
            Directory.CreateDirectory(Path.Combine(root, "content", "labs"));
            File.Copy(Path.Combine(Paths.Root, "tools", "community", "make_table.py"), Path.Combine(root, "tools", "community", "make_table.py"));
            File.Copy(Path.Combine(Paths.Root, "community", "README.md"), Path.Combine(root, "community", "README.md"));
            foreach (var lab in new[] { "lab3", "lab5" })
                File.Copy(Path.Combine(Paths.Content, "labs", lab + ".json"), Path.Combine(root, "content", "labs", lab + ".json"));
            File.WriteAllText(Path.Combine(root, "community", "results", "lab3", Good.FileName()), Good.ToJson());
            var (code, output) = Py(root, "");
            if (code == -1) Assert.Skip("python is not on PATH");
            Assert.True(code == 0, output);
            string readme = File.ReadAllText(Path.Combine(root, "community", "README.md"));
            Assert.Contains("| RTX 3070 | 8 GB | Qwen3-0.6B | 20,000 | ×5.0 | 83% | 26% | +29% | Shared prefix 4,000 tokens · New tokens per request 400 tokens · Output tokens 100 tokens · Users at once 4 · Different prefixes (step 4) 16 | 566.36 · vllm==0.19.1 | 2026-12-30 |", readme);
            Assert.Equal(0, Py(root, "--check").code);

            File.WriteAllText(Path.Combine(root, "community", "results", "lab3", "broken.json"),
                Good.ToJson().Replace("\"Qwen/Qwen3-0.6B\"", "\"/home/someone/Qwen3-0.6B\""));
            var (bad, msg) = Py(root, "--check");
            Assert.Equal(1, bad);
            Assert.Contains("lab3/broken.json: the model must be a Hugging Face id", msg);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static (int code, string output) Py(string root, string args)
    {
        var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add(Path.Combine(root, "tools", "community", "make_table.py"));
        if (args.Length > 0) psi.ArgumentList.Add(args);
        psi.Environment["PYTHONIOENCODING"] = "utf-8";
        try
        {
            using var p = Process.Start(psi)!;
            string o = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
            p.WaitForExit(30_000);
            return (p.ExitCode, o);
        }
        catch (System.ComponentModel.Win32Exception) { return (-1, ""); }
    }
}
