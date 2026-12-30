using System.Diagnostics;
using System.Text.Json.Nodes;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Lab 2's "Share your card's result": a small JSON for community/results, and the table built from them.</summary>
public class CardResultTests
{
    static string Fixture => Path.Combine(Paths.Root, "tests", "InferenceLabs.Tests", "Fixtures", "aiperf-run");
    static LabDef Lab2 => ContentLoader.LoadLabs().Single(l => l.Id == "lab2");

    /// <summary>A run of a step: AIPerf's export with the given ITL p50, and a server log naming the model and its weights.</summary>
    static string Run(string root, string step, double? itl, string? model = null, double? weightsGib = null, string? gpuCsv = null)
    {
        string dir = Path.Combine(root, "lab2", step);
        Directory.CreateDirectory(dir);
        if (itl is double i)
        {
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(Fixture, "profile_export_aiperf.json")))!.AsObject();
            json["inter_token_latency"]!["p50"] = i;
            File.WriteAllText(Path.Combine(dir, "profile_export_aiperf.json"), json.ToJsonString());
        }
        if (model is not null)
            File.WriteAllText(Path.Combine(dir, "server.log"),
                $"INFO non-default args: {{'model': '{model}', 'port': 8000}}\nINFO Model loading took {weightsGib:0.00} GiB memory and 3.1 seconds\n");
        if (gpuCsv is not null) File.WriteAllText(Path.Combine(dir, "gpu.csv"), gpuCsv);
        return dir;
    }

    static LabContext Measured(TempRuns tmp, bool both)
    {
        var ctx = new LabContext(Lab2, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        void Add(string step, string dir) => ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = DateTime.UtcNow, RunDir = dir });
        Add("gpu", Run(tmp.Dir, "gpu", null, gpuCsv: "name, driver_version, memory.total [MiB], memory.free [MiB]\nNVIDIA GeForce RTX 3070, 566.36, 8192 MiB, 6900 MiB\n"));
        Add("serve-small", Run(tmp.Dir, "serve-small", null, "Qwen/Qwen3-0.6B", 1.12));
        Add("floor-small", Run(tmp.Dir, "floor-small", 3.75));
        if (both)
        {
            Add("serve-big", Run(tmp.Dir, "serve-big", null, "Qwen/Qwen3-1.7B", 3.2));
            Add("floor-big", Run(tmp.Dir, "floor-big", 8.85));
        }
        return ctx;
    }

    static string Texts(Control c) => string.Join(" | ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public void With_both_BF16_models_the_report_offers_the_result_and_saves_it_for_a_pull_request()
    {
        using var tmp = new TempRuns();
        var ctx = Measured(tmp, both: true);
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Share your card's result", Texts(view));
        Assert.Contains("ms fixed per token", Texts(view));
        Assert.Contains("\"On my RTX 3070,", view.Markdown());

        var json = view.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"schema\": 1") == true).Text!;
        var r = CardResult.Parse(json);
        Assert.Null(r.Problem());
        Assert.Equal(("NVIDIA GeForce RTX 3070", "566.36", 8.0, 448.0, "vllm==0.19.1"), (r.Card, r.Driver, r.MemoryGb, r.SpecBandwidthGbs, r.Engine));
        Assert.Equal(["Qwen/Qwen3-0.6B", "Qwen/Qwen3-1.7B"], r.Models.Select(m => m.Model));
        // The line through (1.2 GB, 3.75 ms) and (3.44 GB, 8.85 ms): slope 2.28 ms/GB, so about 440 GB/s and 1.0 ms fixed.
        Assert.InRange(r.EffectiveBandwidthGbs, 420, 460);
        Assert.InRange(r.FixedCostMs, 0.9, 1.2);
        Assert.DoesNotContain(tmp.Dir, json);                         // nothing personal: no paths
        Assert.DoesNotContain(Environment.UserName, json, StringComparison.OrdinalIgnoreCase);

        // Saved into a folder of the test's own, never the repo's community/results.
        var before = CardResult.Folder;
        string folder = Path.Combine(tmp.Dir, "community-results");
        CardResult.Folder = () => folder;
        try
        {
            var view2 = new ReportView(ctx);
            w.Content = view2;
            Dispatcher.UIThread.RunJobs();
            var save = view2.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "CardResultSave");
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            string target = Path.Combine(folder, r.FileName());
            Assert.True(File.Exists(target));
            Assert.Equal(json, File.ReadAllText(target));
            var status = view2.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "CardResultStatus");
            Assert.StartsWith("Saved community/results/", status.Text);
            save.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.StartsWith("Replaced the earlier result from the same day", status.Text);
        }
        finally { CardResult.Folder = before; }
        w.Close();
    }

    static CardResult Good => new()
    {
        Card = "NVIDIA GeForce RTX 3070", CardId = "rtx-3070", MemoryGb = 8, SpecBandwidthGbs = 448, Driver = "566.36",
        Engine = "vllm==0.19.1", Date = "2026-12-29", FixedCostMs = 1.05, EffectiveBandwidthGbs = 440,
        Models = [new("Qwen/Qwen3-0.6B", 1.2, 3.75, "bf16"), new("Qwen/Qwen3-1.7B", 3.44, 8.85, "bf16")],
    };

    [Fact]
    public void A_result_never_carries_a_path_or_an_unpinned_engine()
    {
        Assert.Null(Good.Problem());
        Assert.Contains("local path", Good with { Models = [new("/home/someone/models/Qwen3-0.6B", 1.2, 3.75, "bf16"), Good.Models[1]] } is var p1 ? p1.Problem() : "");
        Assert.Contains("local path", (Good with { Models = [new("~/models/Qwen3-0.6B", 1.2, 3.75, "bf16"), Good.Models[1]] }).Problem());
        Assert.Contains("pinned vLLM release", (Good with { Engine = "git+https://token@github.com/vllm-project/vllm" }).Problem());
        Assert.Contains("pinned vLLM release", (Good with { Engine = "/mnt/c/wheels/vllm-0.19.1.whl" }).Problem());
        Assert.Contains("pinned vLLM release", (Good with { Engine = "vllm" }).Problem());
        Assert.Contains("platform", (Good with { Platform = "macos" }).Problem());
        Assert.Contains("unexpected characters", (Good with { Card = "RTX | 3070" }).Problem());
        Assert.Equal("vllm==0.19.1", CardResult.EngineFrom("0.19.1", "vllm"));
        Assert.Equal("vllm==0.20.0", CardResult.EngineFrom(null, "vllm==0.20.0"));
        Assert.Equal("", CardResult.EngineFrom(null, "vllm"));
    }

    [AvaloniaFact]
    public void A_card_picked_by_hand_isnt_put_on_another_cards_numbers()
    {
        using var tmp = new TempRuns();
        var ctx = Measured(tmp, both: true);
        ctx.App.PickGpu("rtx-4060-ti-8gb");                     // 8 GB like the 3070 step 1 read, at 288 GB/s
        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Not yet: step 1 read RTX 3070 (448 GB/s), but the lab used 288 GB/s from the RTX 4060 Ti", Texts(view));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "CardResultSave");
        // Typing the card's own bandwidth makes it the user's number: the result is offered, as the card step 1 read.
        ctx.SetParam("bandwidth", "448");
        var view2 = new ReportView(ctx);
        w.Content = view2;
        Dispatcher.UIThread.RunJobs();
        var json = view2.GetVisualDescendants().OfType<SelectableTextBlock>().Single(t => t.Text?.Contains("\"schema\": 1") == true).Text!;
        Assert.Equal("rtx-3070", CardResult.Parse(json).CardId);
        w.Close();
    }

    [AvaloniaFact]
    public void With_one_model_the_report_says_what_is_missing()
    {
        using var tmp = new TempRuns();
        var view = new ReportView(Measured(tmp, both: false));
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("Not yet: the fit needs two BF16 models (steps 5 and 8).", Texts(view));
        Assert.DoesNotContain(view.GetVisualDescendants().OfType<Button>(), b => b.Name == "CardResultSave");
        w.Close();
    }

    [Fact]
    public void The_community_table_takes_a_saved_result_and_rejects_a_broken_one()
    {
        // The table script runs on a copy of community/, so the repo's own README is never touched.
        string root = Path.Combine(Path.GetTempPath(), "tokenpath-community-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "tools", "community"));
            Directory.CreateDirectory(Path.Combine(root, "community", "results"));
            File.Copy(Path.Combine(Paths.Root, "tools", "community", "make_table.py"), Path.Combine(root, "tools", "community", "make_table.py"));
            File.Copy(Path.Combine(Paths.Root, "community", "README.md"), Path.Combine(root, "community", "README.md"));
            var good = new CardResult
            {
                Card = "NVIDIA GeForce RTX 3070", CardId = "rtx-3070", MemoryGb = 8, SpecBandwidthGbs = 448, Driver = "566.36",
                Engine = "vllm==0.19.1", Date = "2026-12-29", FixedCostMs = 1.05, EffectiveBandwidthGbs = 430,
                Models = [new("Qwen/Qwen3-0.6B", 1.2, 3.75, "bf16"), new("Qwen/Qwen3-1.7B", 3.44, 8.85, "bf16")],
                PeakThroughputTokS = 2100, PeakUsers = 32,
            };
            File.WriteAllText(Path.Combine(root, "community", "results", good.FileName()), good.ToJson());
            var (code, output) = Py(root, "");
            if (code == -1) Assert.Skip("python is not on PATH");
            Assert.Equal(0, code);
            string readme = File.ReadAllText(Path.Combine(root, "community", "README.md"));
            Assert.Contains("| RTX 3070 | 8 GB | 448 GB/s | 1.05 ms | 430 GB/s (96%) | 3.75 ms (Qwen3-0.6B) | 2,100 tok/s at 32 users | 566.36 · vllm==0.19.1 | 2026-12-29 |", readme);
            Assert.Equal(0, Py(root, "--check").code);

            File.WriteAllText(Path.Combine(root, "community", "results", "broken.json"), "{ \"schema\": 1, \"card\": \"X\" }");
            var (bad, msg) = Py(root, "--check");
            Assert.Equal(1, bad);
            Assert.Contains("broken.json: 'memoryGb' is missing", msg);
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    static (int code, string output) Py(string root, string args)
    {
        var psi = new ProcessStartInfo("python") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add("-I");
        psi.ArgumentList.Add(Path.Combine(root, "tools", "community", "make_table.py"));
        if (args.Length > 0) psi.ArgumentList.Add(args);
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
