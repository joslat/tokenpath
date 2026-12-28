using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>The walkthrough files in content/walkthroughs, and the card's placement.</summary>
public class WalkthroughContentTests
{
    static readonly string[] Pages = { "start", "setup", "lab", "calculator", "observe" };
    static readonly string[] Verbs = { "nav", "tab", "scroll", "calc", "observe" };
    static readonly string[] Places = { "auto", "below", "above", "right", "left" };

    /// <summary>Every name the app gives a part, read from its source: a Tour name, a Name, or one of Observe's regions.</summary>
    static readonly HashSet<string> NamesInSource = ReadNames();

    static HashSet<string> ReadNames()
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        var src = Path.Combine(Paths.Root, "src");
        foreach (var f in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories)
                     .Where(f => (f.EndsWith(".cs") || f.EndsWith(".axaml")) && !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")))
        {
            var text = File.ReadAllText(f);
            // Name="X" in XAML and Name = "X" in code, and every "Tour…" literal (Ui.Tour(c, "TourX"), $"TourX_{id}").
            foreach (Match m in Regex.Matches(text, "Name\\s*=\\s*\"([A-Za-z][A-Za-z0-9]*)\""))
                names.Add(m.Groups[1].Value);
            foreach (Match m in Regex.Matches(text, "\"(Tour[A-Za-z0-9]*_?)"))
                names.Add(m.Groups[1].Value);
        }
        return names;
    }

    [Fact]
    public void Every_page_has_a_walkthrough_that_parses()
    {
        foreach (var page in Pages)
        {
            var w = Walkthroughs.Load(page);
            Assert.True(w != null, $"content/walkthroughs/{page}.json is missing or empty");
            Assert.False(string.IsNullOrWhiteSpace(w!.Title), $"{page}: title");
            Assert.InRange(w.Steps.Count, 3, 14);
        }
    }

    [Fact]
    public void Every_stop_has_text_a_known_side_and_a_known_action()
    {
        foreach (var page in Pages)
            foreach (var (s, i) in Walkthroughs.Load(page)!.Steps.Select((s, i) => (s, i)))
            {
                var where = $"{page} stop {i + 1}";
                Assert.False(string.IsNullOrWhiteSpace(s.Title), $"{where}: title");
                Assert.False(string.IsNullOrWhiteSpace(s.Text), $"{where}: text");
                Assert.True(s.Text.Length <= 320, $"{where}: {s.Text.Length} characters, keep a stop short");
                Assert.Contains(s.Place, Places);
                if (s.Do is { } act)
                    Assert.True(Verbs.Contains(act.Split(':')[0]), $"{where}: unknown action '{act}'");
            }
    }

    [Fact]
    public void Every_target_is_a_name_the_app_gives_a_part()
    {
        foreach (var page in Pages)
            foreach (var (s, i) in Walkthroughs.Load(page)!.Steps.Select((s, i) => (s, i)))
                foreach (var t in s.Target)
                {
                    // TourPredict_{step}, TourStage_measure: the app builds these from a prefix.
                    var stem = t.Contains('_') ? t[..(t.IndexOf('_') + 1)] : t;
                    Assert.True(NamesInSource.Contains(stem) || NamesInSource.Contains(t),
                        $"{page} stop {i + 1}: no part named '{t}' in the app's source");
                }
    }

    [Fact]
    public void A_target_may_be_one_name_or_several_and_empty_stops_are_dropped()
    {
        var w = Walkthroughs.Parse("""
            { "page": "x", "title": "T", "steps": [
              { "target": "A", "title": "one", "text": "t" },
              { "target": ["B", "C"], "title": "two", "text": "t", "place": null },
              { "target": [], "title": "none" },
              null ] }
            """)!;
        Assert.Equal(2, w.Steps.Count);
        Assert.Equal(new[] { "A" }, w.Steps[0].Target);
        Assert.Equal(new[] { "B", "C" }, w.Steps[1].Target);
        Assert.Equal("auto", w.Steps[1].Place);
    }

    [Fact]
    public void Every_lab_shares_the_lab_walkthrough()
    {
        Assert.Equal("lab", Walkthroughs.KeyFor("lab2"));
        Assert.Equal("lab", Walkthroughs.KeyFor("lab9"));
        Assert.Equal("observe", Walkthroughs.KeyFor("observe"));
        Assert.Equal("start", Walkthroughs.KeyFor("start"));
    }
}

/// <summary>Where the walkthrough card goes beside the part it explains.</summary>
public class CoachPlacementTests
{
    static readonly Size Window = new(1500, 1000), Card = new(370, 200);

    static Rect CardAt(Point p) => new(p, Card);

    [Fact]
    public void With_room_below_the_card_goes_below_the_part()
    {
        var part = new Rect(400, 100, 300, 80);
        var p = CoachOverlay.Place(part, Card, Window);
        Assert.True(p.Y >= part.Bottom, "below");
        Assert.False(CardAt(p).Intersects(part));
    }

    [Fact]
    public void A_part_at_the_bottom_gets_the_card_above_it()
    {
        var part = new Rect(400, 850, 300, 100);
        var p = CoachOverlay.Place(part, Card, Window);
        Assert.True(CardAt(p).Bottom <= part.Top, "above");
    }

    [Fact]
    public void The_preferred_side_wins_when_it_fits()
    {
        var part = new Rect(100, 300, 300, 200);
        var p = CoachOverlay.Place(part, Card, Window, "right");
        Assert.True(p.X >= part.Right, "right");
    }

    [Fact]
    public void A_part_filling_the_window_gets_the_card_inside_it_and_never_outside_the_window()
    {
        var part = new Rect(0, 0, 1500, 1000);
        var p = CoachOverlay.Place(part, Card, Window);
        var r = CardAt(p);
        Assert.True(r.X >= 0 && r.Y >= 0 && r.Right <= Window.Width && r.Bottom <= Window.Height);
    }

    [Fact]
    public void A_part_at_the_window_edge_keeps_the_card_inside()
    {
        foreach (var part in new[] { new Rect(1400, 50, 100, 40), new Rect(0, 950, 80, 50), new Rect(-50, -50, 120, 60) })
        {
            var r = CardAt(CoachOverlay.Place(part, Card, Window));
            Assert.True(r.X >= 0 && r.Y >= 0 && r.Right <= Window.Width && r.Bottom <= Window.Height, $"{part}");
        }
    }
}

/// <summary>A lab page carries the parts the lab walkthrough points at.</summary>
public class LabTourTargetTests
{
    [AvaloniaFact]
    public void Lab_2_has_every_part_its_walkthrough_names()
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().First(l => l.Id == "lab2");
        var view = new LabView(lab, new AppState(ContentLoader.LoadGlossary()));
        var w = new Window { Width = 1500, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var step = lab.AllSteps.First(s => s.Command != null && lab.Predictions.Any(p => p.Step == s.Id)).Id;
        var tour = Walkthroughs.Load("lab")!;
        var missing = new List<string>();
        foreach (var s in tour.Steps)
        {
            if (s.Do is "tab:report") view.SelectTab("report");
            Dispatcher.UIThread.RunJobs();
            foreach (var t in s.Target.Select(t => t.Replace("{step}", step)))
                if (!view.GetVisualDescendants().OfType<Control>().Any(c => TourTargets.NameOf(c) == t)
                    && !t.StartsWith("TourConsole_") && !t.StartsWith("TourBubbles_")) // these appear once the step has run
                    missing.Add(t);
        }
        w.Close();
        Assert.True(missing.Count == 0, "missing: " + string.Join(", ", missing));
    }
}

/// <summary>The snapshot options the docs' screenshots use.</summary>
public class CliOptionTests
{
    [Fact]
    public void The_snapshot_options_parse()
    {
        var o = CliOptions.Parse(new[] { "--lab", "lab2", "--tour", "4", "--ready", "serve-small", "--replay", "floor-small",
                                         "--observe", "sim+16", "--width", "1500", "--height", "900", "--snapshot", "x.png" });
        Assert.Equal("lab2", o.Lab);
        Assert.Equal(4, o.Tour);
        Assert.Equal("serve-small", o.Ready);
        Assert.Equal("floor-small", o.Replay);
        Assert.Equal("sim+16", o.Observe);
        Assert.Equal(1500, o.Width);
        Assert.Equal(900, o.Height);
        Assert.Equal("x.png", o.SnapshotPath);
    }
}
