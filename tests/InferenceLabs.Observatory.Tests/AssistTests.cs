using InferenceLabs.Observatory;
using InferenceLabs.Observatory.Agent;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Narration;
using InferenceLabs.Observatory.Simulation;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Assist mode: slow time for the simulator, and a "Now:" line that explains every moment.</summary>
public class AssistTests
{
    static Dictionary<string, double> V(params (string, double)[] kv) => kv.ToDictionary(p => p.Item1, p => p.Item2);

    [Fact]
    public void The_line_names_the_situation_and_its_reason()
    {
        var a = new AssistNarrator();
        Assert.StartsWith("Idle", a.Describe(V(("running", 0), ("waiting", 0)), 0, 0));
        a.Reset();
        Assert.StartsWith("No reading from the server", a.Describe(V(), 0, 0));    // no number isn't zero
        a.Reset();
        // The server's metrics don't say why: with the cache this full, blocks are the likely reason, and it says so.
        string full = a.Describe(V(("waiting", 3), ("kv", 96), ("running", 8)), 1, 10);
        Assert.Contains("3 requests waiting, the KV cache 96% full: most likely for free blocks", full);
        Assert.Contains("free blocks can hold the prompt tokens it computes in that step", full);
        // The simulator says why the next request waits; a real server doesn't, so the line names both causes.
        a.Reset();
        Assert.Contains("token budget is spent", a.Describe(V(("waiting", 5), ("kv", 40), ("running", 4), ("wait_reason", 1)), 1, 20));
        a.Reset();
        Assert.Contains("doesn't fit in the free blocks", a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("wait_reason", 2)), 1, 22));
        a.Reset();
        Assert.Contains("maximum number of sequences", a.Describe(V(("waiting", 5), ("kv", 30), ("running", 256), ("wait_reason", 3)), 1, 24));
        a.Reset();
        string either = a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("tokps", 300), ("prefill_tokps", 9000)), 1, 25);
        Assert.Contains("either each step's token budget", either);
        Assert.Contains("metrics don't say which", either);
        a.Reset();   // a replay of a simulated session: the recording, not the server, is what doesn't say
        Assert.Contains("This recording didn't keep which", a.Describe(V(("waiting", 5), ("kv", 75), ("running", 4), ("simulated", 1)), 1, 26));
        a.Reset();
        Assert.Contains("just arrived", a.Describe(V(("waiting", 1), ("kv", 30), ("running", 4), ("wait_reason", 5)), 1, 26.5));
        a.Reset();   // a prefill under way, before the counter credits it
        Assert.StartsWith("Prefill: the engine is computing a prompt", a.Describe(V(("running", 4), ("prefill_now", 1), ("tokps", 300)), 1, 27));
        a.Reset();
        // A server's counters give no rate of prompt tokens computed: the line quotes none.
        // A prompt credited during the reading has ended its prefill: no sign of one under way, and no rate.
        string prefill = a.Describe(V(("running", 4), ("prefill_tokps", 12000), ("hit", 75), ("tokps", 300)), 1, 30);
        Assert.StartsWith("Decode: 4 sequences", prefill);
        Assert.DoesNotContain("tokens/s", prefill);
        a.Reset();
        string decode = a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)), 1, 40);
        Assert.Contains("4 sequences share each step", decode);
        Assert.Contains("2.68 ms at 448 GB/s", decode);
        Assert.Contains("1.1 ms of fixed cost", decode);
        a.Reset();
        // A model Observe can't size (NaN floor): what a step reads, with no number made up for it.
        string unsized = a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 9.9), ("floor_ms", double.NaN), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)), 1, 45);
        Assert.Contains("all the weights plus about 1.1 ms of fixed cost", unsized);
        Assert.DoesNotContain("0.00 ms", unsized);
        a.Reset();
        Assert.Contains("3 agents are running a tool", a.Describe(V(("lanes_tool", 3), ("agents", 4)), 1, 50));
        a.Reset();
        Assert.StartsWith("The run is over", a.Describe(V(("agents", 4), ("lanes_done", 4)), 1, 60));
    }

    /// <summary>Two replicas: each steps on its own GPU, and the queue's reason is the longer queue's, never "one step
    /// serves all of them".</summary>
    [Fact]
    public void With_two_replicas_the_line_speaks_of_each_replicas_own_step_and_queue()
    {
        var a = new AssistNarrator();
        (string, double)[] two = [("replicas", 2), ("tokps", 1590), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)];
        string decode = a.Describe(V([.. two, ("running", 7), ("replica_one_running", 4), ("replica_two_running", 3)]), 1, 0);
        Assert.StartsWith("Decode on two replicas, 4 and 3 sequences: each replica's step reads", decode);
        Assert.EndsWith("so a sequence gets a token about every 4.4 ms.", decode);
        Assert.StartsWith("Decode: both sequences on replica 2, the other idle", new AssistNarrator().Describe(V([.. two, ("running", 2), ("replica_one_running", 0), ("replica_two_running", 2)]), 1, 0));
        Assert.DoesNotContain("share each step", decode);
        a.Reset();
        string idle = a.Describe(V([.. two, ("running", 3), ("replica_one_running", 0), ("replica_two_running", 3)]), 1, 0);
        Assert.StartsWith("Decode: all 3 sequences on replica 2, the other idle.", idle);
        a.Reset();
        // A replay may carry no per-replica counts: the total, still per replica's own step.
        Assert.StartsWith("Decode on two replicas, 7 sequences in all:", a.Describe(V([.. two, ("running", 7)]), 1, 0));
        a.Reset();
        string kv = a.Describe(V([.. two, ("running", 8), ("waiting", 5), ("kv", 96), ("wait_reason", 2)]), 1, 0);
        Assert.StartsWith("5 requests waiting on the two replicas. The longer queue's next request waits for room in its replica's KV cache", kv);
        a.Reset();
        // The head of the queue is a preempted request: a state, not the instant of a preemption.
        Assert.StartsWith("2 requests waiting on the two replicas. The longer queue's next request is one vLLM preempted", a.Describe(V([.. two, ("running", 8), ("waiting", 2), ("wait_reason", 4)]), 1, 0));
        a.Reset();
        a.Describe(V([.. two, ("running", 8), ("waiting", 2), ("preemptions", 0)]), 1, 0);
        Assert.StartsWith("Preemption: a replica's KV cache ran out of blocks", a.Describe(V([.. two, ("running", 8), ("waiting", 2), ("preemptions", 1)]), 1.1, 0.2));
        a.Reset();
        // One replica (the default when nothing says otherwise): the one-engine line.
        Assert.Contains("4 sequences share each step", a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 4.4)), 1, 0));
    }

    [Fact]
    public void A_preemption_is_explained_for_a_few_seconds_then_the_line_moves_on()
    {
        var a = new AssistNarrator();
        a.Describe(V(("preemptions", 0), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 10, wall: 0);
        string pre = a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 10.1, wall: 0.5);   // at once
        Assert.StartsWith("Preemption", pre);
        Assert.Contains("2 requests waiting, KV cache 100% full", pre);
        // Past its instant, and the cache freed: the line holds as it was, to be read, with that moment's numbers.
        Assert.Equal(pre, a.Describe(V(("preemptions", 1), ("running", 3), ("waiting", 0), ("kv", 12)), hubNow: 11, wall: 0.5 + AssistNarrator.HoldSeconds - 0.1));
        Assert.Contains("most likely for free blocks", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), hubNow: 12, wall: 0.5 + AssistNarrator.HoldSeconds + 0.1));
    }

    [Fact]
    public void The_line_holds_its_numbers_for_a_moment_unless_the_situation_changes()
    {
        var a = new AssistNarrator();
        string first = a.Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 4.4), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1, 0);
        Assert.Equal(first, a.Describe(V(("running", 5), ("tokps", 900), ("itl_ms", 4.9), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1.1, 1));
        string second = a.Describe(V(("running", 5), ("tokps", 900), ("itl_ms", 4.9), ("floor_ms", 2.68), ("bandwidth_gbs", 448)), 1.2, AssistNarrator.HoldSeconds + 0.1);
        Assert.NotEqual(first, second);
        // Another situation waits until the line has been up long enough to read, so nothing flickers past.
        Assert.Equal(second, a.Describe(V(("running", 5), ("prefill_now", 1)), 1.3, AssistNarrator.HoldSeconds + 0.3));
        Assert.StartsWith("Prefill", a.Describe(V(("running", 5), ("prefill_now", 1)), 1.4, AssistNarrator.HoldSeconds + 0.1 + AssistNarrator.MinSeconds));
        // A line saying nothing is happening gives way at once.
        a.Reset();
        a.Describe(V(("running", 0), ("waiting", 0)), 2, 10);
        Assert.StartsWith("Prefill", a.Describe(V(("running", 1), ("prefill_now", 1)), 2.1, 10.1));
    }

    [Fact]
    public void The_pace_is_a_decode_step_s_and_a_number_that_moves_a_lot_shows_before_the_hold_ends()
    {
        var a = new AssistNarrator();
        (string, double)[] model = [("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)];
        // Simulated: the engine's last step (decode only, or the line would be Prefill's), not a window that held prefill.
        string sim = a.Describe(V([.. model, ("running", 16), ("itl_ms", 92.1), ("step_ms", 13.1), ("prefill_now", 0), ("prefill_tokps", 9000), ("tokps", 900)]), 1, 0);
        Assert.Contains("every one of them gets a token per step, and the last step took 13.1 ms", sim);
        Assert.DoesNotContain("92.1", sim);
        a.Reset();
        // A real server: the last reading's mean. If its steps also computed prompts, it says so rather than blame KV reads.
        string mixed = a.Describe(V([.. model, ("running", 16), ("itl_ms", 92.1), ("prefill_tokps", 900), ("tokps", 174)]), 1, 0);
        Assert.Contains("A prompt's prefill also ended during the last reading", mixed);
        Assert.Contains("a token came every 92.1 ms over that reading", mixed);
        Assert.DoesNotContain("tokens/s", mixed);
        Assert.DoesNotContain("gets a token every", mixed);
        a.Reset();
        Assert.Contains("gets a token every 4.4 ms", a.Describe(V([.. model, ("running", 16), ("itl_ms", 4.4), ("prefill_tokps", 0), ("tokps", 3600)]), 1, 0));
        a.Reset();
        // No pace read yet: no "0.0 ms".
        string none = a.Describe(V([.. model, ("running", 4), ("tokps", 900), ("prefill_pending", 0)]), 1, 0);
        Assert.DoesNotContain("0.0 ms", none);
        Assert.EndsWith("KV cache.", none);
        a.Reset();
        string slow = a.Describe(V([.. model, ("running", 16), ("step_ms", 26.9), ("prefill_now", 0)]), 1, 0);
        Assert.Equal(slow, a.Describe(V([.. model, ("running", 16), ("step_ms", 13.1), ("prefill_now", 0)]), 1.05, 0.5));     // up too briefly
        Assert.Contains("the last step took 13.1 ms", a.Describe(V([.. model, ("running", 16), ("step_ms", 13.1), ("prefill_now", 0)]), 1.1, AssistNarrator.MinSeconds + 0.1));
    }

    [Fact]
    public void A_prompt_still_in_prefill_is_prefill_not_decode_and_no_rate_is_made_up()
    {
        var a = new AssistNarrator();
        // A server: 12,000 prompt tokens admitted (queried in the prefix cache), not yet credited by the prompt counter.
        string alone = a.Describe(V(("running", 1), ("tokps", 4), ("itl_ms", 7.6), ("prefill_pending", 12000)), 1, 0);
        Assert.StartsWith("Prefill: 12,000 prompt tokens the server admitted haven't finished prefill.", alone);
        Assert.Contains("Requests already decoding share those steps", alone);
        a.Reset();
        Assert.StartsWith("Prefill: 12,000 prompt tokens", a.Describe(V(("running", 5), ("tokps", 24), ("prefill_pending", 12000), ("prefill_tokps", 16000), ("hit", 99)), 1, 0));
        a.Reset();
        // Nothing decoded over the reading, though requests run: their steps are prefill.
        string still = a.Describe(V(("running", 1), ("tokps", 0)), 1, 0);
        Assert.StartsWith("Prefill: the engine is computing a prompt", still);
        Assert.DoesNotContain("share those steps", still);
        a.Reset();
        // A first reading, with nothing to compare: neither is claimed.
        Assert.StartsWith("1 request running on the server. Its next reading will show whether it is prefilling or decoding.", a.Describe(V(("running", 1), ("itl_ms", 7.6)), 1, 0));
        a.Reset();
        // The simulator knows its last step's prompt tokens.
        Assert.StartsWith("Prefill: the last step computed 512 prompt tokens", a.Describe(V(("running", 2), ("prefill_now", 1), ("prefill_step_tokens", 512), ("now_running", 2), ("now_waiting", 0)), 1, 0));
    }

    [Fact]
    public void The_hub_counts_prompt_tokens_admitted_whose_prefill_hasn_t_ended()
    {
        // Story 2's readings: a 12,000-token prompt admitted, four agents decoding beside it, then its prefill ends.
        var hub = new ObservatoryHub();
        void Read(double at, double running, double waiting, double prompt, double queries, double kv = 0.3, double pre = 0) =>
            hub.OnMetrics(new MetricsSnapshot { At = at, Running = running, Waiting = waiting, PromptTokens = prompt, PrefixQueries = queries, PrefixHits = 0, KvUsage = kv, Preemptions = pre });
        Read(0.00, 1, 0, 145922, 145922);
        Assert.Equal(0, hub.PrefillPendingTokens);                   // every query credited: nothing pending
        Read(0.35, 1, 0, 145922, 157922);
        Assert.Equal(12000, hub.PrefillPendingTokens);
        Read(0.85, 5, 0, 154170, 166170);
        Assert.Equal(12000, hub.PrefillPendingTokens);               // the agents' prompts came and went beside it
        Read(1.35, 2, 0, 166170, 166170);
        Assert.Equal(0, hub.PrefillPendingTokens);
        // Requests waiting can be queried again at each try: the count can't be told then.
        Read(1.85, 6, 3, 166170, 180000);
        Assert.Null(hub.PrefillPendingTokens);
        // Nor after, while queries exceed credits: some of the excess may be retries, never credited.
        Read(2.35, 4, 0, 176000, 190000);
        Assert.Null(hub.PrefillPendingTokens);
        Read(2.85, 0, 0, 180000, 190000);
        Assert.Equal(0, hub.PrefillPendingTokens);                   // idle: nothing can be in prefill, and a new base
        Read(3.35, 1, 0, 180000, 202000);
        Assert.Equal(12000, hub.PrefillPendingTokens);               // measured from that base: the 10,000 of retries aren't
        // A cache this full can hold a request back between two readings: retries the readings don't show.
        Read(3.85, 3, 0, 180000, 210000, kv: 0.95);
        Assert.Null(hub.PrefillPendingTokens);
        Read(4.35, 3, 0, 190000, 210000);
        Assert.Null(hub.PrefillPendingTokens);
        Read(4.85, 0, 0, 202000, 214000);
        Assert.Equal(0, hub.PrefillPendingTokens);
        // A preemption: its request is queried again when admitted again.
        Read(5.35, 2, 0, 202000, 216000, pre: 1);
        Assert.Null(hub.PrefillPendingTokens);
        Read(5.85, 0, 0, 216000, 216000, pre: 1);
        // 85% full at a reading: a chunk's try can fail before the next.
        Read(6.35, 2, 0, 216000, 228000, kv: 0.86, pre: 1);
        Assert.Null(hub.PrefillPendingTokens);
        Read(6.85, 0, 0, 228000, 228000, pre: 1);
        // One of the agents' requests stopped before its first token: its query is never credited.
        hub.BeginBatch(1, 6.9);
        long id = hub.CallStarted(0, AgentStep.Plan, 12000, 64, 6.9);
        Read(7.35, 2, 0, 228000, 240000, pre: 1);
        Assert.Equal(12000, hub.PrefillPendingTokens);
        hub.CallFailed(id, "stopped", cancelled: true, 7.4);
        Read(7.85, 1, 0, 228000, 240000, pre: 1);
        Assert.Null(hub.PrefillPendingTokens);                       // not "12,000 still in prefill" while AIPerf decodes
        Read(8.35, 1, 0, 230000, 242000, pre: 1);
        Assert.Null(hub.PrefillPendingTokens);
        Read(8.85, 0, 0, 230000, 242000, pre: 1);
        Assert.Equal(0, hub.PrefillPendingTokens);
        // No prefix cache: nothing is queried, so a 12,000-token prefill can't be counted, not even as 0.
        var off = new ObservatoryHub();
        off.OnMetrics(new MetricsSnapshot { At = 0, Running = 0, Waiting = 0, PromptTokens = 5000, PrefixQueries = 0, PrefixHits = 0, KvUsage = 0 });
        Assert.Null(off.PrefillPendingTokens);
        off.OnMetrics(new MetricsSnapshot { At = 0.5, Running = 1, Waiting = 0, PromptTokens = 5000, PrefixQueries = 0, PrefixHits = 0, KvUsage = 0.3 });
        Assert.Null(off.PrefillPendingTokens);
    }

    [Fact]
    public void A_prompt_credited_while_tokens_decoded_is_decode_with_the_mixed_note_not_a_prefill()
    {
        var a = new AssistNarrator();
        // The sample's reading at 1.43 s: the queue drained, its prompts credited, nothing pending. The batch grew during
        // the reading (about 12 decoded on average, 16 now): the mixed note says the pace as the reading's.
        string line = a.Describe(V(("running", 16), ("tokps", 348), ("itl_ms", 35.1), ("prefill_tokps", 41000), ("hit", 60), ("prefill_pending", 0)), 1, 0);
        Assert.StartsWith("Decode: 16 sequences share each step", line);
        Assert.Contains("A prompt's prefill also ended during the last reading", line);
        Assert.Contains("a token came every 35.1 ms over that reading", line);
        Assert.DoesNotContain("on average", line);
        a.Reset();
        // Unknown (a queue before it) and tokens decoded: still decode.
        Assert.StartsWith("Decode: 16 sequences", a.Describe(V(("running", 16), ("tokps", 900), ("itl_ms", 12.4), ("prefill_tokps", 25000), ("hit", 0)), 1, 0));
    }

    [Fact]
    public void With_the_server_s_prefill_count_unknown_the_decode_line_says_a_prompt_may_share_its_steps()
    {
        const string note = "The server's counters can't show a prompt in prefill just now, so one may share these steps.";
        Assert.Contains(note, new AssistNarrator().Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 6)), 1, 0));
        Assert.Contains(note, new AssistNarrator().Describe(V(("running", 1), ("tokps", 120), ("itl_ms", 7.6)), 1, 0));
        Assert.DoesNotContain(note, new AssistNarrator().Describe(V(("running", 4), ("tokps", 900), ("itl_ms", 6), ("prefill_pending", 0)), 1, 0));
        // The simulator always knows.
        Assert.DoesNotContain(note, new AssistNarrator().Describe(V(("running", 4), ("now_running", 4), ("now_waiting", 0), ("prefill_now", 0), ("step_ms", 6), ("tokps", 900)), 1, 0));
    }

    [Fact]
    public void A_preemption_while_the_line_after_the_last_has_its_second_shows_once_that_second_is_up()
    {
        (string, double)[] Q(double pre, double waiting = 6) => [("preemptions", pre), ("running", 6), ("waiting", waiting), ("kv", 97)];
        AssistNarrator After()
        {
            var n = new AssistNarrator();
            n.Describe(V(Q(0)), 1.0, 1.0);
            Assert.StartsWith("Preemption", n.Describe(V(Q(1)), 1.1, 1.1));
            Assert.StartsWith("6 requests waiting", n.Describe(V(Q(1)), 3.7, 3.7));       // its hold over: the line after
            return n;
        }
        // A preemption 0.1 s into the line after: held behind it, and shown once that line has had its second.
        var a = After();
        Assert.StartsWith("6 requests waiting", a.Describe(V(Q(2)), 3.8, 3.8));
        Assert.StartsWith("6 requests waiting", a.Describe(V(Q(2)), 4.6, 4.6));
        Assert.StartsWith("Preemption", a.Describe(V(Q(2)), 4.75, 4.75));
        // The line after refreshed with new numbers: its second still counts from its first showing.
        var b = After();
        Assert.StartsWith("12 requests waiting", b.Describe(V(Q(1, 12)), 4.8, 4.8));
        Assert.StartsWith("Preemption", b.Describe(V(Q(2, 12)), 4.9, 4.9));
    }

    [Fact]
    public void A_pace_set_by_a_bigger_batch_is_said_as_the_last_reading_s()
    {
        (string, double)[] model = [("floor_ms", 2.68), ("bandwidth_gbs", 448), ("fixed_ms", 1.05)];
        // The sample at 1.93 s: 16 ran most of the reading and 2 at its end. 843 tok/s at 16.3 ms is about 14 on average.
        string drained = new AssistNarrator().Describe(V([.. model, ("running", 2), ("tokps", 843), ("itl_ms", 16.3)]), 1, 0);
        Assert.StartsWith("Decode: 2 sequences share each step. A step reads", drained);
        Assert.Contains("Over the last reading about 14 sequences were decoding on average, more than now, and a token came every 16.3 ms: that reading's pace, not this batch's.", drained);
        Assert.DoesNotContain("every one of them gets a token", drained);
        // The same batch all through (2 at 5.8 ms is about 345 tok/s): its own pace.
        string same = new AssistNarrator().Describe(V([.. model, ("running", 2), ("tokps", 345), ("itl_ms", 5.8)]), 1, 0);
        Assert.Contains("so every one of them gets a token every 5.8 ms.", same);
        Assert.DoesNotContain("on average", same);
        // Idle for half the reading, between two rounds of 2 (about 1 on average): idle time doesn't change the pace.
        string idle = new AssistNarrator().Describe(V([.. model, ("running", 2), ("tokps", 172), ("itl_ms", 5.8)]), 1, 0);
        Assert.Contains("so every one of them gets a token every 5.8 ms.", idle);
        Assert.DoesNotContain("on average", idle);
        // Alone at the end of a busy reading.
        string alone = new AssistNarrator().Describe(V([.. model, ("running", 1), ("tokps", 600), ("itl_ms", 10.0)]), 1, 0);
        Assert.StartsWith("One sequence decoding", alone);
        Assert.Contains("about 6 sequences were decoding on average, more than now", alone);
        Assert.DoesNotContain("ms per token", alone);
        // Two replicas: 4 run on replica 2 now, about 15 decoded on average over the reading.
        string two = new AssistNarrator().Describe(V([.. model, ("replicas", 2), ("running", 4), ("replica_one_running", 0), ("replica_two_running", 4), ("tokps", 1700), ("itl_ms", 8.8)]), 1, 0);
        Assert.StartsWith("Decode: all 4 sequences on replica 2, the other idle", two);
        Assert.Contains("about 15 sequences were decoding on average", two);
        // Simulated: the step is this moment's, never a window's; with two replicas, the slower one's.
        string sim = new AssistNarrator().Describe(V([.. model, ("replicas", 2), ("running", 6), ("replica_one_running", 3), ("replica_two_running", 3), ("tokps", 100), ("itl_ms", 30), ("step_ms", 9.5), ("prefill_now", 0)]), 1, 0);
        Assert.Contains("gets a token per step of its replica; the slower replica's last step took 9.5 ms", sim);
        Assert.DoesNotContain("on average", sim);
    }

    [Fact]
    public void Two_replicas_prefill_and_several_preemptions_are_counted_as_they_are()
    {
        // Simulated, two replicas: the prompt tokens are both replicas' last steps, never one step's.
        string two = new AssistNarrator().Describe(V(("replicas", 2), ("running", 4), ("replica_one_running", 2), ("replica_two_running", 2), ("prefill_now", 2), ("prefill_step_tokens", 3955), ("step_ms", 40)), 1, 0);
        Assert.StartsWith("Prefill: the two replicas' last steps computed 3,955 prompt tokens between them", two);
        Assert.StartsWith("Prefill: the last step computed 1,900 prompt tokens", new AssistNarrator().Describe(V(("running", 2), ("prefill_now", 1), ("prefill_step_tokens", 1900), ("step_ms", 40)), 1, 0));
        // A reading that counted two preemptions says two.
        (string, double)[] Q(double pre, double running, double waiting) => [("preemptions", pre), ("running", running), ("waiting", waiting), ("kv", 97)];
        var a = new AssistNarrator();
        a.Describe(V(Q(3, 6, 4)), 1.0, 1.0);
        string both = a.Describe(V(Q(5, 6, 4)), 1.5, 1.5);
        Assert.Contains("vLLM paused 2 running requests, freed their cache and recomputes them when there's room", both);
        // One counted while another still waited to be shown is told with it, not dropped.
        var b = new AssistNarrator();
        b.Describe(V(Q(0, 6, 4)), 1.0, 1.0);
        b.Describe(V(Q(1, 6, 4)), 1.1, 1.1);
        b.Describe(V(Q(1, 6, 4)), 3.7, 3.7);                   // the line after
        b.Describe(V(Q(2, 6, 4)), 3.8, 3.8);                   // due behind it
        b.Describe(V(Q(3, 0, 0)), 4.2, 4.2);                   // another, at a reading with nothing left
        string late = b.Describe(V(Q(3, 0, 0)), 4.75, 4.75);
        Assert.Contains("paused 2 running requests", late);
        Assert.Contains("Nothing running or waiting by then: they have finished since", late);
        // One preemption says one.
        var c = new AssistNarrator();
        c.Describe(V(Q(0, 6, 4)), 1.0, 1.0);
        Assert.Contains("paused a running request, freed its cache and recomputes it", c.Describe(V(Q(1, 6, 4)), 1.5, 1.5));
    }

    [Theory]
    [InlineData(1.0)]      // 1×
    [InlineData(0.25)]     // Assist's slow time: the hub moves a quarter as fast as the wall
    [InlineData(0.2)]      // the hold and the line after it inside 0.75 hub s, round 50's window for "now"
    [InlineData(0.1)]
    [InlineData(0.0)]      // the clock paused, as a narration card that pauses does
    public void One_preemption_shows_once_at_any_speed(double hubPerWall)
    {
        var a = new AssistNarrator();
        int shown = 0;
        string? last = null;
        for (int i = 0; i <= 200; i++)     // 20 wall seconds, ticks every 0.1 s
        {
            double wall = i / 10.0, hub = 1 + wall * hubPerWall;
            // One preemption, counted at the reading after the first tick; the queue stays.
            string line = a.Describe(V(("preemptions", i == 0 ? 0 : 1), ("running", 6), ("waiting", 9), ("kv", 97)), hub, wall);
            if (line.StartsWith("Preemption", StringComparison.Ordinal) && last?.StartsWith("Preemption", StringComparison.Ordinal) != true) shown++;
            last = line;
        }
        Assert.Equal(1, shown);
        Assert.StartsWith("9 requests waiting", last);
    }

    [Fact]
    public void A_preemption_shown_late_tells_its_own_reading_s_numbers()
    {
        (string, double)[] Q(double pre, double running, double waiting, double kv) => [("preemptions", pre), ("running", running), ("waiting", waiting), ("kv", kv)];
        var a = new AssistNarrator();
        a.Describe(V(Q(0, 6, 6, 97)), 1.0, 1.0);
        Assert.StartsWith("Preemption", a.Describe(V(Q(1, 6, 6, 97)), 1.1, 1.1));
        Assert.StartsWith("6 requests waiting", a.Describe(V(Q(1, 6, 6, 97)), 3.7, 3.7));      // the line after
        // Counted at a reading with 5 running and none waiting; shown a second later, when the run has ended.
        a.Describe(V(Q(2, 5, 0, 60)), 3.8, 3.8);
        string late = a.Describe(V(Q(2, 0, 0, 0)), 4.75, 4.75);
        Assert.StartsWith("Preemption", late);
        Assert.Contains("Nothing waiting by then: it is already running again, KV cache 60% full at that reading", late);
        // Counted at a reading with nothing running or waiting: the request finished since.
        var b = new AssistNarrator();
        b.Describe(V(Q(0, 2, 0, 20)), 1.0, 1.0);
        Assert.Contains("Nothing running or waiting by then: it has finished since", b.Describe(V(Q(1, 0, 0, 0)), 1.5, 1.5));
    }

    [Fact]
    public void Preemptions_coming_faster_than_the_hold_still_let_the_queue_s_line_show()
    {
        var a = new AssistNarrator();
        a.Describe(V(("preemptions", 0), ("running", 6), ("waiting", 9), ("kv", 97)), 0, 0);
        bool preempted = false, queueAfter = false;
        for (int i = 1; i <= 60; i++)
        {
            double t = i / 10.0;  // a preemption every 0.5 s, ticks every 0.1 s, for 6 s
            string line = a.Describe(V(("preemptions", i / 5), ("running", 6), ("waiting", 9), ("kv", 97)), t, t);
            if (line.StartsWith("Preemption", StringComparison.Ordinal)) preempted = true;
            else if (preempted && line.StartsWith("9 requests waiting", StringComparison.Ordinal)) queueAfter = true;
        }
        Assert.True(preempted && queueAfter);
    }

    [Fact]
    public void The_decode_line_follows_the_number_of_sequences_once_it_has_had_its_second()
    {
        var a = new AssistNarrator();
        Assert.StartsWith("Decode: 2 sequences", a.Describe(V(("running", 2), ("tokps", 300), ("itl_ms", 6.6)), 1, 0));
        Assert.StartsWith("Decode: 2 sequences", a.Describe(V(("running", 16), ("tokps", 1900), ("itl_ms", 6.9)), 1.5, 0.5));
        Assert.StartsWith("Decode: 16 sequences", a.Describe(V(("running", 16), ("tokps", 1900), ("itl_ms", 6.9)), 2.1, 1.1));
    }

    [Fact]
    public void A_preemption_s_line_holds_from_its_first_and_the_line_after_it_gets_its_second()
    {
        var a = new AssistNarrator();
        (string, double)[] Q(double pre, double waiting) => [("preemptions", pre), ("running", 6), ("waiting", waiting), ("kv", 97)];
        a.Describe(V(Q(0, 11)), 1.0, 0);
        Assert.StartsWith("Preemption", a.Describe(V(Q(1, 11)), 1.1, 0.1));
        Assert.StartsWith("Preemption", a.Describe(V(Q(2, 11)), 2.3, 1.3));     // refreshed: a new one
        Assert.StartsWith("Preemption", a.Describe(V(Q(3, 11)), 3.4, 2.4));     // refreshed again, late in its hold
        // Past the hold, but refreshed 0.3 s ago: that preemption's line gets its second too.
        Assert.StartsWith("Preemption", a.Describe(V(Q(3, 11)), 3.7, 2.7));
        // The hold counts from the first: a preemption every second doesn't keep the queue's reason off the line.
        Assert.StartsWith("11 requests waiting", a.Describe(V(Q(3, 11)), 4.5, 3.5));
        Assert.StartsWith("11 requests waiting", a.Describe(V(Q(4, 11)), 4.6, 3.6));   // its second first
        Assert.StartsWith("Preemption", a.Describe(V(Q(4, 11)), 5.6, 4.6));
        // The longest wait: counted just after a refresh late in the hold, it waits for that line's second and then the
        // next line's, about 1.9 s, and still shows.
        var w = new AssistNarrator();
        w.Describe(V(Q(0, 11)), 1.0, 0);
        w.Describe(V(Q(1, 11)), 1.1, 0.1);
        Assert.StartsWith("Preemption", w.Describe(V(Q(2, 11)), 3.4, 2.4));     // refreshed late in the hold
        Assert.StartsWith("Preemption", w.Describe(V(Q(3, 7)), 3.5, 2.5));      // a new one, due
        Assert.StartsWith("11 requests waiting", w.Describe(V(Q(3, 11)), 4.4, 3.4));
        string waited = w.Describe(V(Q(3, 11)), 5.4, 4.4);
        Assert.StartsWith("Preemption", waited);
        Assert.Contains("7 requests waiting", waited);                           // its own reading's numbers
        // A replay that jumps ahead: a preemption due behind the line after, by then 2.5 recorded seconds old, is dropped.
        var j = new AssistNarrator();
        j.Describe(V(Q(0, 11)), 1.0, 0);
        j.Describe(V(Q(1, 11)), 1.1, 0.1);
        Assert.StartsWith("11 requests waiting", j.Describe(V(Q(1, 11)), 3.7, 2.7));
        Assert.StartsWith("11 requests waiting", j.Describe(V(Q(2, 11)), 3.8, 2.8));
        Assert.StartsWith("11 requests waiting", j.Describe(V(Q(2, 11)), 6.4, 2.9));
        a.Reset();
        // Nothing waiting at the reading that counted it: the preempted request already runs again.
        a.Describe(V(Q(0, 0)), 1.0, 0);
        string none = a.Describe(V(Q(1, 0)), 1.1, 0.1);
        Assert.Contains("Nothing waiting by then: it is already running again", none);
        Assert.Contains("KV cache 97% full at that reading", none);       // the cache it ran out of may be freed by then
        Assert.DoesNotContain("0 requests", none);
    }

    [Fact]
    public void In_Simulated_a_preemption_counts_at_the_moment_its_reason_does()
    {
        var a = new AssistNarrator();
        a.Describe(V(("preemptions", 0), ("now_preemptions", 0), ("running", 6), ("now_running", 6), ("now_waiting", 3), ("now_kv", 99), ("wait_reason", 2)), 1.0, 0);
        // The poll hasn't seen it yet; the engine has, and its waiting request's reason already says so.
        Assert.StartsWith("Preemption", a.Describe(V(("preemptions", 0), ("now_preemptions", 1), ("running", 6), ("now_running", 6), ("now_waiting", 3), ("now_kv", 99), ("wait_reason", 4)), 1.1, 0.1));
    }

    [Fact]
    public void Moments_that_pass_give_way_at_once_and_a_fast_clock_moves_on_sooner()
    {
        var a = new AssistNarrator();
        Assert.StartsWith("2 requests sent by the agents, on their way into the engine's queue", a.Describe(V(("running", 0), ("waiting", 0), ("now_running", 0), ("now_waiting", 0), ("inflight", 2)), 1, 0));
        Assert.StartsWith("Prefill", a.Describe(V(("running", 0), ("now_running", 2), ("now_waiting", 0), ("prefill_now", 1)), 1.01, 0.05));
        a.Reset();
        (string, double)[] decode = [("running", 4), ("tokps", 900), ("itl_ms", 4.4)];
        string held = a.Describe(V(decode), hubNow: 0, wall: 0);
        Assert.Equal(held, a.Describe(V(("running", 4), ("prefill_now", 1)), hubNow: 0.5, wall: 0.5));      // 1×: held
        Assert.StartsWith("Prefill", a.Describe(V(("running", 4), ("prefill_now", 1)), hubNow: 1.2, wall: 0.6));   // 2×: a second passed for it
    }

    [Fact]
    public void A_new_preemption_refreshes_the_held_line_and_the_run_s_end_replaces_it()
    {
        var a = new AssistNarrator();
        a.Describe(V(("preemptions", 0), ("running", 4), ("waiting", 2), ("kv", 100)), 10, 0);
        Assert.Contains("2 requests waiting", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 2), ("kv", 100)), 10.1, 0.1));
        Assert.Contains("2 requests waiting", a.Describe(V(("preemptions", 1), ("running", 4), ("waiting", 5), ("kv", 100)), 10.2, 0.5));   // held
        Assert.Contains("5 requests waiting", a.Describe(V(("preemptions", 2), ("running", 4), ("waiting", 5), ("kv", 100)), 10.3, 1.2));  // a new one
        Assert.StartsWith("The run is over", a.Describe(V(("preemptions", 2), ("running", 0), ("waiting", 0), ("agents", 4), ("lanes_done", 4)), 11.4, 2.3));
    }

    [Fact]
    public void The_simulator_s_counts_are_this_moment_s_like_its_reason()
    {
        var a = new AssistNarrator();
        string line = a.Describe(V(("running", 4), ("waiting", 6), ("kv", 66), ("now_running", 4), ("now_waiting", 1), ("now_kv", 97), ("wait_reason", 2)), 1, 0);
        Assert.StartsWith("1 request waiting for room in the KV cache (97% full)", line);
    }

    [Fact]
    public void Requests_sent_but_not_yet_read_on_the_server_are_never_called_idle()
    {
        var a = new AssistNarrator();
        Assert.StartsWith("16 requests sent by the agents, not yet in the server's last reading", a.Describe(V(("running", 0), ("waiting", 0), ("inflight", 16)), 1, 0));
        a.Reset();
        Assert.StartsWith("16 requests in flight, but the server's metrics aren't available right now", a.Describe(V(("inflight", 16)), 1, 0));
        a.Reset();
        string replay = a.Describe(V(("running", 0), ("waiting", 0), ("replaying", 1)), 1, 0);
        Assert.StartsWith("Idle: nothing in flight at this point of the recording", replay);
        Assert.DoesNotContain("Run agents", replay);
    }

    [Fact]
    public async Task Slow_time_slows_the_simulator_and_the_tool_and_Live_runs_in_real_time()
    {
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            UseNvidiaSmi = false, Endpoint = "http://127.0.0.1:1", ContentFolder = NarrationTests.ContentFolder(),
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(200) },
        });
        var ct = TestContext.Current.CancellationToken;
        c.SetSimulatedSpeed(0.1);
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Equal(0.1, c.Hub.Clock.Speed, 6);
        double hub0 = c.Hub.Now;
        var wall = System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(500, ct);
        double hubSeconds = c.Hub.Now - hub0, wallSeconds = wall.Elapsed.TotalSeconds;
        // About a tenth of the wall time passed, however late the delay ended under load.
        Assert.InRange(hubSeconds / wallSeconds, 0.05, 0.2);
        c.SetSimulatedSpeed(1);
        Assert.Equal(1, c.Hub.Clock.Speed, 6);
        c.SetSimulatedSpeed(0.25);
        // Live falls back to the simulator here (nothing answers), which keeps the chosen slow time.
        await c.ConnectAsync(ct: ct);
        Assert.Equal(0.25, c.Hub.Clock.Speed, 6);
    }

    [Fact]
    public void A_failed_poll_is_not_taken_for_a_preemption()
    {
        var a = new AssistNarrator();
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 3)), 1.0, 0));
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", double.NaN)), 1.1, 10));
        Assert.DoesNotContain("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 3)), 1.2, 20));   // the same 3
        Assert.StartsWith("Preemption", a.Describe(V(("running", 4), ("kv", 90), ("preemptions", 4)), 1.3, 30));         // a new one
    }

    [Fact]
    public async Task Assist_turns_narration_on_and_fills_the_line_during_a_run()
    {
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            UseNvidiaSmi = false, Mode = ObservatoryMode.Simulated, ContentFolder = NarrationTests.ContentFolder(),
            MetricsInterval = TimeSpan.FromMilliseconds(100),
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
        });
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        Assert.Null(c.AssistText);
        c.Assist = true;
        Assert.True(c.Narrate);
        var seen = new HashSet<string>();
        var run = c.RunAgentsAsync(4);
        while (!run.IsCompleted) { if (c.AssistText is { } t) seen.Add(t.Split(':')[0].Split(' ')[0]); await Task.Delay(20, ct); }
        await Task.Delay(400, ct);
        if (c.AssistText is { } last) seen.Add(last.Split(':')[0].Split(' ')[0]);
        Assert.True(seen.Count >= 2, "lines seen: " + string.Join(" | ", seen));
        c.Assist = false;
        Assert.Null(c.AssistText);
    }

    [Fact]
    public async Task A_replay_starts_Assist_over_rather_than_keep_the_last_mode_s_line()
    {
        using var c = new ObservatoryController(new ObservatoryOptions
        {
            UseNvidiaSmi = false, Mode = ObservatoryMode.Simulated, ContentFolder = NarrationTests.ContentFolder(),
            MetricsInterval = TimeSpan.FromMilliseconds(100),
            Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
        });
        var ct = TestContext.Current.CancellationToken;
        await c.ConnectAsync(mode: ObservatoryMode.Simulated, ct: ct);
        c.Assist = true;
        var run = c.RunAgentsAsync(8);
        // A line that holds: the simulator's run in full swing.
        string? sim = null;
        for (int i = 0; i < 300 && sim is null; i++)
        {
            if (c.AssistText is { } t && (t.StartsWith("Decode", StringComparison.Ordinal) || t.StartsWith("Prefill", StringComparison.Ordinal))) sim = t;
            else await Task.Delay(10, ct);
        }
        Assert.NotNull(sim);
        var sample = c.ListSessions().First(s => Path.GetFileName(s.Path) == "sample-session.jsonl").Path;
        await c.StartReplayAsync(sample, speed: 1, ct);
        await Task.Delay(400, ct);       // well under the second a line holds
        Assert.NotEqual(sim, c.AssistText);
        try { await run; } catch (Exception) { }
    }

    [Fact]
    public void In_Simulated_each_replica_s_running_count_is_this_moment_s()
    {
        var hub = new ObservatoryHub { SimReplicaRunning = [1, 3] };
        hub.OnMetrics(new MetricsSnapshot { At = hub.Now, Running = 5, Waiting = 0 });
        var narrator = new Narrator(NarrationTests.Rules("""
            { "id": "x", "when": "replicas >= 2", "target": "TourKvMeter", "title": "t", "text": "x" }
            """));
        narrator.Evaluate(hub);
        Assert.Equal(1, narrator.Values["replica_one_running"]);
        Assert.Equal(3, narrator.Values["replica_two_running"]);
    }

    [Fact]
    public void A_big_card_running_a_small_model_draws_less_of_its_power_and_desktop_cards_start_from_the_3070s_cache()
    {
        var h100 = SimSpec.ForCard("H100 SXM", 3350, 80, 700, 989);
        Assert.InRange(h100.WeightsShare, 0.24, 0.27);
        Assert.InRange(new SimSpec().WeightsShare, 0.71, 0.73);
        // An imaginary desktop card with 24 GB: the 3070's 20,000 tokens plus 90% of the extra 16 GiB.
        var desk = SimSpec.ForCard("Desk 24", 1008, 24, 450, 165, desktop: true);
        double expected = (new SimSpec().KvReservedBytes + 16.0 * 1024 * 1024 * 1024 * 0.9) / new SimSpec().KvBytesPerToken;
        Assert.InRange(desk.KvCapacityTokens, expected - 16, expected);
        var desk8 = SimSpec.ForCard("Desk 8", 448, 8, 220, 40.6, desktop: true);
        Assert.Equal(new SimSpec().KvCapacityTokens, desk8.KvCapacityTokens);
    }

    [Fact]
    public async Task Power_at_full_load_follows_the_share_of_the_step_that_reads_memory()
    {
        double t = 0;
        double Power(SimSpec s)
        {
            using var b = new SimulatedBackend(s, () => t, startDriver: false);
            t = 0; b.SampleGpu(0);
            var hashes = Enumerable.Range(1, 25).Select(i => (ulong)i * 7919UL).ToArray();
            b.Inspect(e => e.Submit(400, hashes, 4000, _ => " x", new NullSink(), 0));
            t = 1; b.AdvanceTo(1);
            return b.SampleGpu(1).PowerW ?? 0;
        }
        double p3070 = Power(new SimSpec()), pH100 = Power(SimSpec.ForCard("H100 SXM", 3350, 80, 700, 989));
        Assert.InRange(p3070, 150, 200);                           // the curve the 3070 was fitted on
        Assert.InRange(pH100, 150, 330);                           // not the 595 W of 0.85 × 700 W
        await Task.CompletedTask;
    }

    [Fact]
    public async Task The_simulator_says_why_requests_wait_and_Assist_never_guesses_there()
    {
        // KV pressure: the next prompt doesn't fit in the free blocks. One long prompt: it holds the token budget.
        foreach (var (id, expected) in new[] { ("kv-pressure", WaitReason.Blocks), ("long-prompt", WaitReason.Budget) })
        {
            using var c = new ObservatoryController(new ObservatoryOptions
            {
                UseNvidiaSmi = false, ContentFolder = NarrationTests.ContentFolder(), ScenarioLead = TimeSpan.Zero,
                MetricsInterval = TimeSpan.FromMilliseconds(100),
                Agent = new DemoAgentOptions { ToolDelay = TimeSpan.FromMilliseconds(60) },
            });
            var ct = TestContext.Current.CancellationToken;
            c.Assist = true;
            var seen = new HashSet<WaitReason>();
            var lines = new HashSet<string>();
            var run = c.RunScenarioAsync(c.Scenarios.Single(s => s.Id == id), ct);
            var until = DateTime.UtcNow.AddSeconds(60);
            while (!run.IsCompleted && DateTime.UtcNow < until)
            {
                if (c.Simulator is { } sim) seen.Add(sim.Inspect(e => e.HeadWaitReason));
                if (c.AssistText is { } t) lines.Add(t);
                await Task.Delay(5, ct);
            }
            await run;
            Assert.Contains(expected, seen);
            Assert.DoesNotContain(lines, l => l.Contains("don't say which"));   // the simulator knows
            Assert.NotNull(c.Hub.SimWaitReason);
        }
    }

    sealed class NullSink : ISimSink
    {
        public void OnToken(SimRequest request, string text, double at) { }
        public void OnFinished(SimRequest request, string reason, double at) { }
    }
}
