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

    [Fact]
    public async Task A_story_that_does_not_parse_fails_its_replay_before_anything_stops()
    {
        var ct = TestContext.Current.CancellationToken;
        var (content, session) = Folder("""{ "title": "x", "cues": [ { "id": "a", "when": "first_token", "target": "Nowhere", "title": "t", "text": "t" } ] }""");
        using var c = new ObservatoryController(ReplayTests.Sim(ReplayTests.TempFolder(), content: content));
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        var e = await Assert.ThrowsAsync<NarrationException>(() => c.StartReplayAsync(session, speed: 2, ct));
        Assert.Contains(".story.json", e.Message);
        Assert.Null(c.Player);
        Assert.Equal(ObservatoryMode.Simulated, c.Mode);            // still simulating: nothing was torn down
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
            Assert.NotNull(ObserveSession.ReadHeader(session));
            _ = story.ScriptWith(usual);                            // no id clashes
        }
    }

    /// <summary>Each bundled story's cards all show when its recording plays, in the file's order: a card whose
    /// condition the recording never meets would be dead text.</summary>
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
                await c.StartReplayAsync(listing.Path, speed: 4, ct);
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
}
