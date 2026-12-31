using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Replay;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Stories: bundled recordings with their own narration, in content/observe/recordings.</summary>
public class StoryTests
{
    const string Usual = """
        { "cues": [ { "id": "tool", "when": "tool_started", "target": "TourLanes", "title": "A tool", "text": "It leaves the GPU." } ] }
        """;

    const string Story = """
        { "title": "One agent, told", "about": "A test story.",
          "cues": [ { "id": "story-token", "when": "first_token", "target": "TourSpans", "title": "This run's first token", "text": "After {ttft_ms:0} ms." } ] }
        """;

    /// <summary>A content folder with the usual narration and one story beside a recording of one agent.</summary>
    static (string Content, string Session) Folder(string story)
    {
        string content = ReplayTests.TempFolder();
        File.WriteAllText(Path.Combine(content, "narration.json"), Usual);
        string stories = Path.Combine(content, "recordings");
        Directory.CreateDirectory(stories);
        string session = ReplayTests.WriteSession(stories, ReplayTests.OneAgentSession);
        File.WriteAllText(SessionStory.PathFor(session), story);
        return (content, session);
    }

    [Fact]
    public void A_story_needs_a_title_and_known_keys_and_keeps_the_usual_cues_by_default()
    {
        var s = SessionStory.Parse(Story);
        Assert.Equal("One agent, told", s.Title);
        Assert.Equal("A test story.", s.About);
        Assert.True(s.General);
        Assert.Equal(["story-token", "tool"], s.ScriptWith(NarrationScript.Parse(Usual)).Cues.Select(c => c.Id));
        Assert.Equal(["story-token"], (s with { General = false }).ScriptWith(NarrationScript.Parse(Usual)).Cues.Select(c => c.Id));

        Assert.Contains("title", Assert.Throws<NarrationException>(() => SessionStory.Parse("""{ "cues": [] }""")).Message);
        Assert.Contains("\"speed\"", Assert.Throws<NarrationException>(() => SessionStory.Parse("""{ "title": "x", "speed": 1, "cues": [] }""")).Message);
        // A story's cue with the id of a usual one would be ambiguous.
        var clash = SessionStory.Parse(Story.Replace("story-token", "tool"));
        Assert.Contains("in both", Assert.Throws<NarrationException>(() => clash.ScriptWith(NarrationScript.Parse(Usual))).Message);
    }

    [Fact]
    public void Stories_are_listed_after_the_sample_and_a_broken_one_is_left_out()
    {
        var (content, session) = Folder(Story);
        File.Copy(session, Path.Combine(content, "sample-session.jsonl"));
        string broken = Path.Combine(content, "recordings", "zz-broken.jsonl");
        File.Copy(session, broken);
        File.WriteAllText(SessionStory.PathFor(broken), """{ "title": "x", "cues": [ { "id": "a" } ] }""");
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));

        var list = c.ListSessions();
        Assert.Equal(2, list.Count);
        Assert.StartsWith("Sample · ", list[0].Label);
        Assert.Equal("Story · One agent, told", list[1].Label);
        Assert.True(list[1].Bundled);

        // A story file that can't be read leaves out only its own story.
        string first = Path.Combine(content, "recordings", "a-first.jsonl");
        File.Copy(session, first);
        File.WriteAllText(SessionStory.PathFor(first), Story.Replace("One agent, told", "Locked"));
        using (new FileStream(SessionStory.PathFor(first), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Equal(["Story · One agent, told"], c.ListSessions().Where(s => s.Story is not null).Select(s => s.Label));
        Assert.Equal(["Story · Locked", "Story · One agent, told"], c.ListSessions().Where(s => s.Story is not null).Select(s => s.Label));
    }

    [Fact]
    public void A_story_beside_your_own_recording_is_labelled_and_compare_still_takes_it_as_yours()
    {
        var (content, session) = Folder(Story);
        string sessions = ReplayTests.TempFolder();
        string mine = Path.Combine(sessions, "mine.jsonl");
        File.Copy(session, mine);
        File.WriteAllText(SessionStory.PathFor(mine), Story.Replace("One agent, told", "My draft"));
        using var c = new ObservatoryController(ReplayTests.Sim(sessions, content: content));
        var own = Assert.Single(c.ListSessions(), s => !s.Bundled);
        Assert.Equal("Story · My draft", own.Label);
    }

    [Fact]
    public async Task A_storys_replay_plays_its_own_cues_then_the_usual_ones_and_forgets_them_after()
    {
        var ct = TestContext.Current.CancellationToken;
        var (content, session) = Folder(Story);
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));
        var cues = new List<ObserveCue>();
        c.CueChanged += cue => { if (cue is not null) lock (cues) cues.Add(cue); };
        bool Seen(string id) { lock (cues) return cues.Any(x => x.Id == id); }

        await c.StartReplayAsync(session, speed: 2, ct);
        Assert.Equal("One agent, told", c.Story?.Title);
        await c.Player!.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        // A card shows at least 2.5 s before the next takes its place: the usual one comes after the story's.
        for (int i = 0; i < 100 && !Seen("tool"); i++) await Task.Delay(100, ct);
        lock (cues)
        {
            Assert.Contains(cues, x => x.Id == "story-token" && x.Title == "This run's first token" && x.Text == "After 100 ms.");
            Assert.Contains(cues, x => x.Id == "tool");
            // The story's card first: its cards come before the usual ones (the tool starts after the first token).
            Assert.True(cues.FindIndex(x => x.Id == "story-token") < cues.FindIndex(x => x.Id == "tool"));
        }

        // The same session from the user's own folder has no story: the usual cues only.
        string plain = ReplayTests.WriteSession(ReplayTests.TempFolder(), ReplayTests.OneAgentSession);
        lock (cues) cues.Clear();
        await c.StartReplayAsync(plain, speed: 2, ct);
        Assert.Null(c.Story);
        await c.Player!.Completion.WaitAsync(TimeSpan.FromSeconds(10), ct);
        for (int i = 0; i < 100 && !Seen("tool"); i++) await Task.Delay(100, ct);
        lock (cues)
        {
            Assert.DoesNotContain(cues, x => x.Id == "story-token");
            Assert.Contains(cues, x => x.Id == "tool");
        }
    }

    [Theory]
    [InlineData("""{ "title": "x", "cues": [ { "id": "a", "when": "first_token", "target": "Nowhere", "title": "t", "text": "t" } ] }""", ".story.json")]
    [InlineData("""{ "title": "x", "cues": [ { "id": "tool", "when": "first_token", "target": "TourSpans", "title": "t", "text": "t" } ] }""", "in both")]
    public async Task A_story_that_does_not_parse_or_clashes_fails_its_replay_before_anything_stops(string story, string said)
    {
        var ct = TestContext.Current.CancellationToken;
        var (content, session) = Folder(story);
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        var e = await Assert.ThrowsAsync<NarrationException>(() => c.StartReplayAsync(session, speed: 2, ct));
        Assert.Contains(said, e.Message);
        Assert.Null(c.Player);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);            // still simulating: nothing was torn down
        Assert.NotNull(c.Simulator);
    }

    [Fact]
    public async Task A_replay_overtaken_while_its_file_loads_says_it_did_not_start()
    {
        var ct = TestContext.Current.CancellationToken;
        // A long session, so it is still loading when Simulated is pressed.
        var text = new System.Text.StringBuilder(ReplayTests.OneAgentSession.ReplaceLineEndings("\n").TrimEnd()).Append('\n');
        for (int i = 0; i < 60_000; i++) text.Append("{\"t\":0.3,\"e\":\"gpu_status\",\"text\":\"filler to make the file slow to read\"}\n");
        string big = ReplayTests.WriteSession(ReplayTests.TempFolder(), text.ToString());
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder()));
        var replay = c.StartReplayAsync(big, speed: 1, ct);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.False(await replay);                                   // Simulated was asked for after it: Simulated stays
        Assert.Null(c.Player);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);
        Assert.True(await c.StartReplayAsync(big, speed: 1, ct));     // on its own it plays
        Assert.NotNull(c.Player);
    }

    /// <summary>Every bundled story parses against the shipped narration, has a session beside it, and names its card.</summary>
    [Fact]
    public void The_bundled_stories_parse_with_the_shipped_narration()
    {
        string folder = Path.Combine(NarrationTests.ContentFolder(), "recordings");
        if (!Directory.Exists(folder)) return;
        var usual = NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json"));
        foreach (var file in Directory.GetFiles(folder, "*.story.json"))
        {
            string session = file[..^".story.json".Length] + ".jsonl";
            Assert.True(File.Exists(session), $"{Path.GetFileName(file)} has no session beside it");
            var story = SessionStory.For(session)!;
            Assert.NotEmpty(story.Script.Cues);
            Assert.DoesNotContain("TODO", File.ReadAllText(file));           // a skeleton from story_timeline.py, filled in
            Assert.NotNull(ObserveSession.ReadHeader(session));
            _ = story.ScriptWith(usual);                            // no id clashes
        }
    }

    /// <summary>Each bundled story's cards all show when its recording plays at 1×, in the file's order: a card whose
    /// condition the recording never meets, or meets for less than about three narration ticks (0.1 s each), would be
    /// dead text or a card that shows only sometimes.</summary>
    [Fact]
    public async Task Every_card_of_every_bundled_story_shows_in_order()
    {
        var ct = TestContext.Current.CancellationToken;
        string content = NarrationTests.ContentFolder();
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));
        var stories = c.ListSessions().Where(s => s.Story is not null).ToList();
        Assert.NotEmpty(stories);
        foreach (var listing in stories)
        {
            var expected = SessionStory.For(listing.Path)!.Script.Cues.Select(x => x.Id).ToList();
            var seen = new List<string>();
            var shown = new SemaphoreSlim(0);
            void OnCue(ObserveCue? cue) { if (cue is not null) { lock (seen) seen.Add(cue.Id); shown.Release(); } }
            c.CueChanged += OnCue;
            try
            {
                await c.StartReplayAsync(listing.Path, speed: 1, ct);
                var player = c.Player!;
                var deadline = DateTime.UtcNow.AddSeconds(90);
                while (!player.Completion.IsCompleted || shown.CurrentCount > 0)
                {
                    Assert.True(DateTime.UtcNow < deadline, $"{listing.Label}: only {string.Join(", ", seen)} showed");
                    if (!await shown.WaitAsync(TimeSpan.FromMilliseconds(200), ct)) continue;
                    if (c.CurrentCue is { Pause: true }) c.ContinueAfterCue();
                }
                for (int i = 0; i < 40 && seen.Count < expected.Count; i++) await Task.Delay(100, ct);   // a last card's wait
                lock (seen) Assert.Equal(expected, seen);
            }
            finally { c.CueChanged -= OnCue; }
        }
    }

    [Fact]
    public async Task Narration_turned_on_after_the_first_preemption_still_shows_the_preemption_card_with_the_run_s_count()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: NarrationTests.ContentFolder()));
        var path = c.ListSessions().Single(s => Path.GetFileName(s.Path) == "story-3-kv-pressure.jsonl").Path;
        var seen = new List<ObserveCue>();
        c.CueChanged += cue => { if (cue is not null) lock (seen) seen.Add(cue); };
        await c.StartReplayAsync(path, speed: 1, ct);
        c.Narrate = false;
        var player = c.Player!;
        // On again after the recording's first preemption (t 1.98 s), before its second (4.48 s).
        while (c.Hub.Replay is not { } r || r.RecordedTime(c.Hub.Now) < 2.3)
        {
            Assert.False(player.Completion.IsCompleted);
            await Task.Delay(20, ct);
        }
        lock (seen) seen.Clear();
        c.Narrate = true;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        while (!player.Completion.IsCompleted)
        {
            Assert.True(DateTime.UtcNow < deadline);
            if (c.CurrentCue is { Pause: true }) c.ContinueAfterCue();
            await Task.Delay(50, ct);
        }
        for (int i = 0; i < 40; i++) { lock (seen) if (seen.Any(x => x.Id == "kv-done")) break; await Task.Delay(100, ct); }
        lock (seen)
        {
            var ids = seen.Select(x => x.Id).ToList();
            Assert.Contains("kv-preempt", ids);                     // the next preemption, seen happen, shows it
            Assert.True(ids.IndexOf("kv-preempt") < ids.IndexOf("kv-done"), string.Join(", ", ids));
            Assert.Contains("preempted 6 times", seen.Single(x => x.Id == "kv-done").Text);   // the run's, from its start
        }
    }

    /// <summary>Assist over real recordings: never "Idle" while the agents' requests are out, never a claim the
    /// story's own cards contradict, and a preemption explained when one happens.</summary>
    [Theory]
    // The sample's queue drains at 1.43 s: its prompts are credited then, and no prefill runs until 2.92 s.
    [InlineData("sample-session.jsonl", 3.0, 0.0, 0.0, 1.6, 2.9)]
    // The long prompt prefills from the reading at 0.49 s (story 1) or 0.35 s (story 2) until the one after its end:
    // checked from 0.3 s after its first reading, a margin for a replay that lags on a loaded machine.
    [InlineData("story-1-long-prompt.jsonl", double.PositiveInfinity, 0.79, 0.95, 0.0, 0.0)]
    [InlineData("story-2-long-prompt-capped.jsonl", double.PositiveInfinity, 0.65, 1.3, 0.0, 0.0)]
    [InlineData("story-3-kv-pressure.jsonl", double.PositiveInfinity, 0.0, 0.0, 0.0, 0.0)]
    public async Task Assist_over_a_recording_says_what_was_true_at_each_moment(string file, double until, double prefillFrom, double prefillTo, double noPrefillFrom, double noPrefillTo)
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: NarrationTests.ContentFolder()));
        var path = c.ListSessions().Single(s => Path.GetFileName(s.Path) == file).Path;
        await c.StartReplayAsync(path, speed: 1, ct);
        c.Assist = true;
        var player = c.Player!;
        var lines = new List<string>();
        int idleWhileOut = 0;
        var notPrefill = new List<string>();
        var falsePrefill = new List<string>();
        var deadline = DateTime.UtcNow.AddSeconds(90);
        while (!player.Completion.IsCompleted && !(c.Hub.Replay is { } r && r.RecordedTime(c.Hub.Now) >= until))
        {
            Assert.True(DateTime.UtcNow < deadline);
            if (c.CurrentCue is { Pause: true }) c.ContinueAfterCue();
            double at = c.Hub.Replay is { } rr ? rr.RecordedTime(c.Hub.Now) : 0;
            var (text, inFlight) = c.AssistNow();      // one moment's line and requests, read together
            if (text is not null)
            {
                if (lines.Count == 0 || lines[^1] != text) lines.Add(text);
                if (text.StartsWith("Idle", StringComparison.Ordinal) && inFlight > 0) idleWhileOut++;
                if (at >= prefillFrom && at < prefillTo && !text.StartsWith("Prefill", StringComparison.Ordinal)) notPrefill.Add($"{at:0.00}: {text}");
                if (at >= noPrefillFrom && at < noPrefillTo && text.StartsWith("Prefill", StringComparison.Ordinal)) falsePrefill.Add($"{at:0.00}: {text}");
            }
            await Task.Delay(20, ct);
        }
        string all = string.Join("\n", lines);
        Assert.True(idleWhileOut <= 3, $"Idle in {idleWhileOut} samples with requests in flight:\n{all}");
        Assert.Contains(lines, l => !l.StartsWith("Idle", StringComparison.Ordinal));
        // While the long prompt prefills, the line says so; and no line quotes a prompt rate the counters can't give.
        Assert.True(notPrefill.Count == 0, "not Prefill while the long prompt prefilled:\n" + string.Join("\n", notPrefill.Take(5)));
        Assert.True(falsePrefill.Count == 0, "Prefill with none running:\n" + string.Join("\n", falsePrefill.Take(5)));
        Assert.DoesNotContain(lines, l => l.Contains("prompt tokens/s", StringComparison.Ordinal));
        if (prefillTo > 0) Assert.Contains(lines, l => l.StartsWith("Prefill: 12,000 prompt tokens the server admitted", StringComparison.Ordinal));
        if (file.StartsWith("story-3", StringComparison.Ordinal))
            Assert.Contains(lines, l => l.StartsWith("Preemption: the KV cache ran out of blocks", StringComparison.Ordinal));
    }

    /// <summary>What a recording shows, for checking the numbers a story's cards quote.</summary>
    sealed record Recorded(double[] PlanTtftMs, double[] AnswerTtftMs, double[] PlanMsPerToken, double[] PlanEndsAfterStart,
        double RunSeconds, (double Hits, double Lookups) PlanPrefix, double Start, double FirstPlanToken)
    {
        public static Recorded From(string path)
        {
            var calls = new Dictionary<long, (double T, string Step)>();
            var first = new Dictionary<long, double>();
            var last = new Dictionary<long, double>();
            var plan = new List<double>(); var answer = new List<double>(); var perToken = new List<double>(); var ends = new List<double>();
            double start = double.NaN, end = double.NaN, pq = double.NaN, ph = double.NaN;
            (double, double) prefix = (0, 0);
            foreach (var line in File.ReadLines(path).Skip(1))
            {
                using var d = System.Text.Json.JsonDocument.Parse(line);
                var e = d.RootElement;
                double t = e.GetProperty("t").GetDouble();
                switch (e.GetProperty("e").GetString())
                {
                    case "batch": if (double.IsNaN(start)) start = t; break;
                    case "end_batch": end = t; break;
                    case "call": calls[e.GetProperty("id").GetInt64()] = (t, e.GetProperty("step").GetString()!); break;
                    case "tok":
                        long id = e.GetProperty("id").GetInt64();
                        last[id] = t;
                        if (calls.TryGetValue(id, out var c) && first.TryAdd(id, t)) (c.Step == "plan" ? plan : answer).Add((t - c.T) * 1000);
                        break;
                    case "done":
                        long di = e.GetProperty("id").GetInt64();
                        if (calls.TryGetValue(di, out var dc) && dc.Step == "plan" && first.TryGetValue(di, out var f))
                        {
                            int n = e.GetProperty("usage").GetProperty("completion").GetInt32();
                            perToken.Add((last[di] - f) * 1000 / (n - 1));
                            ends.Add(t - start);
                        }
                        break;
                    case "metrics":
                        var m = e.GetProperty("m");
                        if (!m.TryGetProperty("pq", out var q) || q.ValueKind != System.Text.Json.JsonValueKind.Number) break;
                        double nq = q.GetDouble(), nh = m.GetProperty("ph").GetDouble();
                        // The poll that counted the plan calls' lookups: the first after the run starts with a cache hit.
                        if (!double.IsNaN(pq) && !double.IsNaN(start) && prefix == (0, 0) && nh > ph) prefix = (nh - ph, nq - pq);
                        pq = nq; ph = nh;
                        break;
                }
            }
            double firstPlan = first.Where(f => calls[f.Key].Step == "plan").Select(f => f.Value).DefaultIfEmpty(double.NaN).Min();
            return new([.. plan], [.. answer], [.. perToken], [.. ends], end - start, prefix, start, firstPlan);
        }
    }

    static string Texts(string story) => string.Join(" ", SessionStory.For(Path.Combine(NarrationTests.ContentFolder(), "recordings", story + ".jsonl"))!
        .Script.Cues.Select(c => c.Text.Source + " " + c.Title.Source));

    /// <summary>The long-prompt stories quote numbers from their recordings and from each other's: recording either
    /// again must update its cards. (The other client's answer times come from the client, not the recording.)</summary>
    [Fact]
    public void The_long_prompt_stories_quote_their_recordings()
    {
        string folder = Path.Combine(NarrationTests.ContentFolder(), "recordings");
        var plain = Recorded.From(Path.Combine(folder, "story-1-long-prompt.jsonl"));
        var capped = Recorded.From(Path.Combine(folder, "story-2-long-prompt-capped.jsonl"));
        string one = Texts("story-1-long-prompt"), two = Texts("story-2-long-prompt-capped");
        static string N(double x) => x.ToString("#,0", System.Globalization.CultureInfo.InvariantCulture);
        static string D(double x) => x.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture);

        Assert.Equal(4, plain.PlanTtftMs.Length);
        Assert.Equal(4, capped.PlanTtftMs.Length);
        // Story 1: the answer calls' first tokens, how much later the plan calls' came, and the prefix-cache hits.
        Assert.Contains($"in {N(Math.Round(plain.AnswerTtftMs.Min() / 10) * 10)} to {N(Math.Round(plain.AnswerTtftMs.Max() / 10) * 10)} ms", one);
        double ttft = plain.PlanTtftMs.Max();
        Assert.Contains($"{N(Math.Round(ttft / plain.AnswerTtftMs.Max()))} to {N(Math.Round(ttft / plain.AnswerTtftMs.Min()))}× later", one);
        Assert.Contains($"{N(plain.PlanPrefix.Hits)} of their {N(plain.PlanPrefix.Lookups)} prompt tokens", one);
        // "0.2 s in, still no first token": its clock_s is 0.2 s after the run starts, and the card holds for at least
        // 0.25 s of the recording before the first token, so it shows at any speed.
        var blocked = SessionStory.For(Path.Combine(folder, "story-1-long-prompt.jsonl"))!.Script.Cues.Single(x => x.Id == "lp-blocked");
        using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "story-1-long-prompt.story.json"))))
        {
            string when = doc.RootElement.GetProperty("cues").EnumerateArray().Single(x => x.GetProperty("id").GetString() == "lp-blocked").GetProperty("when").GetString()!;
            double at = double.Parse(System.Text.RegularExpressions.Regex.Match(when, @"clock_s >= ([\d.]+)").Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            Assert.StartsWith($"{D(at - plain.Start)} s in", blocked.Title.Source);
            Assert.True(plain.FirstPlanToken - at >= 0.25, $"the card holds only {plain.FirstPlanToken - at:0.00} s");
        }
        // Story 2 against story 1.
        Assert.Contains($"It was {N(ttft)} ms without the cap", two);
        Assert.InRange(capped.PlanTtftMs.Max() / ttft, 0.4, 0.6);                                  // "about half"
        Assert.Contains($"came {N(Math.Round(capped.PlanMsPerToken.Min()))} to {N(Math.Round(capped.PlanMsPerToken.Max()))} ms apart, against " +
            $"{N(Math.Round(plain.PlanMsPerToken.Min()))} to {N(Math.Round(plain.PlanMsPerToken.Max()))} without the cap", two);
        Assert.Contains($"against {D(plain.RunSeconds)} s without the cap", two);
        Assert.InRange(capped.PlanEndsAfterStart.Max() - plain.PlanEndsAfterStart.Max(), -0.1, 0.1);   // "at about the same time"
    }
}
