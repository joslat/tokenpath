using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>What a need says in every state Setup and the notebooks can be in.</summary>
public class NeedStateTests
{
    static RunRecord Ran(string id, int exit = 0) => new() { StepId = id, ExitCode = exit, StartedUtc = DateTime.UtcNow };

    static (AppState app, Dictionary<string, Notebook> books) App(TempRuns tmp, ReadyReport? ready)
    {
        if (ready != null) File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(ready));
        var lab1 = new LabDef { Id = "lab1", Number = 1, Sections = { new SectionDef { Steps = { new StepDef { Id = "uv" }, new StepDef { Id = "venv" } } } } };
        var lab2 = new LabDef { Id = "lab2", Number = 2, Sections = { new SectionDef { Steps = { new StepDef { Id = "vllm" } } } } };
        var books = new Dictionary<string, Notebook> { ["lab1"] = new(), ["lab2"] = new() };
        var app = new AppState(new Glossary()) { Labs = new[] { lab1, lab2 }, NotebookFor = id => books[id] };
        return (app, books);
    }

    [Fact]
    public void Setup_rows_map_to_need_states_and_info_means_missing()
    {
        using var tmp = new TempRuns();
        var (app, _) = App(tmp, new ReadyReport
        {
            LocalAt = DateTime.UtcNow,
            Rows =
            {
                new ReadyCheck("wsl", "Windows & WSL", "WSL", Level.Good, "answers"),
                new ReadyCheck("gpu", "For later labs", "GPU", Level.Info, "nvidia-smi didn't answer"),
                new ReadyCheck("docker", "For later labs", "Docker", Level.Warn, "old"),
                new ReadyCheck("uv", "Python tools", "uv", Level.Good, "uv 0.9"),
            },
        });
        Assert.Equal(Route.NeedState.Missing, Route.Need(app, new NeedDef { Kind = "setup", Check = "gpu" }).state);
        Assert.Equal(Route.NeedState.Warning, Route.Need(app, new NeedDef { Kind = "setup", Check = "docker" }).state);
        Assert.Equal(Route.NeedState.Met, Route.Need(app, new NeedDef { Kind = "setup", Check = "uv" }).state);
        var online = Route.Need(app, new NeedDef { Kind = "setup", Check = "nv-endpoint" });
        Assert.Equal(Route.NeedState.Unknown, online.state);
        Assert.Contains("online", online.note);
    }

    [Fact]
    public void Unchecked_needs_say_why_and_a_providing_lab_step_settles_them()
    {
        using var tmp = new TempRuns();
        var (app, books) = App(tmp, new ReadyReport { LocalAt = DateTime.UtcNow, Rows = { new ReadyCheck("wsl", "Windows & WSL", "WSL", Level.Bad, "no answer") } });
        var aiperf = new NeedDef { Kind = "setup", Check = "aiperf", Lab = "lab1", Step = "venv" };
        var (state, note) = Route.Need(app, aiperf);
        Assert.Equal(Route.NeedState.Unknown, state);
        Assert.Contains("couldn't reach Ubuntu", note);
        books["lab1"].Runs.Add(Ran("venv"));
        Assert.Equal(Route.NeedState.Met, Route.Need(app, aiperf).state);
    }

    [Fact]
    public void Before_any_setup_check_the_note_says_so()
    {
        using var tmp = new TempRuns();
        var (app, _) = App(tmp, null);
        Assert.Contains("hasn't checked", Route.Need(app, new NeedDef { Kind = "setup", Check = "gpu" }).note);
    }

    [Fact]
    public void A_step_that_failed_says_so_rather_than_not_run()
    {
        using var tmp = new TempRuns();
        var (app, books) = App(tmp, null);
        var need = new NeedDef { Kind = "step", Lab = "lab2", Step = "vllm" };
        Assert.Contains("not run yet", Route.Need(app, need).note);
        books["lab2"].Runs.Add(Ran("vllm", 1));
        Assert.Contains("failed", Route.Need(app, need).note);
        books["lab2"].Runs.Add(Ran("vllm"));
        Assert.Equal(Route.NeedState.Met, Route.Need(app, need).state);
    }

    [Fact]
    public void A_providing_step_newer_than_Setups_check_settles_a_stale_row()
    {
        using var tmp = new TempRuns();
        var checkedAt = DateTime.UtcNow.AddMinutes(-30);
        var (app, books) = App(tmp, new ReadyReport { LocalAt = checkedAt, Rows = { new ReadyCheck("uv", "Python tools", "uv", Level.Warn, "not installed yet") } });
        var uv = new NeedDef { Kind = "setup", Check = "uv", Lab = "lab1", Step = "uv" };
        Assert.Equal(Route.NeedState.Warning, Route.Need(app, uv).state);
        books["lab1"].Runs.Add(new RunRecord { StepId = "uv", ExitCode = 0, StartedUtc = checkedAt.AddMinutes(-60) }); // before the check: no news
        Assert.Equal(Route.NeedState.Warning, Route.Need(app, uv).state);
        books["lab1"].Runs.Add(new RunRecord { StepId = "uv", ExitCode = 0, StartedUtc = checkedAt.AddMinutes(10) });
        Assert.Equal((Route.NeedState.Met, "done in Lab 1"), Route.Need(app, uv));
    }

    [Fact]
    public void A_stopped_step_says_stopped_and_a_failed_check_is_failed()
    {
        using var tmp = new TempRuns();
        var (app, books) = App(tmp, new ReadyReport { LocalAt = DateTime.UtcNow, Rows = { new ReadyCheck("gpu", "For later labs", "GPU", Level.Bad, "nvidia-smi failed") } });
        var need = new NeedDef { Kind = "step", Lab = "lab2", Step = "vllm" };
        books["lab2"].Runs.Add(new RunRecord { StepId = "vllm", ExitCode = 137, Stopped = true, StartedUtc = DateTime.UtcNow });
        var (state, note) = Route.Need(app, need);
        Assert.Equal(Route.NeedState.Missing, state);
        Assert.Contains("stopped", note);
        Assert.Equal(Route.NeedState.Failed, Route.Need(app, new NeedDef { Kind = "setup", Check = "gpu" }).state);
    }

    [Fact]
    public void A_key_check_that_couldnt_reach_Ubuntu_doesnt_say_the_key_is_missing()
    {
        using var tmp = new TempRuns();
        var (app, _) = App(tmp, new ReadyReport { LocalAt = DateTime.UtcNow, Rows = { new ReadyCheck("key-nv", "Keys", "NVIDIA API key", Level.Good, "set") } });
        typeof(AppState).GetProperty("KeysChecked")!.SetValue(app, true);
        typeof(AppState).GetProperty("WslOk")!.SetValue(app, false);
        Assert.Equal(Route.NeedState.Met, Route.Need(app, new NeedDef { Kind = "setup", Check = "key-nv" }).state);
    }
}

/// <summary>Progress agrees with what the lab page shows as done.</summary>
public class ProgressTests
{
    [Fact]
    public void A_station_marked_done_counts_for_all_its_steps()
    {
        var lab = new LabDef
        {
            Id = "lab5", Number = 5,
            Stack = { new LayerDef { Id = "nim" } },
            Sections =
            {
                new SectionDef { Title = "Start the server", Layers = { "nim" }, Steps = { new StepDef { Id = "nim", Kind = "service" }, new StepDef { Id = "probe" } } },
                new SectionDef { Title = "After the lab", Steps = { new StepDef { Id = "cleanup", Optional = true } } },
            },
        };
        var nb = new Notebook();
        Assert.Equal((0, 2), nb.Progress(lab));
        nb.Stations["Start the server"] = true;
        Assert.Equal((2, 2), nb.Progress(lab));
    }

    [Fact]
    public void Lab_5_and_Lab_9_clean_up_steps_dont_hold_their_lab_open()
    {
        var labs = ContentLoader.LoadLabs();
        Assert.True(labs.First(l => l.Id == "lab5").Step("cleanup")!.Optional);
        Assert.True(labs.First(l => l.Id == "lab9").Step("delete")!.Optional);
    }
}

/// <summary>A guide with nulls where lists belong reads as empty lists, and the pages built from it don't crash.</summary>
public class GuideNullTests
{
    [AvaloniaFact]
    public void Null_lists_read_as_empty_and_the_card_builds()
    {
        var g = GuideLoader.Parse("""
            { "intro": null, "stages": [ { "id": "a", "labs": null } ], "layers": null,
              "labs": { "lab3": { "minutes": 30, "realness": "measured", "needs": null, "pointers": null, "recall": null, "layers": null, "outcome": null } } }
            """);
        Assert.Equal("", g.Intro);
        Assert.Empty(g.Stages[0].Labs);
        var e = g.For("lab3")!;
        Assert.Empty(e.Needs); Assert.Empty(e.Pointers); Assert.Empty(e.Recall); Assert.Empty(e.Layers);
        using var tmp = new TempRuns();
        var ctx = new LabContext(new LabDef { Id = "lab3", Number = 3 }, new AppState(new Glossary()));
        var card = new LabGuideCard(ctx, e);
        var w = new Window { Width = 1000, Height = 600, Content = card };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        w.Close();
    }
}

/// <summary>The question gate inside a real lab page, and what it puts in report.md.</summary>
public class LabReportGateTests
{
    static LabDef Lab3 => ContentLoader.LoadLabs().First(l => l.Id == "lab3");

    static void Seed(TempRuns tmp, Action<Notebook> fill)
    {
        var nb = new Notebook();
        fill(nb);
        Directory.CreateDirectory(Path.Combine(tmp.Dir, "lab3"));
        File.WriteAllText(Path.Combine(tmp.Dir, "lab3", "notebook.json"), System.Text.Json.JsonSerializer.Serialize(nb));
    }

    static RunRecord Ran(string id) => new() { StepId = id, ExitCode = 0, StartedUtc = DateTime.UtcNow, Kind = "local" };

    static (Window w, LabView view) Open()
    {
        var view = new LabView(Lab3, new AppState(ContentLoader.LoadGlossary()));
        view.SelectTab("report");
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        return (w, view);
    }

    static T? Find<T>(Control root) where T : class => root.GetVisualDescendants().OfType<T>().FirstOrDefault();

    [AvaloniaFact]
    public void Before_any_result_the_report_shows_and_the_questions_wait_in_one_line()
    {
        using var tmp = new TempRuns();
        var (w, view) = Open();
        Assert.NotNull(Find<ReportView>(view));
        Assert.Contains(view.GetVisualDescendants().OfType<TextBlock>(), t => t.Text?.Contains("questions about your results wait here") == true);
        Assert.Empty(view.GetVisualDescendants().OfType<RecallPanel>().SelectMany(p => p.GetVisualDescendants().OfType<TextBox>()));
        w.Close();
    }

    [AvaloniaFact]
    public void With_results_the_report_waits_behind_the_questions()
    {
        using var tmp = new TempRuns();
        Seed(tmp, nb => nb.Runs.Add(Ran("shared-cache")));
        var (w, view) = Open();
        Assert.Null(Find<ReportView>(view));
        Assert.Equal(3, view.GetVisualDescendants().OfType<TextBox>().Count());
        w.Close();
    }

    [AvaloniaFact]
    public void A_skip_before_the_lab_is_finished_asks_again_once_it_is()
    {
        using var tmp = new TempRuns();
        var lab = Lab3;
        Seed(tmp, nb => { nb.Runs.Add(Ran("shared-cache")); nb.ReportOpened = true; nb.RecallSkippedAt = 1; });
        var (w, view) = Open();
        Assert.NotNull(Find<ReportView>(view));              // skipped mid-lab: the report is open
        w.Close();
        Seed(tmp, nb =>
        {
            foreach (var s in Notebook.Counted(lab)) nb.Runs.Add(Ran(s.Id));
            nb.ReportOpened = true; nb.RecallSkippedAt = 1;
        });
        (w, view) = Open();
        Assert.Null(Find<ReportView>(view));                 // finished now: the questions come back once
        w.Close();
    }

    [AvaloniaFact]
    public void Report_md_has_your_answer_as_it_is_now_and_a_refresh_keeps_your_focus()
    {
        using var tmp = new TempRuns();
        Seed(tmp, nb =>
        {
            nb.Runs.Add(Ran("shared-cache"));
            nb.ReportOpened = true;
            nb.Recall["r1"] = "old answer"; nb.Recall["r2"] = "b"; nb.Recall["r3"] = "c";
        });
        var (w, view) = Open();
        var report = Find<ReportView>(view)!;
        Assert.Contains("old answer", report.Markdown());

        // Open the folded questions and edit an answer after the report was built.
        var show = view.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string)?.StartsWith("Show the questions") == true);
        show.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        var box = view.GetVisualDescendants().OfType<TextBox>().First(t => t.Text == "old answer");
        box.Focus();
        box.Text = "new answer";
        Dispatcher.UIThread.RunJobs();
        Assert.Contains("new answer", report.Markdown());
        Assert.DoesNotContain("old answer", report.Markdown());

        // A run finishing rebuilds the report; the answer being typed keeps its focus.
        report.Refresh();
        Dispatcher.UIThread.RunJobs();
        Assert.True(box.IsFocused);
        Assert.NotNull(TopLevel.GetTopLevel(box));
        w.Close();
    }

    [AvaloniaFact]
    public void The_first_result_arriving_while_the_report_shows_brings_the_questions_without_a_crash()
    {
        using var tmp = new TempRuns();
        var errors = 0;
        void Count(object? _, DispatcherUnhandledExceptionEventArgs e) { errors++; e.Handled = true; }
        Dispatcher.UIThread.UnhandledException += Count;
        try
        {
            var (w, view) = Open();
            Assert.NotNull(Find<ReportView>(view));                     // no results: the report shows
            view.Ctx.Notebook.Runs.Add(Ran("shared-cache"));
            view.Ctx.RaiseRunCompleted("shared-cache");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, errors);
            Assert.Equal(3, view.GetVisualDescendants().OfType<TextBox>().Count());
            Assert.Null(Find<ReportView>(view));

            // Skip: the report comes back, with the questions leading it.
            var skip = view.GetVisualDescendants().OfType<Button>().First(b => (b.Content as string)?.StartsWith("Open the report without") == true);
            skip.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Dispatcher.UIThread.RunJobs();
            Assert.NotNull(Find<ReportView>(view));

            // Finish the lab while the report shows: the questions come back once, again without a crash.
            foreach (var st in Notebook.Counted(view.Ctx.Lab)) view.Ctx.Notebook.Runs.Add(Ran(st.Id));
            view.Ctx.RaiseRunCompleted("shared-nocache");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, errors);
            Assert.Null(Find<ReportView>(view));
            Assert.Equal(3, view.GetVisualDescendants().OfType<TextBox>().Count());

            // Typing every answer doesn't open the report by itself: only the button does.
            foreach (var box in view.GetVisualDescendants().OfType<TextBox>().ToList()) box.Text = "an answer";
            Dispatcher.UIThread.RunJobs();
            view.Ctx.App.RaiseProgressChanged();
            Dispatcher.UIThread.RunJobs();
            Assert.Null(Find<ReportView>(view));
            w.Close();
        }
        finally { Dispatcher.UIThread.UnhandledException -= Count; }
    }

    [AvaloniaFact]
    public void A_server_starting_isnt_a_result()
    {
        using var tmp = new TempRuns();
        Seed(tmp, nb => { nb.Runs.Add(Ran("check")); nb.Runs.Add(Ran("serve-cache")); });
        var (w, view) = Open();
        Assert.NotNull(Find<ReportView>(view));
        w.Close();
    }

    [AvaloniaFact]
    public void Your_run_is_formatted_as_the_report_prints_it()
    {
        using var tmp = new TempRuns();
        var (w, view) = Open();
        var report = Find<ReportView>(view)!;
        Assert.Equal("×2.3", report.Formatted("speedup", 2.3456, "×"));     // its tile: x0.0
        Assert.Equal("62%", report.Formatted("hitN", 62.4, "%"));          // its sentence: {=hitN:0}%
        Assert.Null(report.Formatted("nothing-by-this-name", 1, ""));
        w.Close();
    }
}

/// <summary>The Start page's main button names the right lab, and Setup leads only while Lab 1 is still to do.</summary>
public class StartViewTests
{
    static List<Button> Buttons(Control c) => c.GetVisualDescendants().OfType<Button>().ToList();

    [AvaloniaFact]
    public void The_main_button_continues_the_first_unfinished_lab_in_route_order()
    {
        using var tmp = new TempRuns();
        File.WriteAllText(Path.Combine(tmp.Dir, "setup.json"), System.Text.Json.JsonSerializer.Serialize(new ReadyReport
        {
            LocalAt = DateTime.UtcNow,
            Rows = { new ReadyCheck("wsl", "Windows & WSL", "WSL", Level.Bad, "no answer") },
        }));
        var labs = ContentLoader.LoadLabs();
        var books = labs.ToDictionary(l => l.Id, _ => new Notebook());
        foreach (var s in Notebook.Counted(labs.First(l => l.Id == "lab1"))) books["lab1"].Runs.Add(new RunRecord { StepId = s.Id, StartedUtc = DateTime.UtcNow });
        books["lab2"].Runs.Add(new RunRecord { StepId = "gpu", StartedUtc = DateTime.UtcNow });
        var app = new AppState(ContentLoader.LoadGlossary()) { Labs = labs, NotebookFor = id => books[id] };
        var view = new StartView(app);
        var w = new Window { Width = 1300, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();

        var main = Buttons(view).First(b => (b.Content as string)?.Contains("with Lab") == true);
        Assert.StartsWith("Continue with Lab 2", (string)main.Content!);
        Assert.Contains("nv", main.Classes);                           // Lab 1 is done, so Setup doesn't lead
        Assert.DoesNotContain(Buttons(view), b => (b.Content as string)?.StartsWith("Setup first") == true);
        w.Close();
    }
}

/// <summary>Small pieces of logic the pages rely on.</summary>
public class RouteHelperTests
{
    [Theory]
    [InlineData(2.3456, "×", "×2.35")]
    [InlineData(62.5, "%", "62.5%")]
    [InlineData(3.0, "GPUs", "3 GPUs")]
    public void FormatValue_reads_like_the_report(double v, string unit, string expected) =>
        Assert.Equal(expected, Route.FormatValue(v, unit));

    [Theory]
    [InlineData(null, Level.Bad, false, "setup")]
    [InlineData(null, Level.Bad, true, "start")]
    [InlineData(null, Level.Good, false, "start")]
    [InlineData("lab3", Level.Bad, false, "lab3")]
    public void The_first_page_is_Setup_only_while_something_blocks_Lab_1(string? asked, Level level, bool lab1Done, string page) =>
        Assert.Equal(page, MainWindow.FirstPage(asked, level, lab1Done));

    [Fact]
    public void After_start_up_put_back_an_import_the_app_opens_where_it_says_so()
    {
        Assert.Equal("start", MainWindow.FirstPage(null, Level.Bad, false, recovered: true));
        Assert.Equal("lab3", MainWindow.FirstPage("lab3", Level.Bad, false, recovered: true));
    }

    [Theory]
    [InlineData("About 40 minutes", true)]
    [InlineData("2 hours", true)]
    [InlineData("~45 min", true)]
    [InlineData("an hour", true)]
    [InlineData("Free", false)]
    [InlineData("Your RTX 3070, in WSL", false)]
    public void Only_tags_that_give_a_time_are_hidden(string tag, bool hidden) =>
        Assert.Equal(hidden, LabView.IsTimeTag(tag));

    [Fact]
    public void Setups_verdict_stops_saying_before_Lab_1_once_it_is_done()
    {
        var r = new ReadyReport { LocalAt = DateTime.UtcNow, Rows = { new ReadyCheck("wsl", "Windows & WSL", "WSL", Level.Bad, "no answer") } };
        Assert.EndsWith("before Lab 1", r.Headline().headline);
        Assert.Equal("1 thing to fix", r.Headline(lab1Done: true).headline);
        var bench = new ReadyReport { LocalAt = DateTime.UtcNow, OnlineAt = DateTime.UtcNow, Rows = { new ReadyCheck("uv", "Python tools", "uv", Level.Warn, "not installed yet") } };
        Assert.Equal("Install the bench", bench.Headline().chip);
        Assert.NotEqual("Install the bench", bench.Headline(lab1Done: true).chip);
    }

    [Fact]
    public void Null_texts_in_the_guide_read_as_empty()
    {
        var g = GuideLoader.Parse("""{ "stages": [ { "id": "a", "title": null, "summary": null, "labs": ["lab1"] } ], "labs": { "lab1": { "needs": [ { "kind": "setup", "check": "uv", "label": null, "why": null } ], "recall": [ { "id": "r1", "question": null, "answer": null } ] } } }""");
        Assert.Equal("", g.Stages[0].Title);
        Assert.Equal("", g.For("lab1")!.Needs[0].Label);
        Assert.Equal("", g.For("lab1")!.Recall[0].Question);
    }
}
