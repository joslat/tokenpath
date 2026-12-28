using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>The learning route as the app reads it: content/guide.json against the labs it describes.</summary>
public class GuideContentTests
{
    static readonly List<LabDef> Labs = ContentLoader.LoadLabs();
    static readonly GuideDef Guide = GuideLoader.Load();

    [Fact]
    public void Every_lab_is_on_the_route_exactly_once()
    {
        Assert.NotEmpty(Guide.Stages);
        var route = Guide.Route.ToList();
        Assert.Equal(route.Count, route.Distinct().Count());
        Assert.Equal(Labs.Select(l => l.Id).OrderBy(x => x), route.OrderBy(x => x));
    }

    [Fact]
    public void Every_lab_has_a_complete_entry()
    {
        var layers = Guide.Layers.Select(l => l.Id).ToHashSet();
        foreach (var lab in Labs)
        {
            var g = Guide.For(lab.Id);
            Assert.True(g != null, $"{lab.Id} has no guide entry");
            Assert.True(g!.Minutes > 0, $"{lab.Id}: minutes");
            Assert.Contains(g.Realness, new[] { "hosted", "measured", "predicted", "simulated", "mixed" });
            Assert.False(string.IsNullOrWhiteSpace(g.Outcome), $"{lab.Id}: outcome");
            Assert.False(string.IsNullOrWhiteSpace(g.Teaches), $"{lab.Id}: teaches");
            Assert.NotEmpty(g.Layers);
            Assert.All(g.Layers, l => Assert.Contains(l, layers));
            Assert.Equal(new[] { "r1", "r2", "r3" }, g.Recall.Select(r => r.Id));
            Assert.All(g.Recall, r =>
            {
                Assert.False(string.IsNullOrWhiteSpace(r.Question), $"{lab.Id} {r.Id}: question");
                Assert.False(string.IsNullOrWhiteSpace(r.Answer), $"{lab.Id} {r.Id}: answer");
                if (r.Value != null) Assert.True(lab.Values.ContainsKey(r.Value), $"{lab.Id} {r.Id}: value {r.Value} isn't one of the lab's values");
            });
        }
    }

    [Fact]
    public void Pointers_and_needs_name_real_steps_and_earlier_labs()
    {
        var order = Guide.Route.Select((id, i) => (id, i)).ToDictionary(x => x.id, x => x.i);
        foreach (var lab in Labs)
        {
            var g = Guide.For(lab.Id)!;
            foreach (var p in g.Pointers)
            {
                var step = lab.Step(p.Step);
                Assert.True(step != null, $"{lab.Id}: pointer at unknown step {p.Step}");
                Assert.Contains(p.When, new[] { "while", "after" });
                Assert.Contains(p.To, new[] { "observe", "calculator" });
                if (p.To == "observe") Assert.True(step!.Kind == "service", $"{lab.Id}: an Observe pointer belongs on a server step, not {p.Step}");
                if (p.Value != null) Assert.True(lab.Values.ContainsKey(p.Value), $"{lab.Id}: pointer value {p.Value}");
            }
            foreach (var n in g.Needs)
            {
                Assert.Contains(n.Kind, new[] { "setup", "step" });
                Assert.False(string.IsNullOrWhiteSpace(n.Label));
                if (n.Kind == "setup") { Assert.False(string.IsNullOrWhiteSpace(n.Check)); continue; }
                var other = Labs.FirstOrDefault(l => l.Id == n.Lab);
                Assert.True(other != null, $"{lab.Id}: needs unknown lab {n.Lab}");
                Assert.NotEqual(lab.Id, other!.Id);
                Assert.True(other.Step(n.Step ?? "") != null, $"{lab.Id}: needs unknown step {n.Lab}/{n.Step}");
                Assert.True(order[other.Id] < order[lab.Id], $"{lab.Id} needs {other.Id}, which comes later on the route");
            }
        }
    }
}

/// <summary>Progress, the next lab, and whether a lab's needs are met.</summary>
public class RouteTests
{
    static LabDef Lab(string id, params StepDef[] steps) => new()
    {
        Id = id, Number = int.Parse(id[3..]), Title = id,
        Sections = { new SectionDef { Title = "s", Steps = steps.ToList() } },
    };

    static StepDef S(string id, string kind = "local", string? target = null, bool optional = false) =>
        new() { Id = id, Kind = kind, Target = target, Optional = optional };

    static RunRecord Ran(string id, int exit = 0) => new() { StepId = id, ExitCode = exit, StartedUtc = DateTime.UtcNow };

    [Fact]
    public void Keys_and_optional_steps_dont_count_and_a_server_counts_once_its_users_ran()
    {
        var lab = Lab("lab1", S("keys", "keys"), S("mock", "service"), S("cal", target: "mock"), S("extra", optional: true));
        var nb = new Notebook();
        Assert.Equal((0, 2), nb.Progress(lab));
        nb.Runs.Add(Ran("cal"));
        Assert.Equal((2, 2), nb.Progress(lab));      // the server was in use, so it ran
    }

    [Fact]
    public void A_failed_run_doesnt_count_and_a_skip_does()
    {
        var lab = Lab("lab5", S("a"), S("b"));
        var nb = new Notebook();
        nb.Runs.Add(Ran("a", 1));
        nb.Runs.Add(Ran("b", RunRecord.SkipExit));
        Assert.Equal((1, 2), nb.Progress(lab));
    }

    [Fact]
    public void Next_is_the_first_unfinished_lab_in_route_order_and_needs_follow_the_notebooks()
    {
        using var tmp = new TempRuns();
        var l2 = Lab("lab2", S("vllm"));
        var l9 = Lab("lab9", S("k"));
        var l5 = Lab("lab5", S("n"));
        var app = new AppState(new Glossary()) { Labs = new[] { l2, l5, l9 } };
        app.Guide.Stages.Clear();
        app.Guide.Stages.Add(new StageDef { Id = "a", Labs = { "lab2" } });
        app.Guide.Stages.Add(new StageDef { Id = "b", Labs = { "lab9", "lab5" } });   // route order, not lab numbers
        var books = new Dictionary<string, Notebook> { ["lab2"] = new(), ["lab5"] = new(), ["lab9"] = new() };
        app.NotebookFor = id => books[id];

        Assert.Equal("lab2", Route.Next(app)?.Id);
        var need = new NeedDef { Kind = "step", Lab = "lab2", Step = "vllm", Label = "vLLM installed" };
        Assert.Equal(Route.NeedState.Missing, Route.Need(app, need).state);

        books["lab2"].Runs.Add(Ran("vllm"));
        Assert.Equal(Route.NeedState.Met, Route.Need(app, need).state);
        Assert.Equal("lab9", Route.Next(app)?.Id);
        books["lab9"].Runs.Add(Ran("k"));
        books["lab5"].Runs.Add(Ran("n"));
        Assert.Null(Route.Next(app));
    }

    [Fact]
    public void A_setup_need_reads_its_setup_check()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(new ReadyReport
        {
            LocalAt = DateTime.UtcNow,
            Rows = { new ReadyCheck("uv", "Python tools", "uv", Level.Good, "uv 0.9"), new ReadyCheck("docker", "For later labs", "Docker", Level.Bad, "not installed") },
        }));
        var app = new AppState(new Glossary());
        Assert.Equal(Route.NeedState.Met, Route.Need(app, new NeedDef { Kind = "setup", Check = "uv" }).state);
        Assert.Equal(Route.NeedState.Failed, Route.Need(app, new NeedDef { Kind = "setup", Check = "docker" }).state);
        Assert.Equal(Route.NeedState.Unknown, Route.Need(app, new NeedDef { Kind = "setup", Check = "gpu" }).state);
    }
}

/// <summary>Explain it back: the report waits behind the questions until you answer or skip, and remembers.</summary>
public class RecallPanelTests
{
    static List<RecallDef> Questions() => new()
    {
        new() { Id = "r1", Question = "Why?", Answer = "Because." },
        new() { Id = "r2", Question = "What if?", Answer = "Then." },
        new() { Id = "r3", Question = "How?", Answer = "So." },
    };

    static List<Button> Buttons(Control root) => root.GetVisualDescendants().OfType<Button>().ToList();
    static Button Find(Control root, string starts) => Buttons(root).First(b => (b.Content as string)?.StartsWith(starts) == true);

    [AvaloniaFact]
    public void The_report_waits_until_every_answer_is_written_or_you_skip()
    {
        using var tmp = new TempRuns();
        var lab = new LabDef { Id = "lab3", Number = 3, Title = "Prefix caching", Sections = { new SectionDef { Steps = { new StepDef { Id = "a" }, new StepDef { Id = "b" } } } } };
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "a", StartedUtc = DateTime.UtcNow }); // a result: the questions now gate the report
        int opened = 0;
        var panel = new RecallPanel(ctx, Questions(), null, () => opened++);
        var w = new Window { Width = 1200, Height = 900, Content = panel };
        w.Show();
        Dispatcher.UIThread.RunJobs();

        Assert.True(panel.Gating);
        var check = Find(panel, "Compare with a good answer");
        Assert.False(check.IsEnabled);
        var boxes = panel.GetVisualDescendants().OfType<TextBox>().ToList();
        Assert.Equal(3, boxes.Count);
        boxes[0].Text = "one"; boxes[1].Text = "two";
        Dispatcher.UIThread.RunJobs();
        Assert.False(check.IsEnabled);
        boxes[2].Text = "three";
        Dispatcher.UIThread.RunJobs();
        Assert.True(check.IsEnabled);

        check.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(1, opened);
        Assert.False(panel.Gating);
        // Saved: a new context on the same lab reads the answers and doesn't ask again.
        var again = Notebook.Load("lab3");
        Assert.True(again.ReportOpened);
        Assert.Equal("three", again.Recall["r3"]);
        // Opened after answering, it shows what a good answer covers beside yours.
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "A good answer covers");
        w.Close();
    }

    [AvaloniaFact]
    public void Skipping_opens_the_report_and_folds_the_questions_to_one_line()
    {
        using var tmp = new TempRuns();
        var lab = new LabDef { Id = "lab4", Number = 4, Title = "Speculative decoding", Sections = { new SectionDef { Steps = { new StepDef { Id = "a" } } } } };
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.Runs.Add(new RunRecord { StepId = "a", StartedUtc = DateTime.UtcNow });
        var panel = new RecallPanel(ctx, Questions(), null, () => { });
        var w = new Window { Width = 1200, Height = 900, Content = panel };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        Find(panel, "Open the report without answering").RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.False(panel.Gating);
        Assert.Empty(panel.GetVisualDescendants().OfType<TextBox>());
        Assert.Contains(panel.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "You answered 0 of 3 questions.");
        w.Close();
    }
}
