using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceSizer.Core;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>The lab planner: what each lab runs on a card, by its memory (content/plans/tiers.json).</summary>
public class LabPlannerTests
{
    static TierPlanner Tiers => TierPlanner.Load(Path.Combine(Paths.Content, "plans", "tiers.json"));
    static LabDef Lab(string id) => ContentLoader.LoadLabs().Single(l => l.Id == id);
    static GpuRegistry Cards => GpuRegistry.Load(Path.Combine(Paths.Content, "gpus"));

    static void SetupSaw(TempRuns tmp, string gpuLine) =>
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(new ReadyReport { Gpu = gpuLine }));

    [Fact]
    public void Every_planned_value_and_idea_names_a_parameter_of_its_lab_and_the_8_GB_plan_is_the_labs_defaults()
    {
        var labs = ContentLoader.LoadLabs().ToDictionary(l => l.Id);
        var tiers = Tiers.Tiers;
        Assert.True(tiers.Count >= 4);
        Assert.Empty(tiers[0].Labs);                        // the labs' own defaults are the 8 GB plan
        foreach (var t in tiers)
            foreach (var (labId, plan) in t.Labs)
            {
                Assert.True(labs.ContainsKey(labId), $"{t.Id}: no lab {labId}");
                var ids = labs[labId].Params.Select(p => p.Id).ToHashSet();
                foreach (var (k, v) in plan.Values)
                {
                    Assert.Contains(k, ids);
                    Assert.Null(labs[labId].Params.Single(p => p.Id == k).Gpu);   // a value is the card's or the plan's, not both
                    Assert.NotEqual(labs[labId].Params.Single(p => p.Id == k).Default, v.Value);
                }
                foreach (var idea in plan.Ideas)
                    foreach (var k in idea.Values.Keys) Assert.Contains(k, ids);
            }
    }

    [Theory]
    [InlineData("rtx-3070", "8gb")]
    [InlineData("rtx-3080", "8gb")]
    [InlineData("rtx-3060", "12gb")]
    [InlineData("rtx-4060-ti-16gb", "16gb")]
    [InlineData("rtx-4090", "24gb")]
    [InlineData("rtx-5090", "32gb")]
    public void Each_card_gets_the_tier_of_its_memory(string card, string tier)
    {
        var g = Cards.ById(card);
        Assert.NotNull(g);
        Assert.Equal(tier, Tiers.TierFor(g!)?.Id);
    }

    [Fact]
    public void Lab_3s_pool_stays_about_three_times_what_fits_and_requests_2_5_per_prefix()
    {
        // The step only shows eviction when the pool overflows the KV cache: about 20,000 tokens on 8 GB, plus some
        // 9,360 per extra GB for Qwen3-0.6B. Each tier keeps the 8 GB plan's proportions.
        foreach (var t in Tiers.Tiers.Skip(1))
        {
            var plan = t.Labs["lab3"];
            double kv = 20_000 + (t.MinMemoryGb + 1 - 8) * 9_362;
            double fit = kv / 4000, pool = double.Parse(plan.Values["pool"].Value), req = double.Parse(plan.Values["requests"].Value);
            Assert.InRange(pool / fit, 2.2, 3.6);
            Assert.Equal(2.5, req / pool, 1);
        }
    }

    [Fact]
    public void A_bigger_planner_wins_and_no_card_plans_nothing()
    {
        var g = Cards.ById("rtx-4090")!;
        var mine = new OneCard();
        Assert.Equal("mine", LabPlanners.PlanFor([Tiers, mine], g, "lab3").Source);
        Assert.Contains("24 GB-class", LabPlanners.PlanFor([Tiers], g, "lab3").Source);
        Assert.Same(LabPlan.None, LabPlanners.PlanFor([Tiers, mine], null, "lab3"));
        Assert.True(LabPlanners.PlanFor([Tiers], g, "lab9").IsEmpty);
    }

    sealed class OneCard : ILabPlanner
    {
        public int Priority => 50;
        public bool CanPlan(GpuProfile gpu, string labId) => gpu.Id == "rtx-4090";
        public LabPlan Plan(GpuProfile gpu, string labId) => new("mine", new Dictionary<string, PlanValue>(), []);
    }

    [Theory]
    [InlineData("""{ "tiers": [ { "id": "a", "label": "x", "minMemoryGb": 4 } ] }""", "must start at 0 GB")]
    [InlineData("""{ "tiers": [ { "id": "a", "label": "x", "minMemoryGb": 0 }, { "id": "b", "label": "y", "minMemoryGb": 0 } ] }""", "go up in memory")]
    [InlineData("""{ "tiers": [ { "id": "a", "label": "x", "minMemoryGb": 0, "labs": { "lab3": { "values": { "pool": { "value": "8" } } } } } ] }""", "the reason")]
    [InlineData("""{ "tiers": [ { "id": "a", "label": "x", "minMemoryGb": 0, "lab": {} } ] }""", "unknown key \"lab\"")]
    [InlineData("""{ "tiers": [ { "id": "a", "label": "x", "minMemoryGb": 0, "labs": { "lab2": { "ideas": [ { "title": "t", "text": "x", "values": {} } ] } } } ] }""", "needs the values")]
    public void A_broken_tiers_file_says_what_is_wrong(string json, string expected)
    {
        var e = Assert.Throws<FormatException>(() => TierPlanner.Parse(json));
        Assert.Contains(expected, e.Message);
    }

    [Fact]
    public void A_16_GB_card_runs_Lab_3_and_Lab_5_to_its_plan_and_the_3070_keeps_the_labs_values()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        Assert.Null(app.PlanError);
        var lab3 = new LabContext(Lab("lab3"), app);
        var lab5 = new LabContext(Lab("lab5"), app);
        Assert.Equal(("16", "40"), (lab3.Param("pool"), lab3.Param("requests")));
        Assert.Null(lab3.FromPlan("pool"));
        Assert.Equal("1,2,4,8,16,32,64", lab5.Param("levels"));

        app.PickGpu("rtx-4060-ti-16gb");
        Assert.Equal(("72", "180"), (lab3.Param("pool"), lab3.Param("requests")));
        Assert.Contains("24 prefixes", lab3.FromPlan("pool")?.Why);
        Assert.Contains("--num-prefix-prompts 72", lab3.Expand(lab3.Lab.Sections.SelectMany(s => s.Steps).Single(s => s.Id == "many").Command, "/tmp/x"));
        Assert.Equal("1,2,4,8,16,32,64,128,256", lab5.Param("levels"));

        // Your own value wins over the plan; setting the plan's value again forgets yours.
        lab3.SetParam("pool", "30");
        Assert.Equal("30", lab3.Param("pool"));
        Assert.Null(lab3.FromPlan("pool"));
        lab3.SetParam("pool", "72");
        Assert.False(lab3.Notebook.Params.ContainsKey("pool"));
        app.PickGpu(null);
        Assert.Equal("16", lab3.Param("pool"));
    }

    static string Texts(Control c) => string.Join(" | ", c.GetVisualDescendants().OfType<TextBlock>().Select(t => t.Text));

    [AvaloniaFact]
    public void Lab_2_offers_a_bigger_model_on_a_24_GB_card_and_Use_it_sets_it()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        var lab = new LabView(Lab("lab2"), app);
        var w = new Window { Width = 1300, Height = 900, Content = lab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var ideas = lab.GetVisualDescendants().OfType<StackPanel>().Single(s => s.Name == "PlanIdeas");
        Assert.False(ideas.IsVisible);                      // an 8 GB card: the lab's own models

        app.PickGpu("rtx-4090");
        for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
        Assert.True(ideas.IsVisible);
        Assert.Contains("An 8B in BF16: Qwen3-8B", Texts(ideas));
        var use = ideas.GetVisualDescendants().OfType<Button>().First(b => b.Name == "PlanIdeaUse");
        use.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
        Assert.Equal("Qwen/Qwen3-8B", lab.Ctx.Param("model_big"));
        Assert.Contains("In use ✓", ideas.GetVisualDescendants().OfType<Button>().Select(b => b.Content as string));
        Assert.Contains(lab.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "Qwen/Qwen3-8B");
        w.Close();
    }

    [AvaloniaFact]
    public void Lab_3_says_its_pool_comes_from_the_plan_and_its_prediction_names_the_pool()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        var lab = new LabView(Lab("lab3"), app);
        var w = new Window { Width = 1300, Height = 900, Content = lab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var from = lab.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ParamFrom_pool");
        Assert.False(from.IsVisible);
        Assert.Contains("Prompt tokens from the cache, 16 prefixes (%)", Texts(lab));

        app.PickGpu("rtx-3090");
        for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
        Assert.True(from.IsVisible);
        Assert.StartsWith("From the plan for 24 GB-class cards:", from.Text);
        Assert.Contains(lab.GetVisualDescendants().OfType<TextBox>(), t => t.Text == "128");
        Assert.Contains("Prompt tokens from the cache, 128 prefixes (%)", Texts(lab));
        Assert.Empty(lab.Ctx.Notebook.Params);              // the plan's values are never saved as yours
        w.Close();
    }
    [Fact]
    public void A_report_quotes_the_pool_the_run_used_not_todays_plan()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        var ctx = new LabContext(Lab("lab3"), app);
        // Step 4 ran with 16 prefixes; then a 16 GB card was picked and the plan says 72.
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "many", StartedUtc = DateTime.UtcNow, RunDir = tmp.Dir, Params = ctx.ParamSnapshot() });
        app.PickGpu("rtx-4060-ti-16gb");
        Assert.Equal("72", ctx.Param("pool"));
        Assert.Equal("16", ctx.ParamAtRun("pool", "many"));
        var view = new ReportView(ctx);
        Assert.Equal(16, view.ValueOf("pool").n);
        Assert.Equal("RTX 4060 Ti (16 GB)", view.ValueOf("gpu").s);
        // A run recorded before parameters were kept falls back to today's value.
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "many", StartedUtc = DateTime.UtcNow.AddSeconds(1), RunDir = tmp.Dir });
        Assert.Equal("72", ctx.ParamAtRun("pool", "many"));
    }

    [AvaloniaFact]
    public void A_bigger_model_kept_after_switching_to_a_smaller_card_is_flagged()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        app.PickGpu("rtx-4090");
        var lab = new LabView(Lab("lab2"), app);
        var w = new Window { Width = 1300, Height = 900, Content = lab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        lab.Ctx.ApplyIdea(lab.Ctx.Plan.Ideas.First(i => i.Values["model_big"] == "Qwen/Qwen3-8B"));
        app.PickGpu(null);                                   // back to the 8 GB card in this PC
        for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
        Assert.Equal("Qwen/Qwen3-8B", lab.Ctx.Param("model_big"));
        var from = lab.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ParamFrom_model_big");
        Assert.True(from.IsVisible);
        Assert.StartsWith("Your own value, from an idea for 24 GB-class cards: this card has 8 GB", from.Text);
        w.Close();
    }

    [AvaloniaFact]
    public void An_idea_for_the_cards_own_tier_is_not_flagged()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        foreach (var (card, model) in new[] { ("rtx-4090", "Qwen/Qwen3-8B"), ("rtx-4060-ti-16gb", "Qwen/Qwen3-4B") })
        {
            app.PickGpu(card);
            var lab = new LabView(Lab("lab2"), app);
            var w = new Window { Width = 1300, Height = 900, Content = lab };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            lab.Ctx.ApplyIdea(lab.Ctx.Plan.Ideas.First(i => i.Values["model_big"] == model));
            for (int i = 0; i < 3; i++) Dispatcher.UIThread.RunJobs();
            Assert.Null(lab.Ctx.IdeaFromBiggerCard("model_big"));
            var from = lab.GetVisualDescendants().OfType<TextBlock>().Single(t => t.Name == "ParamFrom_model_big");
            Assert.DoesNotContain("may not fit", from.Text ?? "");
            w.Close();
            lab.Ctx.Notebook.Params.Remove("model_big");
        }
    }

    [Fact]
    public void Lab_5s_station_prompt_follows_the_sweep_levels()
    {
        using var tmp = new TempRuns();
        SetupSaw(tmp, "NVIDIA GeForce RTX 3070, 8192 MiB, 566.36, 8.6");
        var app = new AppState(new Glossary());
        app.PickGpu("rtx-4090");
        var ctx = new LabContext(Lab("lab5"), app);
        var prompt = ctx.Lab.Sections.Select(s => s.Prompt).Single(p => p.Contains("--goodput"));
        Assert.Contains("--concurrency 1,2,4,8,16,32,64,128,256,", ctx.Expand(prompt, "{{run_dir}}"));
    }
}
