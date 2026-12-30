using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Replay;
using Xunit;

namespace InferenceLabs.Observatory.Tests;

/// <summary>A run's profile from its session file, and the comparison of two runs.</summary>
public class RunProfileTests
{
    static string Sample => Path.Combine(NarrationTests.ContentFolder(), "sample-session.jsonl");

    [Fact]
    public void The_sample_run_of_sixteen_agents_has_its_calls_queue_and_rates()
    {
        var p = RunProfile.From(ObserveSession.Load(Sample));
        Assert.Equal(16, p.Agents);
        Assert.Equal(1, p.Batches);
        Assert.Equal("RTX 3070", p.Card);
        Assert.True(p.Calls.Count >= 16, $"{p.Calls.Count} calls");
        Assert.InRange(p.ItlP50Ms!.Value, 2, 60);
        Assert.True(p.PeakWaiting >= 1, "the sample caught a queue");
        Assert.True(p.PeakTokensPerSecond > 0);
        Assert.True(p.MeanTokensPerSecond > 0);
        Assert.All(p.Calls, x => Assert.True(x.T >= -0.5 && x.T <= p.Seconds + 0.5));
        // Plan calls (the long prompt, queued behind 15 others) and answer calls (the prompt cached) are two groups:
        // each kind gets its own median, not one that falls in the gap between them.
        Assert.True(p.TtftP50Ms(AgentStep.Plan) > 3 * p.TtftP50Ms(AgentStep.Answer),
            $"plan {p.TtftP50Ms(AgentStep.Plan):0} ms, answer {p.TtftP50Ms(AgentStep.Answer):0} ms");
    }

    static RunProfile Run(int agents, string card, double plan, double answer, double itl, double tps, double waiting = 0) => new()
    {
        Agents = agents, Batches = 1, Card = card, Seconds = 10, MeanTokensPerSecond = tps,
        Calls = [(0, plan, AgentStep.Plan), (0.5, plan * 1.02, AgentStep.Plan), (2, answer, AgentStep.Answer), (2.5, answer * 0.98, AgentStep.Answer)],
        Itl = [(0, itl), (2, itl)], Waiting = [(0, 0), (1, waiting)],
    };

    [Fact]
    public void Two_runs_compare_in_plain_sentences_either_way_round()
    {
        var one = Run(1, "RTX 3070", plan: 40, answer: 30, itl: 12.8, tps: 76) with { PrefixHitPercent = 80 };
        var sixteen = Run(16, "RTX 3070", plan: 380, answer: 60, itl: 15.5, tps: 560, waiting: 7) with { PrefixHitPercent = 82, Preemptions = 3 };
        var lines = RunProfile.Compare(one, sixteen, "1 agent", "16 agents");
        Assert.DoesNotContain(lines, l => l.Contains(" ran on "));                     // same card: not mentioned
        Assert.Contains(lines, l => l.StartsWith("Time to first token, plan calls (p50): 40 ms in 1 agent, 384 ms in 16 agents, 9.5× higher in 16 agents.", StringComparison.Ordinal)
                                     && l.Contains("Up to 7 requests waited in 16 agents"));
        Assert.Contains(lines, l => l.StartsWith("Time to first token, answer calls (p50): 30 ms in 1 agent, 59 ms in 16 agents, 2× higher in 16 agents.", StringComparison.Ordinal));
        Assert.Contains(lines, l => l.Contains("12.8 ms in 1 agent, 15.5 ms in 16 agents, 21% higher in 16 agents") && l.Contains("16 agents carries more sequences in each step"));
        Assert.Contains(lines, l => l.Contains("76 in 1 agent, 560 in 16 agents, 7.4× higher in 16 agents") && l.Contains("Batching: in 16 agents"));
        Assert.Contains(lines, l => l.StartsWith("Preemptions: 0 in 1 agent, 3 in 16 agents", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("Prefix-cache", StringComparison.Ordinal));   // 80% and 82%: no story

        // The other way round, the same story names the same run.
        var back = RunProfile.Compare(sixteen, one, "16 agents", "1 agent");
        Assert.Contains(back, l => l.Contains("9.5× lower in 1 agent") && l.Contains("Up to 7 requests waited in 16 agents"));
        Assert.Contains(back, l => l.Contains("17% lower in 1 agent") && l.Contains("16 agents carries more sequences in each step"));
        Assert.Contains(back, l => l.Contains("Batching: in 16 agents"));
    }

    [Theory]
    [InlineData(468, 471, "about the same")]
    [InlineData(100, 100, "about the same")]
    [InlineData(100, 123, "23% higher in B")]
    [InlineData(100, 82, "18% lower in B")]
    [InlineData(100, 150, "1.5× higher in B")]
    [InlineData(300, 100, "3× lower in B")]
    public void Changes_read_as_the_same_a_percentage_or_a_ratio(double a, double b, string said) =>
        Assert.Equal(said, RunProfile.Change(a, b, "B"));

    [Fact]
    public void A_run_compared_with_itself_says_about_the_same_everywhere()
    {
        var p = Run(4, "RTX 3070", 200, 50, 6, 300, waiting: 2);
        var lines = RunProfile.Compare(p, p);
        Assert.DoesNotContain(lines, l => l.Contains("×") || l.Contains("% higher") || l.Contains("% lower"));
        Assert.All(lines.Where(l => l.StartsWith("Time", StringComparison.Ordinal) || l.StartsWith("Output", StringComparison.Ordinal)),
            l => Assert.Contains("about the same", l));
    }

    [Fact]
    public void Different_cards_are_named_and_the_faster_card_explains_a_faster_token()
    {
        var small = Run(1, "RTX 3070", 40, 30, 4.4, 150);
        var big = Run(16, "H100 SXM", 90, 20, 2.1, 2400, waiting: 0);
        var lines = RunProfile.Compare(small, big);
        Assert.Contains("A ran on RTX 3070, B on H100 SXM: per-token speed compares the cards as much as the load.", lines);
        Assert.Contains(lines, l => l.StartsWith("Inter-token latency", StringComparison.Ordinal)
                                     && l.Contains("B is faster per token although it carries more sequences: its card (H100 SXM) is faster."));
        Assert.DoesNotContain(lines, l => l.Contains("Same load"));                  // 1 agent against 16 isn't the same load

        var sameLoad = RunProfile.Compare(Run(4, "RTX 3070", 200, 50, 6, 300), Run(4, "H100 SXM", 60, 20, 2.5, 900));
        Assert.Contains(sameLoad, l => l.Contains("Same load, different speed per token: the cards differ."));
    }

    [Theory]
    [InlineData(10.0, 10.3, "barely moved")]                       // 3%: about the same
    [InlineData(10.0, 11.2, "Same load, different speed per token")] // 12%: a real difference, not "barely moved"
    public void Decode_speed_barely_moved_only_within_five_percent(double itlA, double itlB, string expected)
    {
        var lines = RunProfile.Compare(Run(4, "RTX 3070", 200, 50, itlA, 300), Run(4, "RTX 3070", 200, 50, itlB, 300), "A", "B");
        var itl = Assert.Single(lines, l => l.StartsWith("Inter-token latency", StringComparison.Ordinal));
        Assert.Contains(expected, itl);
        if (itlB / itlA > 1.05) Assert.DoesNotContain("barely moved", itl);
    }

    [Fact]
    public void Caching_off_failures_and_several_batches_are_said()
    {
        var on = Run(4, "RTX 3070", 200, 50, 6, 300) with { PrefixHitPercent = 64 };
        var off = Run(4, "RTX 3070", 260, 190, 6, 280) with { PrefixCachingOff = true, Failed = 2, Batches = 3 };
        var lines = RunProfile.Compare(off, on, "off", "on");
        Assert.Contains("Prefix caching was off in off (the server looked nothing up) and found 64% of the prompt tokens in on: off prefilled every prompt in full.", lines);
        Assert.Contains("Failed calls: 2 in off, 0 in on. Calls that failed before their first token are left out of the times above.", lines);
        Assert.Contains("Batches: 3 in off, 1 in on. Times and rates count only while agents ran.", lines);
    }
}
