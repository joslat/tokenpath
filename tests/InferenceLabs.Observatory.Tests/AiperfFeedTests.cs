using System.Net;
using System.Net.Sockets;
using System.Text;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Replay;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// AIPerf as a named client in Observe (roadmap item 2, stage 3): reading AIPerf's live API, comparing its numbers
/// with the server's over the same seconds, recording them, and the simulator's AIPerf-like client.
/// The fixtures are a real AIPerf 0.15 run's <c>/api/metrics</c> and <c>/api/progress</c> (against Lab 1's mock server).
/// </summary>
public class AiperfFeedTests
{
    static string Fixture(string name)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var f = Path.Combine(d.FullName, "tests", "InferenceLabs.Observatory.Tests", "Fixtures", "aiperf-api", name);
            if (File.Exists(f)) return File.ReadAllText(f);
        }
        throw new FileNotFoundException(name);
    }

    [Fact]
    public void A_real_AIPerf_reading_is_parsed()
    {
        var s = AiperfFeed.Parse(Fixture("metrics.json"), Fixture("progress.json"), 12.5, 9300);
        Assert.NotNull(s);
        Assert.Equal("mock-llm", s.Model);
        Assert.Equal("c5d83a877c51", s.BenchmarkId);
        Assert.Equal(4, s.Concurrency);
        Assert.Equal(9300, s.Port);
        Assert.Equal(12.5, s.At);
        Assert.Equal("profiling", s.State);
        Assert.Equal(40.0, s.Percent!.Value, 1);            // 10 s of a 25 s run
        Assert.Equal(76, s.Sent);
        Assert.Equal(72, s.Completed);                      // progress is newer than the metrics' 62
        Assert.Equal(0, s.Errors);
        Assert.Equal(53.74, s.Ttft.Avg!.Value, 2);
        Assert.Equal(62, s.Ttft.Count);
        Assert.Equal(3332.17, s.Ttft.Sum, 1);
        Assert.Equal(9.98, s.Itl.Avg!.Value, 2);
        Assert.Equal(200, s.InputTokens.Avg);
        Assert.Equal(222.05, s.UsagePromptTokens.Avg!.Value, 2);   // the chat template adds tokens
        Assert.Equal(356.4, s.OutputTokensPerSecond!.Value, 1);
        Assert.False(s.Simulated);
        Assert.Equal("AIPerf", s.Name);
    }

    [Fact]
    public void Only_AIPerf_counts_and_missing_parts_stay_empty()
    {
        Assert.Null(AiperfFeed.Parse("{\"status\":\"ok\"}", null, 0, 9300));
        Assert.Null(AiperfFeed.Parse("not json", null, 0, 9300));
        var bare = AiperfFeed.Parse("{\"aiperf_version\":\"0.16.0\",\"model\":[\"a/b\"],\"metrics\":{}}", "{broken", 1, 9301);
        Assert.NotNull(bare);
        Assert.Equal("a/b", bare.Model);
        Assert.Null(bare.Ttft.Avg);
        Assert.Null(bare.Percent);
        Assert.Equal(0, bare.Completed);
    }

    [Fact]
    public void A_run_matches_a_server_by_model_name()
    {
        var s = new AiperfSnapshot { Model = "Qwen/Qwen3-0.6B" };
        Assert.True(s.Benchmarks("Qwen/Qwen3-0.6B"));
        Assert.True(s.Benchmarks("qwen3-0.6b"));
        Assert.False(s.Benchmarks("Qwen/Qwen3-1.7B"));
        Assert.False(s.Benchmarks(""));
        // Weights from a folder match their id's last part; two organisations' ids never match each other.
        Assert.True(new AiperfSnapshot { Model = "/home/me/models/Qwen3-0.6B" }.Benchmarks("Qwen/Qwen3-0.6B"));
        Assert.False(new AiperfSnapshot { Model = "meta/llama-3.1-8b-instruct" }.Benchmarks("meta-llama/Llama-3.1-8B-Instruct"));
    }

    /// <summary>AIPerf's /api/progress during its warmup: only a warmup phase, 60 % through its 32 requests.</summary>
    static string WarmupProgress() =>
        "{\"phases\":{\"warmup\":{\"phase\":\"warmup\",\"phase_kind\":\"warmup\",\"start_ns\":1000000000,\"last_update_ns\":3000000000," +
        "\"total_expected_requests\":32,\"requests_sent\":24,\"requests_completed\":19,\"request_errors\":0}},\"system_state\":\"profiling\"}";

    [Fact]
    public void A_run_in_its_warmup_isnt_counted_and_the_comparison_starts_with_profiling()
    {
        var warm = AiperfFeed.Parse("{\"aiperf_version\":\"0.15.0\",\"benchmark_id\":\"b1\",\"model\":[\"Qwen/Qwen3-0.6B\"],\"concurrency\":4,\"metrics\":{}}",
            WarmupProgress(), 10, 9300)!;
        Assert.Equal("warmup", warm.Phase);
        Assert.Null(warm.PhaseElapsed);
        Assert.False(warm.Profiling);
        Assert.Null(warm.Percent);                  // the warmup's 60 % isn't the run's
        Assert.Equal(0, warm.Completed);
        var prof = AiperfFeed.Parse(Fixture("metrics.json"), Fixture("progress.json"), 0, 9300)!;
        Assert.Equal("profiling", prof.Phase);
        Assert.Equal(10, prof.PhaseElapsed!.Value, 1);       // 10 s of the 25 s run
        Assert.Null(prof.ProgressAge);                       // the feed times it from changes between polls
        Assert.NotNull(prof.ProgressUpdateNs);

        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnMetrics(Server(10, ttftSum: 0, ttftCount: 0, gen: 0, prompt: 0, done: 0));
        hub.OnAiperf(warm with { BenchmarkId = "b1" });
        Assert.NotNull(hub.Aiperf);
        Assert.Null(hub.CompareAiperf());          // warming up: nothing to compare yet
        // The warmup's 32 requests at 500 ms TTFT reach the server only.
        hub.OnMetrics(Server(14, ttftSum: 32 * 0.5, ttftCount: 32, gen: 32 * 256, prompt: 32 * 200, done: 32));
        hub.OnAiperf(Client(14, 0, 0, 0, 0) with { Phase = "profiling" });
        hub.OnMetrics(Server(34, ttftSum: 32 * 0.5 + 80 * 0.050, ttftCount: 112, gen: 32 * 256 + 8_000, prompt: 32 * 200 + 80 * 200, done: 112));
        hub.OnAiperf(Client(34, 80 * 54, 80, 8_000, 80 * 200) with { Phase = "profiling" });
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(20, cmp.Seconds, 3);
        Assert.Equal(50, cmp.ServerTtftMs!.Value, 3);   // the warmup's 500 ms requests are left out
        Assert.Equal(400, cmp.ServerTokensPerSecond!.Value, 3);
        Assert.Equal(0, cmp.TokensGapPercent!.Value, 3);
        Assert.Equal(80, cmp.ClientRequests);
    }

    [Fact]
    public void The_comparison_starts_where_AIPerfs_profiling_started_so_the_first_wave_counts_on_both_sides()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        // Profiling starts at 10.0 with a wave of 8 sent at once (90 ms to a first token, the server counts them at
        // 10.5). Observe's first poll that shows the phase is at 12, 1.5 s into it, its progress 0.5 s old.
        hub.OnMetrics(Server(9.6, 0, 0, 0, 0, 0));
        hub.OnMetrics(Server(10.6, 8 * 0.090, 8, 0, 0, 0));
        hub.OnMetrics(Server(11.6, 8 * 0.090, 8, 0, 0, 0));
        hub.OnAiperf(Client(12, 0, 0, 0, 0) with { Concurrency = 8, PhaseElapsed = 1.5, ProgressAge = 0.5 });
        Assert.True(hub.CompareAiperf()!.Aligned);
        // The first wave ends at 12.5: AIPerf counts its 8 (91 ms each); the server has the second wave's TTFTs too.
        hub.OnMetrics(Server(12.6, 8 * 0.090 + 8 * 0.050, 16, 0, 0, 8));
        hub.OnAiperf(Client(13, 8 * 91, 8, 1_000, 0) with { Concurrency = 8 });
        // 20 s later: 80 requests, the later ones at 50 ms on the server, 51 ms seen by AIPerf.
        hub.OnMetrics(Server(31.5, 8 * 0.090 + 72 * 0.050, 80, 8_000, 0, 80));
        hub.OnAiperf(Client(32, 8 * 91 + 72 * 51, 80, 8_000, 0) with { Concurrency = 8 });
        var cmp = hub.CompareAiperf()!;
        Assert.True(cmp.Aligned);
        Assert.Equal(21.5, cmp.Seconds, 3);
        // TTFT from the second round on, on both sides: 51 against 50, not the first wave's one-off wait.
        Assert.Equal(1, cmp.TtftGapMs!.Value, 3);
        Assert.Equal(80, cmp.ClientRequests);
        Assert.Equal(10, cmp.Rounds, 3);
    }

    [Fact]
    public void The_servers_side_is_read_at_the_moment_AIPerfs_numbers_describe()
    {
        // As live with Watch live: AIPerf updates its numbers every 5 s, its progress every 2 s, and Observe polls both
        // every second. One request of 1,000 tokens finishes every second. Compared at the latest poll, the server would
        // run up to 5 s ahead of AIPerf's numbers: a gap of up to +25% here, +120% in a real run's first seconds.
        static Histogram Gen(double requests) => new([1000, double.PositiveInfinity], [requests, requests], requests * 1000, requests);
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        double worst = 0;
        for (int t = 0; t <= 24; t++)
        {
            hub.OnMetrics(Server(t, t * 0.05, t, 0, 0, t) with { GenerationLength = Gen(t) });
            int shown = t / 5 * 5;                                   // AIPerf's numbers, from its last update
            hub.OnAiperf(Client(t, shown * 50, shown, shown * 1000, 0) with { PhaseElapsed = t / 2 * 2, ProgressAge = t % 2 });
            // From 10 s on: the estimate of the numbers' moment is half a poll off at most, a few percent of the window.
            if (t >= 10 && hub.CompareAiperf()!.TokensGapPercent is double gap) worst = Math.Max(worst, Math.Abs(gap));
        }
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(19.5, cmp.Seconds, 3);          // the numbers of 20 s, seen at the poll of 20, half a poll after
        Assert.True(worst < 6, $"token gap reached {worst:0.0}%");   // half a poll's tokens, not five seconds'
        Assert.InRange(hub.Aiperf!.DataAge, 4.4, 4.6);
    }

    [Fact]
    public void A_gap_must_hold_over_three_readings_and_a_few_rounds_come_before_any_explanation()
    {
        var ap = new AiperfSnapshot { Concurrency = 8, Phase = "profiling" };
        AiperfComparison Cmp(double rounds, double? held, double? prompt = null) =>
            new(30, 60, 50, 10, 10, 100, held is double h ? 100 * (1 + h / 100) : 100, 200, prompt is double p ? 200 + p : 200)
            { Rounds = rounds, TokensGapHeldPercent = held, ClientRequests = rounds * 8, TtftSettled = true };
        Assert.Equal(AiperfInsight.Waiting, Cmp(1.5, 40, prompt: 20).Insight(ap));   // nothing is named before 2 rounds
        Assert.Equal(AiperfInsight.Share, Cmp(3, 40).Insight(ap));
        Assert.Equal(AiperfInsight.Prompt, Cmp(3, null, prompt: 20).Insight(ap));
        Assert.Equal(AiperfInsight.TtftGap, Cmp(3, 5).Insight(ap));
        Assert.Equal(AiperfInsight.NoNetwork, Cmp(3, 5).Insight(ap with { Simulated = true }));
        // TTFT that still includes the first wave names no cause.
        Assert.Equal(AiperfInsight.None, (Cmp(3, 5) with { TtftSettled = false }).Insight(ap));

        // In the hub: one reading's 50% gap isn't held; three that agree are. The server's readings are taken at the
        // moments AIPerf's numbers describe: half a poll before each poll that saw them change.
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnMetrics(Server(0, 0, 0, 0, 0, 0));
        hub.OnAiperf(Client(0, 0, 0, 0, 0));
        hub.OnMetrics(Server(19.5, 16 * 0.05, 16, 24_000, 0, 16));
        hub.OnAiperf(Client(20, 16 * 50, 16, 16_000, 0));
        Assert.Null(hub.CompareAiperf()!.TokensGapHeldPercent);
        hub.OnMetrics(Server(20.5, 17 * 0.05, 17, 25_500, 0, 17));
        hub.OnAiperf(Client(21, 17 * 50, 17, 17_000, 0));
        hub.OnMetrics(Server(21.5, 18 * 0.05, 18, 27_000, 0, 18));
        hub.OnAiperf(Client(22, 18 * 50, 18, 18_000, 0));
        Assert.Equal(50, hub.CompareAiperf()!.TokensGapHeldPercent!.Value, 1);
        // A poll that shows the same numbers again is the same reading, at the same moment: it pushes nothing out.
        hub.OnMetrics(Server(22.6, 19 * 0.05, 19, 28_500, 0, 19));
        hub.OnAiperf(Client(22.6, 18 * 50, 18, 18_000, 0));
        Assert.Equal(21.5, hub.Aiperf!.DataAt, 3);
        Assert.Equal(50, hub.CompareAiperf()!.TokensGapHeldPercent!.Value, 1);
        // A new reading where the gap has closed: the smallest of the last three is now 0.
        hub.OnMetrics(Server(23.1, 20 * 0.05, 20, 30_000, 0, 20));
        hub.OnAiperf(Client(23.6, 20 * 50, 20, 30_000, 0));
        Assert.Equal(0, hub.CompareAiperf()!.TokensGapHeldPercent!.Value, 1);
    }

    [Fact]
    public void A_start_taken_before_AIPerf_gave_its_phase_timing_is_aligned_once_it_does()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnMetrics(Server(10.0, 0, 0, 0, 0, 0));      // a reading right at the phase start
        hub.OnMetrics(Server(10.6, 8 * 0.090, 8, 0, 0, 0));
        // The first poll in profiling can't be timed yet: the start isn't aligned.
        hub.OnAiperf(Client(11, 0, 0, 0, 0));
        Assert.False(hub.CompareAiperf()!.Aligned);
        // The next one says the phase began 1.4 s before its progress update, which is 0.6 s old: at 10.0.
        hub.OnMetrics(Server(11.6, 8 * 0.090, 8, 0, 0, 0));
        hub.OnAiperf(Client(12, 0, 0, 0, 0) with { PhaseElapsed = 1.4, ProgressAge = 0.6 });
        Assert.True(hub.CompareAiperf()!.Aligned);
        // The token count now covers the first wave on both sides.
        hub.OnMetrics(Server(31.5, 8 * 0.090 + 72 * 0.050, 80, 8_000, 0, 80));
        hub.OnAiperf(Client(32, 8 * 91 + 72 * 51, 80, 8_000, 0));
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(0, cmp.TokensGapPercent!.Value, 3);
        Assert.Equal(21.5, cmp.Seconds, 3);
    }

    [Fact]
    public void Joining_a_run_mid_way_starts_again_once_AIPerfs_numbers_change()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        // AIPerf's numbers of 36 s (40 requests) are first read at 40, with the server's 48 requests then: their moment
        // is unknown, so the start is provisional.
        for (int t = 36; t <= 45; t++) hub.OnMetrics(Server(t, t * 0.05, t + 4, 0, 0, t + 4) with { GenerationTokens = (t + 4) * 1000.0 });
        hub.OnAiperf(Client(40, 40 * 50, 40, 40_000, 0));
        hub.OnAiperf(Client(41, 40 * 50, 40, 40_000, 0));
        // At 42 they change (to the numbers of about 41.5): the start is taken again there.
        hub.OnAiperf(Client(42, 45 * 50, 45, 45_000, 0));
        Assert.Equal(0, hub.CompareAiperf()!.Seconds, 3);
        hub.OnAiperf(Client(45, 48 * 50, 48, 48_000, 0));
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(3, cmp.Seconds, 3);
        Assert.False(cmp.Aligned);
    }

    [Fact]
    public void The_progress_clock_times_an_update_from_the_polls_around_it()
    {
        var clock = new ProgressClock();
        Assert.Null(clock.Age("b1", 1e9, 10));           // first sight: when it was written is unknown
        Assert.Null(clock.Age("b1", 1e9, 11));           // unchanged: still unknown
        Assert.Equal(0.5, clock.Age("b1", 3e9, 12)!.Value, 3);   // changed between 11 and 12
        Assert.Equal(1.5, clock.Age("b1", 3e9, 13)!.Value, 3);   // unchanged since: older by a second
        Assert.Equal(0.5, clock.Age("b1", 5e9, 14)!.Value, 3);
        Assert.Null(clock.Age("b2", 5e9, 15));           // another run starts over
        Assert.Equal(0.25, clock.Age("b2", 7e9, 15.5)!.Value, 3);   // polls half a second apart: half of that
    }

    [Fact]
    public void A_progress_answer_missing_at_the_flip_keeps_the_runs_phase()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnMetrics(Server(0, 0, 0, 0, 0, 0));
        hub.OnAiperf(Client(1, 0, 0, 0, 0) with { Phase = "warmup" });
        // /api/progress didn't answer; AIPerf's metrics still show nothing counted: still warming up.
        hub.OnAiperf(Client(2, 0, 0, 0, 0) with { Phase = "" });
        Assert.Equal("warmup", hub.Aiperf!.Phase);
        Assert.Null(hub.CompareAiperf());
        // An AIPerf that never reports its phase counts as profiling once it has counted a request.
        Assert.False(new AiperfSnapshot().Profiling);
        Assert.True((Client(3, 50, 1, 100, 200) with { Phase = "" }).Profiling);
        // A request-rate run's round is the requests in flight.
        Assert.Equal(12, new AiperfSnapshot { Sent = 40, Completed = 28 }.RoundSize);
    }

    [Fact]
    public void The_server_counts_tokens_when_requests_finish_as_AIPerf_does()
    {
        // A closed loop at concurrency 8, 1,000 tokens each: AIPerf and the server's histogram both count a request's
        // tokens when it ends. Halfway through a wave the running count is 4,000 tokens ahead; the histogram isn't.
        static Histogram Gen(double requests) => new([1000, double.PositiveInfinity], [requests, requests], requests * 1000, requests);
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnMetrics(Server(0, 0, 0, gen: 0, prompt: 0, done: 0) with { GenerationLength = Gen(0) });
        hub.OnAiperf(Client(0, 0, 0, 0, 0));
        hub.OnMetrics(Server(20, 16 * 0.05, 16, gen: 16_000 + 4_000, prompt: 0, done: 16) with { GenerationLength = Gen(16) });
        // The poll half a second later sees AIPerf's numbers of 20 s (they changed since the poll before).
        hub.OnAiperf(Client(20.5, 16 * 50, 16, 16_000, 0));
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(800, cmp.ServerTokensPerSecond!.Value, 3);
        Assert.Equal(0, cmp.TokensGapPercent!.Value, 3);
    }

    [Fact]
    public void The_TTFT_card_stays_quiet_in_the_simulator_and_until_a_few_rounds_have_finished()
    {
        var narrator = new Narrator(NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json")));
        ObservatoryHub Hub(ObservatoryMode mode, double requests)
        {
            var hub = new ObservatoryHub();
            hub.Server = new ServerInfo { Mode = mode, Model = "Qwen/Qwen3-0.6B", Connected = true };
            hub.OnMetrics(Server(0, 0, 0, 0, 0, 0));
            hub.OnAiperf(Client(0, 0, 0, 0, 0) with { Simulated = mode == ObservatoryMode.Simulated });
            // The first round of 4 ends at 5 s: TTFT is compared from there on.
            hub.OnMetrics(Server(5, 4 * 0.050, 4, 400, 800, 4));
            hub.OnAiperf(Client(5, 4 * 55, 4, 400, 800) with { Simulated = mode == ObservatoryMode.Simulated });
            // AIPerf sees 5 ms more TTFT than the server, over 30 s.
            hub.OnMetrics(Server(30, requests * 0.050, requests, requests * 100, requests * 200, requests));
            hub.OnAiperf(Client(30, requests * 55, requests, requests * 100, requests * 200) with { Simulated = mode == ObservatoryMode.Simulated });
            return hub;
        }
        List<string> Fired(ObservatoryHub hub) => narrator.Evaluate(hub).Select(q => q.Id).ToList();
        Assert.Contains("aiperf-ttft", Fired(Hub(ObservatoryMode.Live, 40)));
        narrator = new Narrator(NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json")));
        Assert.DoesNotContain("aiperf-ttft", Fired(Hub(ObservatoryMode.Simulated, 40)));   // no network to blame
        narrator = new Narrator(NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json")));
        Assert.DoesNotContain("aiperf-ttft", Fired(Hub(ObservatoryMode.Live, 6)));        // fewer than 2 rounds of 4
    }

    static MetricsSnapshot Server(double at, double ttftSum, double ttftCount, double gen, double prompt, double done) => new()
    {
        At = at,
        Ttft = new Histogram([0.1, double.PositiveInfinity], [ttftCount, ttftCount], ttftSum, ttftCount),
        Itl = new Histogram([0.1, double.PositiveInfinity], [ttftCount * 10, ttftCount * 10], ttftCount * 10 * 0.010, ttftCount * 10),
        GenerationTokens = gen, PromptTokens = prompt, RequestSuccess = done,
    };

    static AiperfSnapshot Client(double at, double ttftSum, double n, double outSum, double inSum) => new()
    {
        At = at, BenchmarkId = "b1", Port = 9300, Model = "Qwen/Qwen3-0.6B", Concurrency = 4, Phase = "profiling",
        Ttft = new AiperfStat(n > 0 ? ttftSum / n : null, null, ttftSum, n),
        Itl = new AiperfStat(10.4, null, n * 10.4, n),
        OutputTokens = new AiperfStat(null, null, outSum, n),
        InputTokens = new AiperfStat(null, null, inSum, n),
    };

    [Fact]
    public void Both_sides_are_compared_over_the_same_seconds()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        // Before AIPerf: 100 requests the server already served (they must not count).
        hub.OnMetrics(Server(10, ttftSum: 100 * 0.5, ttftCount: 100, gen: 50_000, prompt: 20_000, done: 100));
        hub.OnAiperf(Client(10, ttftSum: 0, n: 0, outSum: 0, inSum: 0));
        // 20 s later: 80 more requests, 50 ms TTFT on the server, 54 ms seen by AIPerf; the server made more tokens.
        hub.OnMetrics(Server(30, ttftSum: 100 * 0.5 + 80 * 0.050, ttftCount: 180, gen: 50_000 + 12_000, prompt: 20_000 + 80 * 222, done: 180));
        // Observe's poll at 30.5 sees AIPerf's numbers change, so they're from about half a poll before: 30 s.
        hub.OnAiperf(Client(30.5, ttftSum: 80 * 54, n: 80, outSum: 8_000, inSum: 80 * 200));

        var cmp = hub.CompareAiperf();
        Assert.NotNull(cmp);
        Assert.Equal(20, cmp.Seconds, 3);
        Assert.Equal(54, cmp.ClientTtftMs!.Value, 3);
        Assert.Equal(50, cmp.ServerTtftMs!.Value, 3);
        Assert.Equal(4, cmp.TtftGapMs!.Value, 3);
        Assert.Equal(10.4, cmp.ClientItlMs!.Value, 3);
        Assert.Equal(10.0, cmp.ServerItlMs!.Value, 3);
        Assert.Equal(400, cmp.ClientTokensPerSecond!.Value, 3);
        Assert.Equal(600, cmp.ServerTokensPerSecond!.Value, 3);
        Assert.Equal(50, cmp.TokensGapPercent!.Value, 3);
        Assert.Equal(200, cmp.ClientPromptTokens!.Value, 3);
        Assert.Equal(222, cmp.ServerPromptTokens!.Value, 3);
        Assert.False(cmp.AgentsShared);
        // One of our agents' requests in the window: the server's means mix it in, and the comparison says so.
        hub.BeginBatch(1);
        long id = hub.CallStarted(0, AgentStep.Plan, 1200, 64);
        hub.Tokens(id, " x");
        Assert.True(hub.CompareAiperf()!.AgentsShared);

        // A run against another model is shown as such, never compared.
        hub.OnAiperf(Client(31, 80 * 54, 80, 8_000, 80 * 200) with { BenchmarkId = "b2", Model = "meta/llama-3.1-8b-instruct" });
        Assert.Null(hub.CompareAiperf());
        hub.OnAiperf(null);
        Assert.Null(hub.Aiperf);
    }

    [Fact]
    public void AIPerf_found_before_the_servers_first_reading_starts_the_server_side_then()
    {
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "Qwen/Qwen3-0.6B", Connected = true };
        hub.OnAiperf(Client(5, 0, 0, 0, 0));
        hub.OnMetrics(Server(6, ttftSum: 500, ttftCount: 1000, gen: 1e6, prompt: 1e5, done: 1000));
        hub.OnMetrics(Server(16, ttftSum: 500 + 10 * 0.040, ttftCount: 1010, gen: 1e6 + 2_000, prompt: 1e5 + 2_000, done: 1010));
        hub.OnAiperf(Client(16, 10 * 45, 10, 2_000, 2_000));
        var cmp = hub.CompareAiperf()!;
        Assert.Equal(40, cmp.ServerTtftMs!.Value, 3);    // not the whole history's 500 ms mean
        Assert.Equal(200, cmp.ServerTokensPerSecond!.Value, 3);
    }

    [Fact]
    public void A_recorded_AIPerf_reading_reads_back_the_same()
    {
        var s = AiperfFeed.Parse(Fixture("metrics.json"), Fixture("progress.json"), 112.5, 9300)! with { ProgressAge = 0.7 };
        var line = SessionJson.WriteEvent(new AiperfEvent(112.5, s), t0: 100);
        var back = Assert.IsType<AiperfEvent>(SessionJson.ReadEvent(line));
        Assert.Equal(12.5, back.T, 6);
        var b = back.Snapshot!;
        Assert.Equal(12.5, b.At, 6);
        Assert.Equal(s.Model, b.Model);
        Assert.Equal(s.BenchmarkId, b.BenchmarkId);
        Assert.Equal(s.Concurrency, b.Concurrency);
        Assert.Equal(s.Percent!.Value, b.Percent!.Value, 2);
        Assert.Equal(s.Sent, b.Sent);
        Assert.Equal(s.Completed, b.Completed);
        Assert.Equal(s.Ttft.Avg!.Value, b.Ttft.Avg!.Value, 3);
        Assert.Equal(s.Ttft.Sum, b.Ttft.Sum, 3);
        Assert.Equal(s.Ttft.Count, b.Ttft.Count);
        Assert.Equal(s.UsagePromptTokens.Avg!.Value, b.UsagePromptTokens.Avg!.Value, 3);
        Assert.Equal(s.OutputTokensPerSecond!.Value, b.OutputTokensPerSecond!.Value, 2);
        Assert.Equal("profiling", b.Phase);
        Assert.Equal(s.PhaseElapsed!.Value, b.PhaseElapsed!.Value, 3);
        Assert.Equal(0.7, b.ProgressAge!.Value, 3);
        // Sessions recorded before "page" called the progress' age "age".
        var old = Assert.IsType<AiperfEvent>(SessionJson.ReadEvent(line.Replace("\"page\"", "\"age\"")));
        Assert.Equal(0.7, old.Snapshot!.ProgressAge!.Value, 3);
        var end = Assert.IsType<AiperfEvent>(SessionJson.ReadEvent(SessionJson.WriteEvent(new AiperfEvent(120, null), 100)));
        Assert.Null(end.Snapshot);
    }

    /// <summary>Just enough HTTP to answer /api/metrics and /api/progress like AIPerf, on a port of the test's choosing.</summary>
    sealed class FakeAiperf : IDisposable
    {
        readonly TcpListener _listener;
        readonly CancellationTokenSource _cts = new();
        public int Port { get; }
        public volatile string Metrics = "";

        public FakeAiperf(int port)
        {
            _listener = new TcpListener(IPAddress.Loopback, port);
            _listener.Start();
            Port = port;
            _ = Task.Run(Serve);
        }

        async Task Serve()
        {
            while (!_cts.IsCancellationRequested)
            {
                TcpClient client;
                try { client = await _listener.AcceptTcpClientAsync(_cts.Token); }
                catch (Exception) { return; }
                _ = Task.Run(async () =>
                {
                    using (client)
                    {
                        var stream = client.GetStream();
                        var buf = new byte[4096];
                        int n = await stream.ReadAsync(buf);
                        var request = Encoding.ASCII.GetString(buf, 0, n);
                        string body = request.StartsWith("GET /api/metrics", StringComparison.Ordinal) ? Metrics
                            : request.StartsWith("GET /api/progress", StringComparison.Ordinal) ? Fixture("progress.json") : "";
                        string status = body.Length > 0 ? "200 OK" : "404 Not Found";
                        var bytes = Encoding.UTF8.GetBytes(body);
                        var head = Encoding.ASCII.GetBytes($"HTTP/1.1 {status}\r\nContent-Type: application/json\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n");
                        await stream.WriteAsync(head);
                        await stream.WriteAsync(bytes);
                    }
                });
            }
        }

        public void Dispose() { _cts.Cancel(); _listener.Stop(); }
    }

    static int FreePortBlock(int size)
    {
        // A block of free ports: the feed scans a range, and only one of them answers.
        for (int start = 47_000; start < 60_000; start += size)
        {
            var ls = new List<TcpListener>();
            try
            {
                for (int p = start; p < start + size; p++) { var l = new TcpListener(IPAddress.Loopback, p); l.Start(); ls.Add(l); }
                return start;
            }
            catch (SocketException) { }
            finally { foreach (var l in ls) l.Stop(); }
        }
        throw new InvalidOperationException("no free port block");
    }

    [Fact]
    public async Task The_feed_finds_a_run_in_its_port_range_reads_it_and_lets_go_when_it_ends()
    {
        var ct = TestContext.Current.CancellationToken;
        int first = FreePortBlock(4);
        var hub = new ObservatoryHub();
        using var feed = new AiperfFeed(hub, TimeSpan.FromMilliseconds(50), first, 4);
        var fake = new FakeAiperf(first + 2) { Metrics = Fixture("metrics.json") };
        try
        {
            for (int i = 0; i < 6 && feed.Port is null; i++) await feed.PollOnceAsync(ct);
            Assert.Equal(first + 2, feed.Port);
            await feed.PollOnceAsync(ct);
            Assert.NotNull(hub.Aiperf);
            Assert.Equal("mock-llm", hub.Aiperf.Model);
            Assert.Equal(first + 2, hub.Aiperf.Port);
            Assert.Equal(72, hub.Aiperf.Completed);
        }
        finally { fake.Dispose(); }
        // The run ended: after a few polls with no answer, the hub forgets it.
        for (int i = 0; i < AiperfFeed.MissesToEnd; i++) await feed.PollOnceAsync(ct);
        Assert.Null(feed.Port);
        Assert.Null(hub.Aiperf);
    }

    [Fact]
    public async Task Of_two_runs_the_feed_reads_the_one_that_benchmarks_this_server()
    {
        var ct = TestContext.Current.CancellationToken;
        int first = FreePortBlock(4);
        var hub = new ObservatoryHub();
        hub.Server = new ServerInfo { Mode = ObservatoryMode.Live, Model = "mock-llm", Connected = true };
        using var feed = new AiperfFeed(hub, TimeSpan.FromMilliseconds(50), first, 4);
        var other = new FakeAiperf(first) { Metrics = Fixture("metrics.json").Replace("mock-llm", "meta/llama-3.1-8b-instruct") };
        var ours = new FakeAiperf(first + 3) { Metrics = Fixture("metrics.json") };
        try
        {
            for (int i = 0; i < 6 && feed.Port is null; i++) await feed.PollOnceAsync(ct);
            Assert.Equal(first + 3, feed.Port);
        }
        finally { other.Dispose(); ours.Dispose(); }
    }

    [Fact]
    public async Task The_simulators_other_client_reports_like_AIPerf_and_is_compared_and_narrated()
    {
        var ct = TestContext.Current.CancellationToken;
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            Mode = ObservatoryMode.Simulated, UseNvidiaSmi = false, ContentFolder = NarrationTests.ContentFolder(),
            MetricsInterval = TimeSpan.FromMilliseconds(100), Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
        });
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);   // not Live, even with a vLLM on port 8000
        var narrator = new Narrator(NarrationScript.Load(Path.Combine(NarrationTests.ContentFolder(), "narration.json")));
        var fired = new List<string>();
        c.SetExternalLoad(8);
        var until = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < until && (c.Hub.CompareAiperf() is not { ClientTtftMs: not null, ServerTtftMs: not null } || !fired.Contains("aiperf")))
        {
            fired.AddRange(narrator.Evaluate(c.Hub).Select(q => q.Id));
            await Task.Delay(50, ct);
        }
        var ap = c.Hub.Aiperf;
        Assert.NotNull(ap);
        Assert.True(ap.Simulated);
        Assert.Equal("simulated AIPerf", ap.Name);
        Assert.Equal(8, ap.Concurrency);
        Assert.True(ap.Completed > 0);
        var cmp = c.Hub.CompareAiperf();
        Assert.NotNull(cmp);
        Assert.NotNull(cmp.ClientTtftMs);
        Assert.NotNull(cmp.ServerTtftMs);
        Assert.Contains("aiperf", fired);
        // Off again: the simulated AIPerf leaves.
        c.SetExternalLoad(0);
        until = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < until && c.Hub.Aiperf is not null) await Task.Delay(50, ct);
        Assert.Null(c.Hub.Aiperf);
    }
}
