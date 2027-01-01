using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Replay;

namespace InferenceLabs.Observatory.Tests;

/// <summary>The narration rules: the shipped file, the condition language, placeholders, and cards that hold a replay.</summary>
public class NarrationTests
{
    /// <summary>content/observe, found from the test's folder upwards.</summary>
    internal static string ContentFolder()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            string candidate = Path.Combine(d.FullName, "content", "observe");
            if (File.Exists(Path.Combine(candidate, "narration.json"))) return candidate;
        }
        throw new InvalidOperationException("content/observe/narration.json not found above " + AppContext.BaseDirectory);
    }

    static readonly IReadOnlyDictionary<string, double> NoValues = new Dictionary<string, double>();

    static Dictionary<string, double> Values(params (string Name, double Value)[] v) => v.ToDictionary(x => x.Name, x => x.Value);

    [Fact]
    public void TheShippedNarrationParsesAndPointsAtKnownRegions()
    {
        var script = NarrationScript.Load(Path.Combine(ContentFolder(), "narration.json"));
        Assert.InRange(script.Cues.Count, 10, 20);
        Assert.Equal(script.Cues.Count, script.Cues.Select(c => c.Id).Distinct().Count());
        foreach (var cue in script.Cues)
        {
            Assert.Contains(cue.Target, ObserveRegions.All);
            Assert.False(string.IsNullOrWhiteSpace(cue.Title.Source));
            Assert.InRange(cue.Text.Source.Length, 40, 340);           // a card, not an essay
            Assert.DoesNotContain("—", cue.Text.Source);
        }
        // Every region a cue names is drawn by the page (or is one of its controls).
        var drawn = ObserveRegions.Scene.Concat([ObserveRegions.ObserveBar, ObserveRegions.Road]).ToHashSet();
        Assert.All(script.Cues, c => Assert.Contains(c.Target, drawn));
        // The ideas the narration has to teach.
        string all = string.Join(" ", script.Cues.Select(c => c.Title.Source + " " + c.Text.Source)).ToLowerInvariant();
        foreach (var idea in new[] { "prefill", "decode", "time to first token", "continuous batching", "kv cache", "queue", "preempt", "prefix cache", "tool" })
            Assert.Contains(idea, all);
        Assert.Contains(script.Cues, c => c.Pause);
        // The file documents exactly the names a cue may use: the registry's (a cue using a name outside it fails to load).
        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(ContentFolder(), "narration.json")));
        var documented = doc.RootElement.GetProperty("_values").EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal);
        Assert.Equal(NarrationNames.Values.Keys.Order(StringComparer.Ordinal), documented);
        Assert.Contains(script.Cues, c => !c.Pause);
    }

    [Fact]
    public async Task TheViewDrawsEveryRegionACueCanName()
    {
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var view = new Controls.ObservatoryView(new ObservatoryOptions { Mode = ObservatoryMode.Simulated, UseNvidiaSmi = false, Agents = 4 });
            var w = new Avalonia.Controls.Window { Width = 1500, Height = 950, Content = view };
            w.Show();
            for (int i = 0; i < 100 && !view.Hub.Server.Connected; i++) await ViewTests.Pump(w, 0.05);
            await ViewTests.Pump(w, 0.3);
            var regions = view.TourRegions();
            var names = regions.Select(r => r.Name).ToHashSet();
            foreach (var region in ObserveRegions.Scene) Assert.Contains(region, names);
            // A finer region sits inside the pane it belongs to (its last fallback: the agent pane, the stack, the cards).
            var box = regions.ToDictionary(r => r.Name, r => r.Box);
            foreach (var region in ObserveRegions.Scene)
            {
                string root = region;
                while (ObserveRegions.Parent(root) is { } up) root = up;
                Assert.True(box[root].Inflate(4).Contains(box[region]), $"{region} {box[region]} is outside {root} {box[root]}");
            }
            w.Close();
            view.Dispose();
            return true;
        }, TestContext.Current.CancellationToken);
    }

    [Fact]
    public void The_decode_floor_follows_the_served_model_and_says_nothing_of_one_it_cant_size()
    {
        var script = NarrationScript.Load(Path.Combine(ContentFolder(), "narration.json"));
        var floorCues = script.Cues.Where(c => c.Id is "memory" or "overhead" or "alone").ToList();
        Assert.Equal(3, floorCues.Count);
        foreach (var cue in floorCues)
        {
            Assert.Contains("floor_ms > 0", cue.When.Source);                // a cue about the floor needs one
            Assert.DoesNotContain("0.6B", cue.Text.Source);                  // the served model's size, not the 0.6B's
            Assert.DoesNotContain("1.2 GB", cue.Text.Source);
        }
        Assert.DoesNotContain(":8000", script.Cues.Single(c => c.Id == "request").Text.Source);

        // Lab 2's 1.7B, sized from the labs' list: 3.44 GB at 448 GB/s.
        var hub = new ObservatoryHub { WeightsBytes = 3.44e9, ServingBandwidth = 448e9 };
        var narrator = new Narrator(script);
        narrator.Reset(hub);
        narrator.Evaluate(hub);
        Assert.Equal(3.44, narrator.Values["weights_gb"], 6);
        Assert.Equal(7.68, narrator.Values["floor_ms"], 2);
        var alone = floorCues.Single(c => c.Id == "alone");
        var v = narrator.Values.ToDictionary(x => x.Key, x => x.Value);
        v["agents"] = 1; v["running"] = 1; v["itl_ms"] = 10;
        Assert.True(alone.When.Evaluate(v, new HashSet<string>()));
        Assert.Contains("3.4 GB at 448 GB/s is 7.68 ms", alone.Text.Fill(v));

        // A model Observe can't size: no floor, so no cue claims one.
        hub.WeightsBytes = double.NaN;
        narrator.Evaluate(hub);
        Assert.True(double.IsNaN(narrator.Values["floor_ms"]));
        v = narrator.Values.ToDictionary(x => x.Key, x => x.Value);
        v["agents"] = 1; v["running"] = 1; v["itl_ms"] = 10; v["tokps"] = 100;
        Assert.All(floorCues, c => Assert.False(c.When.Evaluate(v, new HashSet<string>()), c.Id));
    }

    [Theory]
    [InlineData("waiting > 0", true)]
    [InlineData("waiting >= 3 && running == 8", true)]
    [InlineData("kv < 50.5", true)]
    [InlineData("first_token", true)]
    [InlineData("first_token && waiting != 3", false)]
    [InlineData("hit > 0", false)]                 // not reported: false, whatever the comparison
    [InlineData("hit <= 0", false)]
    [InlineData("  running>7&&kv>=-1  ", true)]
    public void ConditionsCompareNumbersAndEvents(string when, bool expected)
    {
        var c = NarrationCondition.Parse(when);
        var values = Values(("waiting", 3), ("running", 8), ("kv", 42), ("hit", double.NaN));
        Assert.Equal(expected, c.Evaluate(values, new HashSet<string> { "first_token" }));
    }

    [Theory]
    [InlineData("waiting > 0 || running > 0", "||")]
    [InlineData("(waiting > 0)", "(")]
    [InlineData("waiting > running", "number")]
    [InlineData("waiting + 1 > 0", "+")]
    [InlineData("queue_length > 0", "unknown name \"queue_length\"")]
    [InlineData("waiting", "is a value")]
    [InlineData("first_token > 0", "event")]
    [InlineData("waiting > 0 &&", "empty")]
    [InlineData("", "empty")]
    [InlineData("waiting = 1", "=")]
    public void AnythingElseIsRejectedClearly(string when, string mention)
    {
        var e = Assert.Throws<NarrationException>(() => NarrationCondition.Parse(when));
        Assert.Contains(mention, e.Message);
    }

    [Fact]
    public void BadCuesAreRejectedWithTheirId()
    {
        string Script(string cue) => "{ \"cues\": [ " + cue + " ] }";
        var targets = ObserveRegions.All;
        Assert.Contains("\"TourNowhere\"", Assert.Throws<NarrationException>(() => NarrationScript.Parse(Script("""{ "id": "q", "when": "waiting > 0", "target": "TourNowhere", "title": "t", "text": "x" }"""), targets)).Message);
        Assert.Contains("{wating}", Assert.Throws<NarrationException>(() => NarrationScript.Parse(Script("""{ "id": "q", "when": "waiting > 0", "target": "TourQueue", "title": "t", "text": "{wating} wait" }"""), targets)).Message);
        Assert.Contains("colour", Assert.Throws<NarrationException>(() => NarrationScript.Parse(Script("""{ "id": "q", "when": "waiting > 0", "target": "TourQueue", "title": "t", "text": "x", "colour": "red" }"""), targets)).Message);
        Assert.Contains("twice", Assert.Throws<NarrationException>(() => NarrationScript.Parse(Script("""
            { "id": "q", "when": "waiting > 0", "target": "TourQueue", "title": "t", "text": "x" },
            { "id": "q", "when": "running > 0", "target": "TourQueue", "title": "t", "text": "y" }
            """), targets)).Message);
        // Comments and trailing commas are fine; "_" keys are notes.
        var ok = NarrationScript.Parse("""
            // a note
            { "_about": "notes", "cues": [ { "id": "q", "when": "waiting > 0", "target": "TourQueue", "title": "t", "text": "x", "_why": "y", }, ] }
            """, targets);
        Assert.True(Assert.Single(ok.Cues).Once);
        Assert.False(ok.Cues[0].Pause);
    }

    [Fact]
    public void PlaceholdersFillWithTheNumbersOfTheMoment()
    {
        var t = NarrationTemplate.Parse("{waiting} wait, KV {kv:0}%, TTFT {ttft_ms:0} ms, {tokps:#,0} tok/s, ITL {itl_ms:0.0} ms, hit {hit}, {running}");
        string text = t.Fill(Values(("waiting", 3), ("kv", 41.6), ("ttft_ms", 182.4), ("tokps", 1234.6), ("itl_ms", 9.04), ("hit", double.NaN)));
        Assert.Equal("3 wait, KV 42%, TTFT 182 ms, 1,235 tok/s, ITL 9.0 ms, hit n/a, n/a", text);
        Assert.Equal(["waiting", "kv", "ttft_ms", "tokps", "itl_ms", "hit", "running"], t.Names);
        Assert.Throws<NarrationException>(() => NarrationTemplate.Parse("an { unclosed"));
        Assert.Throws<NarrationException>(() => NarrationTemplate.Parse("{kv:0;bad}"));
    }

    internal static NarrationScript Rules(string cues) => NarrationScript.Parse("{ \"cues\": [ " + cues + " ] }");

    /// <summary>A hub in a run of <paramref name="agents"/> with a metrics snapshot that says <paramref name="waiting"/> wait.</summary>
    static void Metrics(ObservatoryHub hub, double running, double waiting, double kv = 0.1) =>
        hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = running, Waiting = waiting, KvUsage = kv });

    [Fact]
    public void Preemptions_count_from_narration_on_until_a_run_starts_and_from_each_run_s_start_after()
    {
        static Narrator New() => new(Rules("""
            { "id": "pre", "when": "preemptions >= 1", "target": "TourKvMeter", "title": "t", "text": "{preemptions:0}" }
            """));
        var hub = new ObservatoryHub();
        void Pre(double total) => hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 1, Waiting = 0, KvUsage = 0.5, Preemptions = total });

        // No agent run at all (AIPerf alone on Live, or only the simulator's other client): what happens counts.
        Pre(4);
        var narrator = New();
        narrator.Reset(hub);
        Assert.Empty(narrator.Evaluate(hub));                     // the 4 from before narration was on don't
        Pre(6);
        Assert.Equal("2", Assert.Single(narrator.Evaluate(hub)).Text);

        // A run starts the count over: the ones before it aren't the run's.
        hub.BeginBatch(16);
        Assert.Empty(narrator.Evaluate(hub));
        Assert.Equal(0, narrator.Values["preemptions"]);
        Pre(7);
        Assert.Equal("1", Assert.Single(narrator.Evaluate(hub)).Text);
    }

    [Fact]
    public void Narration_turned_on_mid_run_counts_the_run_s_preemptions_and_a_new_source_s_counter_starts_over()
    {
        var hub = new ObservatoryHub();
        void Pre(double total) => hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 1, Waiting = 0, KvUsage = 0.5, Preemptions = total });
        static Narrator New() => new(Rules("""
            { "id": "pre", "when": "preemptions >= 1", "target": "TourKvMeter", "title": "t", "text": "{preemptions:0}" }
            """));

        // On mid-run: the 3 since the run started are the run's.
        Pre(10);
        hub.BeginBatch(16);
        Pre(13);
        var narrator = New();
        narrator.Reset(hub);
        Pre(16);
        narrator.Evaluate(hub);
        Assert.Equal(6, narrator.Values["preemptions"]);

        // Another source: its counter's 120 from before aren't preemptions now.
        hub.ResetServerSeries();
        Pre(120);
        narrator.Evaluate(hub);
        Assert.Equal(0, narrator.Values["preemptions"]);
        Pre(122);
        narrator.Evaluate(hub);
        Assert.Equal(2, narrator.Values["preemptions"]);

        // A counter that went down started over (a restarted server): all of it is new.
        Pre(3);
        narrator.Evaluate(hub);
        Assert.Equal(3, narrator.Values["preemptions"]);
    }

    [Fact]
    public void Narration_on_mid_run_shows_what_is_true_now_and_waits_for_the_next_preemption()
    {
        var hub = new ObservatoryHub();
        void Poll(double total, int waiting) => hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 4, Waiting = waiting, KvUsage = 0.9, Preemptions = total });
        var narrator = new Narrator(Rules("""
            { "id": "pre", "when": "preemptions >= 1", "target": "TourKvMeter", "title": "t", "text": "{preemptions:0}" },
            { "id": "both", "when": "preemptions >= 1 && waiting > 1", "target": "TourKvMeter", "title": "t", "text": "x" },
            { "id": "queue", "when": "waiting > 0", "target": "TourQueue", "title": "q", "text": "{waiting:0}" }
            """));
        // A poll that failed just before the run doesn't lose the count the run starts from.
        Poll(10, 0);
        hub.OnMetricsMissing();
        hub.BeginBatch(16);
        Poll(13, 1);
        narrator.Reset(hub);
        Assert.Equal(["queue"], narrator.Evaluate(hub).Select(c => c.Id));   // a queue now: shown
        Assert.Equal(3, narrator.Values["preemptions"]);                       // the run's, for the numbers
        // No card for the ones that already happened: not after a failed poll, nor when another term comes true.
        hub.OnMetricsMissing();
        Assert.Empty(narrator.Evaluate(hub));
        Poll(13, 2);
        Assert.Empty(narrator.Evaluate(hub));
        // The next one, seen happen, fires them, with the run's total.
        Poll(16, 2);
        var fired = narrator.Evaluate(hub);
        Assert.Equal(["pre", "both"], fired.Select(c => c.Id));
        Assert.Equal("6", fired[0].Text);
    }

    [Fact]
    public void A_server_restarted_mid_run_before_narration_came_on_fires_no_card_for_its_past_preemptions()
    {
        var hub = new ObservatoryHub();
        void Poll(double total) => hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 4, Waiting = 0, KvUsage = 0.9, Preemptions = total });
        var narrator = new Narrator(Rules("""
            { "id": "pre", "when": "preemptions >= 1", "target": "TourKvMeter", "title": "t", "text": "{preemptions:0}" }
            """));
        Poll(10);
        hub.BeginBatch(16);
        Poll(12);
        Poll(2);                                     // restarted: its counter started over
        narrator.Reset(hub);
        Assert.Empty(narrator.Evaluate(hub));
        Assert.Equal(2, narrator.Values["preemptions"]);
        Poll(3);
        Assert.Equal("3", Assert.Single(narrator.Evaluate(hub)).Text);
    }

    [Fact]
    public void A_failed_poll_just_before_a_run_doesn_t_lose_its_start_when_narration_was_already_on()
    {
        var hub = new ObservatoryHub();
        void Poll(double total) => hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 4, Waiting = 0, KvUsage = 0.9, Preemptions = total });
        var narrator = new Narrator(Rules("""
            { "id": "pre", "when": "preemptions >= 1", "target": "TourKvMeter", "title": "t", "text": "{preemptions:0}" }
            """));
        narrator.Reset(hub);
        Poll(10);
        narrator.Evaluate(hub);
        hub.OnMetricsMissing();
        hub.BeginBatch(16);
        narrator.Evaluate(hub);                      // the new run, seen with no reading
        Poll(13);
        Assert.Equal("3", Assert.Single(narrator.Evaluate(hub)).Text);
    }

    [Fact]
    public async Task A_scenario_picked_after_a_run_doesn_t_narrate_the_run_that_is_over()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: ContentFolder()));
        var cues = new List<ObserveCue>();
        c.CueChanged += cue => { if (cue is not null) lock (cues) cues.Add(cue); };
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.NotNull(c.Narration);                 // read, as Observe's page does when it opens
        await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
        Assert.True(await c.PrepareScenarioAsync(c.Scenarios.Single(s => s.Id == "kv-pressure"), ct));
        for (int i = 0; i < 30; i++) { lock (cues) if (cues.Count > 0) break; await Task.Delay(100, ct); }
        lock (cues) Assert.Equal("scenario:kv-pressure", Assert.Single(cues).Id);
        c.ContinueAfterCue();                        // read: whatever queued behind it shows next
        await Task.Delay(1500, ct);
        lock (cues) Assert.DoesNotContain(cues, x => x.Id is "start" or "done");
    }

    [Fact]
    public async Task Assist_turned_on_after_a_run_doesn_t_narrate_the_run_that_is_over()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: ContentFolder()));
        var cues = new List<ObserveCue>();
        c.CueChanged += cue => { if (cue is not null) lock (cues) cues.Add(cue); };
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.NotNull(c.Narration);                 // read, as Observe's page does when it opens: its narrator exists
        Assert.False(c.Narrate);
        await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
        c.Assist = true;
        await Task.Delay(1500, ct);
        lock (cues) Assert.DoesNotContain(cues, x => x.Id is "start" or "done");
        // The next run is narrated.
        await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
        for (int i = 0; i < 100; i++) { lock (cues) if (cues.Any(x => x.Id == "start")) break; await Task.Delay(100, ct); }
        lock (cues) Assert.Contains(cues, x => x.Id == "start");
    }

    [Fact]
    public void ARuleFiresOnceWhenItBecomesTrue()
    {
        var narrator = new Narrator(Rules("""
            { "id": "queue", "when": "waiting > 0", "target": "TourQueue", "title": "A queue", "text": "{waiting:0} wait while {running:0} run." },
            { "id": "again", "when": "waiting > 0", "once": false, "target": "TourQueue", "title": "Again", "text": "x" },
            { "id": "done", "when": "batch_finished", "target": "TourSplit", "title": "Done", "text": "{agents:0} agents" }
            """));
        var hub = new ObservatoryHub();
        narrator.Reset(hub);
        hub.BeginBatch(4);
        Assert.Empty(narrator.Evaluate(hub));
        Metrics(hub, running: 2, waiting: 2);
        var fired = narrator.Evaluate(hub);
        Assert.Equal(["queue", "again"], fired.Select(c => c.Id));
        Assert.Equal("2 wait while 2 run.", fired[0].Text);
        Assert.Empty(narrator.Evaluate(hub));            // still true: an edge, not a level
        Metrics(hub, running: 4, waiting: 0);
        Assert.Empty(narrator.Evaluate(hub));
        Metrics(hub, running: 3, waiting: 1);
        Assert.Equal(["again"], narrator.Evaluate(hub).Select(c => c.Id));   // once: false fires on every new edge
        hub.EndBatch();
        var done = Assert.Single(narrator.Evaluate(hub));
        Assert.Equal("4 agents", done.Text);
        Assert.Empty(narrator.Evaluate(hub));

        // A new run: "once" means once per run.
        hub.BeginBatch(4);
        Metrics(hub, running: 1, waiting: 0);
        narrator.Evaluate(hub);
        Metrics(hub, running: 1, waiting: 5);
        Assert.Contains(narrator.Evaluate(hub), c => c.Id == "queue");
    }

    [Fact]
    public void EventsAndCountsFollowTheRun()
    {
        var narrator = new Narrator(Rules("""
            { "id": "sent", "when": "first_request", "target": "TourStack", "title": "t", "text": "{inflight:0} in flight" },
            { "id": "tok", "when": "first_token", "target": "TourSpans", "title": "First token after {ttft_ms:0} ms", "text": "{lanes_waiting:0} still wait" },
            { "id": "tool", "when": "tool_started", "target": "TourLanes", "title": "t", "text": "{lanes_tool:0} in a tool, {tool_ms:0} ms" },
            { "id": "fin", "when": "agent_finished && lanes_done >= 1", "target": "TourLanes", "title": "t", "text": "{lanes_done:0} done" }
            """));
        var hub = new ObservatoryHub(new HubClock(() => 0));      // a clock that stands still: times passed in below
        narrator.Reset(hub);
        hub.ToolPause = TimeSpan.FromMilliseconds(600);
        hub.BeginBatch(2, 0);
        long a = hub.CallStarted(0, AgentStep.Plan, 100, 10, 0.0);
        long b = hub.CallStarted(1, AgentStep.Plan, 100, 10, 0.0);
        var c1 = Assert.Single(narrator.Evaluate(hub));
        Assert.Equal("2 in flight", c1.Text);
        hub.Tokens(a, "x", 1, 0.25);
        var c2 = Assert.Single(narrator.Evaluate(hub));
        Assert.Equal("First token after 250 ms", c2.Title);
        Assert.Equal("1 still wait", c2.Text);
        hub.CallFinished(a, null, "x", 0.3);
        hub.ToolStarted(0, 0.3);
        Assert.Equal("1 in a tool, 600 ms", Assert.Single(narrator.Evaluate(hub)).Text);
        hub.Tokens(b, "y", 1, 0.4);
        hub.CallFinished(b, null, "y", 0.5);
        hub.AgentFinished(1, LaneStatus.Done, null, 0.5);
        Assert.Equal("1 done", Assert.Single(narrator.Evaluate(hub)).Text);
    }

    /// <summary>
    /// The shipped router cards: silent with one engine; with two, the router card at the first request and, at the
    /// end of the run, each replica's hit rate and how many agents the router split across both.
    /// </summary>
    [Fact]
    public void TheRouterCardsSpeakOnlyWithTwoReplicasAndCountTheSplitAgents()
    {
        var shipped = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(ContentFolder(), "narration.json")))!["cues"]!.AsArray();
        string cues = string.Join(",", shipped.Where(c => (string?)c!["id"] is "router" or "router-hits").Select(c => c!.ToJsonString()));
        var narrator = new Narrator(Rules(cues));
        Assert.Equal(2, cues.Split("\"id\"").Length - 1);

        // One engine: neither card.
        var one = new ObservatoryHub(new HubClock(() => 0));
        narrator.Reset(one);
        one.BeginBatch(1, 0);
        one.CallStarted(0, AgentStep.Plan, 100, 10, 0.0);
        Assert.Empty(narrator.Evaluate(one));
        one.EndBatch(1);
        Assert.Empty(narrator.Evaluate(one));

        // Two replicas: agent 1's calls go to both, agent 2's to one.
        var hub = new ObservatoryHub(new HubClock(() => 0));
        hub.Server = hub.Server with { Replicas = 2, Routing = "round-robin" };
        narrator.Reset(hub);
        hub.BeginBatch(2, 0);
        long a = hub.CallStarted(0, AgentStep.Plan, 100, 10, 0.0);
        long b = hub.CallStarted(1, AgentStep.Plan, 100, 10, 0.0);
        hub.RequestRouted(a, 0, 0.0);
        hub.RequestRouted(b, 1, 0.0);
        Assert.Equal("router", Assert.Single(narrator.Evaluate(hub)).Id);
        hub.CallFinished(a, null, "x", 0.5);
        long a2 = hub.CallStarted(0, AgentStep.Answer, 100, 10, 0.6);
        hub.RequestRouted(a2, 1, 0.6);
        hub.OnMetrics(new MetricsSnapshot
        {
            At = 0.7,
            Engines = [new EngineMetrics { Engine = "0", PrefixQueries = 1000, PrefixHits = 800 }, new EngineMetrics { Engine = "1", PrefixQueries = 1000, PrefixHits = 500 }],
        });
        hub.EndBatch(1);
        var hits = Assert.Single(narrator.Evaluate(hub));
        Assert.Equal("Replica 1 hits 80%, replica 2 50%", hits.Title);
        Assert.Contains("1 of 2 agents had calls on both replicas", hits.Text);

        // "One step serves all N sequences" is one engine's story: the batching card stays silent with two replicas.
        var batching = NarrationScript.Load(Path.Combine(ContentFolder(), "narration.json")).Cues.Single(c => c.Id == "batching");
        var busy = Values(("running", 8), ("tokps", 900), ("replicas", 1));
        Assert.True(batching.When.Evaluate(busy, new HashSet<string>()));
        busy["replicas"] = 2;
        Assert.False(batching.When.Evaluate(busy, new HashSet<string>()));
    }

    [Fact]
    public void TheEndOfRunSplitAddsUp()
    {
        var narrator = new Narrator(Rules("""
            { "id": "done", "when": "batch_finished", "target": "TourSplit", "title": "t", "text": "{batch_s:0.0} s: {queue_pct:0}% queue, {decode_pct:0}% decode, {tool_pct:0}% tool" }
            """));
        var hub = new ObservatoryHub(new HubClock(() => 0));
        narrator.Reset(hub);
        hub.BeginBatch(1, 0);
        long a = hub.CallStarted(0, AgentStep.Plan, 100, 10, 0);
        hub.Tokens(a, "x", 1, 1);                 // 1 s before the first token
        hub.Tokens(a, "y", 1, 3);                 // 2 s of decode, to the last token
        hub.CallFinished(a, null, "xy", 3);
        hub.ToolStarted(0, 3);
        hub.ToolFinished(0, "ok", 4);             // 1 s of tool
        hub.AgentFinished(0, LaneStatus.Done, null, 4);
        hub.EndBatch(4);
        Assert.Equal("4.0 s: 25% queue, 50% decode, 25% tool", Assert.Single(narrator.Evaluate(hub)).Text);
    }

    [Fact]
    public async Task APausingCueStopsTheReplayClockUntilTheUserContinues()
    {
        var ct = TestContext.Current.CancellationToken;
        string content = ReplayTests.TempFolder();
        File.WriteAllText(Path.Combine(content, "narration.json"), """
            { "cues": [
              { "id": "tok", "when": "first_token", "target": "TourSpans", "title": "First token after {ttft_ms:0} ms", "text": "Prefill is over.", "pause": true },
              { "id": "tool", "when": "tool_started", "target": "TourLanes", "title": "A tool", "text": "It leaves the GPU." }
            ] }
            """);
        string session = ReplayTests.WriteSession(ReplayTests.TempFolder(), ReplayTests.OneAgentSession);
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));
        var cues = new List<ObserveCue?>();
        var shown = new SemaphoreSlim(0);
        c.CueChanged += cue => { lock (cues) cues.Add(cue); shown.Release(); };
        await c.StartReplayAsync(session, speed: 1, ct);
        Assert.True(c.Narrate);                                   // a replay narrates by default
        Assert.True(await shown.WaitAsync(TimeSpan.FromSeconds(10), ct));
        var card = c.CurrentCue!;
        Assert.Equal("tok", card.Id);
        Assert.Equal("First token after 100 ms", card.Title);
        Assert.True(card.Pause);
        Assert.True(c.Player!.CuePaused);
        Assert.True(c.Hub.Clock.Paused);
        Assert.True(c.Hub.Replay!.WaitingForCue);
        double held = c.Hub.Now;
        await Task.Delay(400, ct);
        Assert.Equal(held, c.Hub.Now);                           // the clock stands still on the card
        lock (c.Hub.Sync) Assert.Equal(LaneStatus.Streaming, c.Hub.Lanes[0].Status);

        c.ContinueAfterCue();
        Assert.False(c.Player.CuePaused);
        Assert.False(c.Hub.Clock.Paused);
        await c.Player.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        lock (c.Hub.Sync) Assert.Equal(LaneStatus.Done, c.Hub.Lanes[0].Status);
        lock (cues) Assert.Contains(cues, x => x?.Id == "tool" && !x.Pause);   // a card that doesn't pause plays on
        Assert.False(c.Player.CuePaused);
    }

    [Fact]
    public async Task NarrationOffLetsTheReplayPlayThrough()
    {
        var ct = TestContext.Current.CancellationToken;
        string session = ReplayTests.WriteSession(ReplayTests.TempFolder(), ReplayTests.OneAgentSession);
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: ContentFolder()));
        c.NarrateReplay = false;
        int shown = 0;
        c.CueChanged += cue => { if (cue is not null) Interlocked.Increment(ref shown); };
        await c.StartReplayAsync(session, speed: 4, ct);
        Assert.False(c.Narrate);
        await c.Player!.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        Assert.Equal(0, shown);
        Assert.NotNull(c.Narration);                              // loaded all the same
        Assert.Null(c.NarrationError);
    }

    [Fact]
    public async Task OutsideAReplayCardsNeverPause()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: ContentFolder()) with { Narrate = true });
        var cues = new List<ObserveCue>();
        c.CueChanged += cue => { if (cue is not null) lock (cues) cues.Add(cue); };
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.True(c.Narrate);
        await c.RunAgentsAsync(4).WaitAsync(TimeSpan.FromSeconds(30), ct);
        for (int i = 0; i < 30; i++) { lock (cues) if (cues.Count > 0) break; await Task.Delay(100, ct); }
        lock (cues)
        {
            Assert.NotEmpty(cues);
            Assert.Equal("start", cues[0].Id);
            Assert.All(cues, x => Assert.False(x.Pause));
        }
        Assert.False(c.Hub.Clock.Paused);
    }

    [Fact]
    public void AMissingNarrationFileSaysSo()
    {
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: ReplayTests.TempFolder()));
        Assert.Null(c.Narration);
        Assert.Contains("narration.json", c.NarrationError);
    }
}
