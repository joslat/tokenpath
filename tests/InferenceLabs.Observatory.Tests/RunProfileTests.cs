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
        Assert.True(p.Calls >= 16, $"{p.Calls} calls");
        Assert.True(p.TtftP50Ms > 0);
        Assert.InRange(p.ItlP50Ms!.Value, 2, 60);
        Assert.True(p.PeakWaiting >= 1, "the sample caught a queue");
        Assert.True(p.PeakTokensPerSecond > 0);
        Assert.True(p.MeanTokensPerSecond > 0);
        Assert.All(p.Ttft, x => Assert.True(x.T >= -0.5 && x.T <= p.Seconds + 0.5));
    }

    [Fact]
    public void Two_runs_compare_in_plain_sentences()
    {
        var one = new RunProfile
        {
            Agents = 1, Seconds = 10, MeanTokensPerSecond = 76,
            Ttft = [(0, 40), (2, 42), (4, 44)], Itl = [(0, 12.8), (2, 12.9), (4, 12.7)], Waiting = [(0, 0)], PrefixHitPercent = 80,
        };
        var sixteen = one with
        {
            Agents = 16, MeanTokensPerSecond = 560,
            Ttft = [(0, 300), (1, 420), (2, 380)], Itl = [(0, 15), (1, 16), (2, 15.5)], Waiting = [(0, 0), (1, 7)], PrefixHitPercent = 82, Preemptions = 3,
        };
        var lines = RunProfile.Compare(one, sixteen, "1 agent", "16 agents");
        Assert.Contains(lines, l => l.StartsWith("Time to first token (p50): 42 ms in 1 agent, 380 ms in 16 agents, 9× higher in 16 agents.", StringComparison.Ordinal) && l.Contains("Up to 7 requests waited in 16 agents"));
        Assert.Contains(lines, l => l.Contains("12.8 ms in 1 agent, 15.5 ms in 16 agents, 1.2× higher in 16 agents") && l.Contains("16 agents carries more sequences in each step"));
        Assert.Contains(lines, l => l.Contains("76 in 1 agent, 560 in 16 agents, 7.4× higher in 16 agents") && l.Contains("Batching: in 16 agents"));

        // The other way round, the same story names the same run.
        var back = RunProfile.Compare(sixteen, one, "16 agents", "1 agent");
        Assert.Contains(back, l => l.Contains("9× lower in 1 agent") && l.Contains("Up to 7 requests waited in 16 agents"));
        Assert.Contains(back, l => l.Contains("1.2× lower in 1 agent") && l.Contains("16 agents carries more sequences in each step"));
        Assert.Contains(back, l => l.Contains("Batching: in 16 agents"));
        Assert.Contains(lines, l => l.StartsWith("Preemptions: 0 in 1 agent, 3 in 16 agents", StringComparison.Ordinal));
        Assert.DoesNotContain(lines, l => l.StartsWith("Prefix-cache", StringComparison.Ordinal));   // 80% and 82%: no story
    }
}
