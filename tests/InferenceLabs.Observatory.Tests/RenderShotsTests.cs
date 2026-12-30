using InferenceLabs.Observatory.Model;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Renders the page headlessly in the four situations a learner must read at a glance, and saves PNGs to look at.</summary>
public class RenderShotsTests
{
    [Fact]
    public async Task Idle()
    {
        using var rig = new ShotRig();
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(1.3);
        Assert.True(File.Exists(rig.Save("1-idle")));
        Assert.Equal(0, rig.Scene.Pool.ActiveCount);
    }

    [Fact]
    public async Task OneAgentMidAnswer()
    {
        using var rig = new ShotRig();
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(0.6);
        _ = rig.Controller.RunAgentsAsync(1);
        bool reached = rig.RunUntil(() => rig.Step(0) == AgentStep.Answer && rig.Status(0) == LaneStatus.Streaming && rig.CallTokens(0) >= 45, 20);
        Assert.True(reached, "agent 1 never streamed its answer");
        Assert.True(rig.Scene.Pool.ActiveCount > 0, "tokens should be in flight");
        rig.Save("2-one-agent-mid-answer");

        // Hover cards: a layer explains itself with its live numbers; a chart explains its metric.
        var L = rig.Scene.Layout!;
        var engine = L.Slabs[3];
        rig.Scene.HoverLayer = 3;
        rig.Scene.HoverPoint = new(engine.Left + 220, engine.Top + 40);
        rig.Save("5-hover-engine");
        rig.Scene.HoverLayer = -1;
        rig.Scene.HoverCard = 4;
        var card = L.Cards[4];
        rig.Scene.HoverPoint = new(card.MidX, card.Top + 30);
        rig.Save("5b-hover-prefix-card");
    }

    [Fact]
    public async Task SixteenAgentsWithAQueue()
    {
        using var rig = new ShotRig();
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(0.6);
        _ = rig.Controller.RunAgentsAsync(16);
        bool queued = rig.RunUntil(() => (rig.Hub.Metrics?.Waiting ?? 0) >= 3 && rig.Scene.Requests.Any(r => r.Phase == Rendering.VisPhase.Running), 20);
        Assert.True(queued, "16 agents should make requests wait");
        rig.Save("3-sixteen-agents-queue");
        bool answering = rig.RunUntil(() => Enumerable.Range(0, 16).Count(i => rig.Step(i) == AgentStep.Answer && rig.Status(i) == LaneStatus.Streaming) >= 6, 30);
        Assert.True(answering);
        rig.Save("3b-sixteen-agents-answers");
    }

    [Fact]
    public async Task ExternalLoad()
    {
        using var rig = new ShotRig();
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.Controller.SetExternalLoad(8);
        rig.RunFor(1.5);
        _ = rig.Controller.RunAgentsAsync(4);
        bool seen = rig.RunUntil(() => rig.Hub.External.Active && Enumerable.Range(0, 4).Any(i => rig.Status(i) == LaneStatus.Streaming), 20);
        Assert.True(seen, "external load should be detected from the metrics");
        rig.RunFor(0.4);
        rig.Save("4-external-load");
    }

    [Fact]
    public async Task ReducedMotionStillTellsTheStory()
    {
        using var rig = new ShotRig();
        rig.Scene.ReducedMotion = true;
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(0.6);
        _ = rig.Controller.RunAgentsAsync(16);
        bool queued = rig.RunUntil(() => (rig.Hub.Metrics?.Waiting ?? 0) >= 3, 20);
        Assert.True(queued);
        Assert.Equal(0, rig.Scene.Pool.ActiveCount);            // no particles at all
        rig.Save("9-reduced-motion");
    }

    /// <summary>
    /// Two replicas behind a KV-aware router, sixteen agents: both engines draw their own requests in their own slots,
    /// and the layout holds at the smallest canvas, the usual one and a large one. The PNGs are for a human to look at.
    /// </summary>
    [Theory]
    [InlineData(829, 558)]
    [InlineData(1330, 860)]
    [InlineData(1429, 893)]
    public async Task TwoReplicasBehindTheRouter(int w, int h)
    {
        using var rig = new ShotRig(width: w, height: h);
        rig.Controller.SelectSimulatedReplicas(2, Simulation.SimRouting.KvAware);
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(0.6);
        _ = rig.Controller.RunAgentsAsync(16);
        // Both replicas busy: requests of ours in each one's slots, and the metrics' series for each.
        bool both = rig.RunUntil(() =>
            Enumerable.Range(0, 16).Any(i => rig.Scene.SlotOwner[i] is not null) && Enumerable.Range(16, 16).Any(i => rig.Scene.SlotOwner[i] is not null)
            && rig.Hub.Metrics?.Engines is { Count: 2 }, 20);
        Assert.True(both, "both replicas should run requests");
        var L = rig.Scene.Layout!;
        Assert.Equal(2, L.Replicas);
        LayoutTests.AssertHoldsTogether(L);
        LayoutTests.AssertReplicasHoldTogether(L);
        // Every request in a slot sits on the replica the router sent it to.
        for (int i = 0; i < Rendering.ObservatoryLayout.SlotCount; i++)
            if (rig.Scene.SlotOwner[i] is { Replica: >= 0 } r) Assert.Equal(r.Replica, L.ReplicaOfSlot(i));
        rig.Save($"17-two-replicas-{w}x{h}");
        bool answers = rig.RunUntil(() => rig.Hub.Metrics?.Engines is { } e && e.All(x => x.PrefixHitRate is > 0), 20);
        Assert.True(answers, "both replicas should report prefix hits");
        rig.Save($"17b-two-replicas-hits-{w}x{h}");
    }

    /// <summary>
    /// 829x558 is the canvas a 1100x720 window (the app's minimum) leaves the page; 1429x893 a 1700x1020 window.
    /// The rectangles must hold together (see <see cref="LayoutTests"/>); the PNGs are for a human to look at.
    /// </summary>
    [Theory]
    [InlineData(829, 558)]
    [InlineData(1429, 893)]
    public async Task OtherSizesKeepTheirLayout(int w, int h)
    {
        using var rig = new ShotRig(width: w, height: h);
        await rig.Controller.ConnectAsync(mode: ObservatoryMode.Simulated, ct: TestContext.Current.CancellationToken);
        rig.RunFor(0.6);
        _ = rig.Controller.RunAgentsAsync(16);
        Assert.True(rig.RunUntil(() => (rig.Hub.Metrics?.Waiting ?? 0) >= 3, 20));
        rig.Save($"10-size-{w}x{h}");
        var L = rig.Scene.Layout!;
        Assert.Equal(16, L.Lanes);
        LayoutTests.AssertHoldsTogether(L);
    }
}
