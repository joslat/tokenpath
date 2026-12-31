using InferenceLabs.Observatory.Rendering;
using SkiaSharp;

namespace InferenceLabs.Observatory.Tests;

/// <summary>
/// The layout holds together from the smallest canvas the app gives the page (a 1100x720 window leaves about
/// 829x558) up to a large monitor: nothing overlaps, and the batch picture stays readable.
/// </summary>
public class LayoutTests
{
    const float Eps = 0.5f;

    /// <summary>The rectangle invariants every size must keep (the review's O-1).</summary>
    internal static void AssertHoldsTogether(ObservatoryLayout L)
    {
        string at = $"{L.Width}x{L.Height}, {L.Lanes} lanes, {L.Replicas} replica(s)";
        // Left column, top to bottom: lanes, transcript (may be hidden), waterfall, split.
        float afterLanes = L.TextBox.IsEmpty ? L.Waterfall.Top : L.TextBox.Top;
        Assert.True(L.LanesArea.Bottom <= afterLanes + Eps, $"lanes run into the panel under them ({at})");
        if (!L.TextBox.IsEmpty)
        {
            Assert.True(L.TextBox.Height >= 40, $"transcript too short to read: {L.TextBox.Height} ({at})");
            Assert.True(L.TextBox.Bottom <= L.Waterfall.Top + Eps, $"transcript overlaps the waterfall ({at})");
        }
        Assert.True(L.Waterfall.Bottom <= L.Split.Top + Eps, $"waterfall overlaps the split ({at})");
        Assert.True(L.Split.Bottom <= L.Left.Bottom + Eps, $"split leaves the column ({at})");
        Assert.True(L.Left.Bottom <= L.Strip.Top, $"left column runs into the cards ({at})");
        Assert.Equal(L.VisibleLanes, L.LaneRects.Length);
        foreach (var r in L.LaneRects)
        {
            Assert.True(r.Height >= ObservatoryLayout.MinLaneH - 0.01f, $"lane {r.Height} px tall ({at})");
            Assert.True(r.Bottom <= L.LanesArea.Bottom + Eps, $"a lane is drawn past the lanes area ({at})");
        }
        if (L.VisibleLanes < L.Lanes)
        {
            Assert.False(L.MoreRow.IsEmpty, $"hidden lanes need the +N more row ({at})");
            Assert.True(L.MoreRow.Bottom <= L.LanesArea.Bottom + Eps);
        }
        else Assert.True(L.MoreRow.IsEmpty);
        // A click on the waterfall or the split never picks a lane.
        Assert.Equal(-1, L.LaneAt(L.Waterfall.MidX, L.Waterfall.MidY));
        Assert.Equal(-1, L.LaneAt(L.Split.MidX, L.Split.MidY));

        // Right column: eight slabs in order, inside the stack, above the cards.
        for (int i = 0; i < 8; i++)
        {
            var s = L.Slabs[i];
            Assert.True(s.Top >= L.Stack.Top - Eps && s.Bottom <= L.Stack.Bottom + Eps, $"slab {i} leaves the stack ({at})");
            if (i > 0) Assert.True(L.Slabs[i - 1].Bottom <= s.Top + Eps, $"slab {i} overlaps slab {i - 1} ({at})");
            Assert.True(s.Height >= 15.5f, $"slab {i} is {s.Height} px tall ({at})");
            Assert.True(L.ContentZones[i].Right <= L.LabelZones[i].Left, $"slab {i}: content runs into its label ({at})");
        }
        Assert.True(L.Stack.Bottom <= L.Strip.Top, $"stack runs into the cards ({at})");
        Assert.True(L.Stack.Right <= L.Width, $"stack past the right edge ({at})");
        Assert.True(L.Slabs[3].Height >= 118 - Eps && L.Slabs[7].Height >= 84 - Eps, $"engine or GPU slab too short ({at})");

        // The batch: readable slots, all inside the engine slab, next to the queue.
        var eng = L.ContentZones[3];
        Assert.Equal(ObservatoryLayout.SlotCount, L.Slots.Length);
        Assert.Equal(L.SlotsPerReplica, L.SlotColumns * L.SlotRows);
        Assert.True(L.Slots[0].Width >= 8, $"slots {L.Slots[0].Width} px wide ({at})");
        Assert.True(L.Slots[0].Height >= 8, $"slots {L.Slots[0].Height} px tall ({at})");
        Assert.True(L.QueueBox.Left >= eng.Left - Eps && L.QueueBox.Right < L.SlotGrid.Left, $"queue overlaps the slots ({at})");
        Assert.True(L.SlotGrid.Right <= eng.Right + Eps, $"slots run into the engine's label ({at})");
        Assert.True(L.Slots[^1].Bottom <= L.SlotGrid.Bottom + Eps);
        Assert.True(L.KvMeter.Bottom + 12 <= L.Slabs[3].Bottom, $"the KV caption falls out of the engine slab ({at})");

        // GPU slab: the memory bar and the utilisation gauge fit; the power gauge only when there's room.
        var gpu = L.Slabs[7];
        Assert.True(L.MemoryBar.Bottom <= gpu.Bottom - 4, $"memory bar leaves the GPU slab ({at})");
        Assert.True(L.GpuInfoY + 8 + 18 <= gpu.Bottom, $"GPU gauge falls out of its slab ({at})");
        if (L.GpuPowerGauge) Assert.True(L.GpuInfoY + 36 + 18 <= gpu.Bottom, $"power gauge falls out of the GPU slab ({at})");

        // Cards: five, in the strip, side by side.
        for (int i = 0; i < 5; i++)
        {
            Assert.True(L.Cards[i].Left >= L.Strip.Left - Eps && L.Cards[i].Right <= L.Strip.Right + Eps);
            if (i > 0) Assert.True(L.Cards[i - 1].Right < L.Cards[i].Left);
        }
        Assert.True(L.Strip.Bottom <= L.Height);
    }

    [Theory]
    [InlineData(829, 538)]     // a 1100x700 window: the app's MinHeight
    [InlineData(829, 558)]
    [InlineData(900, 600)]
    [InlineData(1100, 720)]
    [InlineData(1429, 893)]
    [InlineData(1700, 1020)]
    [InlineData(2400, 1300)]
    public void EverySizeHoldsTogether(int w, int h)
    {
        foreach (int lanes in new[] { 0, 1, 4, 16 })
            AssertHoldsTogether(new ObservatoryLayout(w, h, lanes));
    }

    /// <summary>
    /// Two replicas behind the router, at every size: the router bar on top, then two engines side by side, each with
    /// its header line, queue, half the slots and a KV meter with its caption, none of them on top of another.
    /// </summary>
    [Theory]
    [InlineData(829, 538)]
    [InlineData(829, 558)]
    [InlineData(900, 600)]
    [InlineData(1100, 720)]
    [InlineData(1429, 893)]
    [InlineData(1700, 1020)]
    [InlineData(2400, 1300)]
    public void TwoReplicasHoldTogetherAtEverySize(int w, int h)
    {
        foreach (int lanes in new[] { 0, 1, 4, 16 })
        {
            var L = new ObservatoryLayout(w, h, lanes, replicas: 2);
            AssertHoldsTogether(L);
            AssertReplicasHoldTogether(L);
        }
    }

    internal static void AssertReplicasHoldTogether(ObservatoryLayout L)
    {
        string at = $"{L.Width}x{L.Height}, {L.Lanes} lanes";
        var eng = L.ContentZones[3];
        var slab = L.Slabs[3];
        Assert.Equal(2, L.Replicas);
        Assert.Equal(16, L.SlotsPerReplica);
        Assert.True(eng.Contains(L.RouterBar), $"the router leaves the engine's content ({at})");
        // Text lines are about 10 px tall above their baseline: the header line sits between the router and the queues.
        Assert.True(L.RouterBar.Bottom + 2 <= L.ReplicaHeaderY - 10, $"the replicas' headers touch the router ({at})");
        for (int k = 0; k < 2; k++)
        {
            var q = L.QueueBoxes[k];
            var grid = L.SlotGrids[k];
            var kv = L.KvMeters[k];
            Assert.True(L.ReplicaHeaderY + 3 <= q.Top && L.ReplicaHeaderY + 3 <= grid.Top, $"replica {k + 1}'s header runs into its queue ({at})");
            Assert.True(q.Right < grid.Left, $"replica {k + 1}: queue overlaps the slots ({at})");
            Assert.True(q.Left >= eng.Left - Eps && grid.Right <= eng.Right + Eps, $"replica {k + 1} leaves the engine ({at})");
            for (int i = k * 16; i < k * 16 + 16; i++)
            {
                Assert.True(grid.Contains(L.Slots[i]), $"slot {i} is outside replica {k + 1}'s grid ({at})");
                Assert.Equal(k, L.ReplicaOfSlot(i));
            }
            Assert.True(L.Slots[k * 16].Width >= 8 && L.Slots[k * 16].Height >= 8, $"replica {k + 1}'s slots are {L.Slots[k * 16].Size} ({at})");
            // The caption (KV and the hit rate) under the meter stays in the slab, left of the other replica.
            Assert.True(kv.Top >= grid.Top && kv.Bottom + 12 <= slab.Bottom, $"replica {k + 1}'s KV caption falls out of the slab ({at})");
            Assert.True(L.EngineArea.Contains(q) && L.EngineArea.Contains(grid) && L.EngineArea.Contains(kv), $"the engine region misses replica {k + 1} ({at})");
        }
        Assert.True(L.SlotGrids[0].Right + 8 <= L.QueueBoxes[1].Left, $"the two replicas touch ({at})");
        // The wires come down into the router, and each replica gets a branch and a return.
        Assert.True(L.ReqX > L.RouterBar.Left && L.ExtTokX < L.RouterBar.Right, $"the wires miss the router ({at})");
        var routes = L.BuildRoutes();
        // The router's label: room for its policy's name ("round-robin" is about 55 px), inside the bar, below every
        // wire that runs along it, and between the vertical wires, so none crosses the words.
        var label = L.RouterLabel;
        Assert.True(label.Width >= 60 && L.RouterBar.Contains(label), $"the router's label has {label} ({at})");
        var wired = Enumerable.Range(0, routes.Length).Where(r => r < 2 * L.Lanes || r == L.ExternalRequestRoute || r == L.ExternalTokenRoute || r >= L.BranchRoute(0));
        foreach (int route in wired)
        {
            var pts = routes[route].Positions;
            for (int i = 1; i < pts.Length; i++)
                for (float f = 0; f <= 1; f += 1f / MathF.Max(1, (pts[i] - pts[i - 1]).Length()))
                {
                    var p = System.Numerics.Vector2.Lerp(pts[i - 1], pts[i], f);
                    var wire = new SKRect(p.X - 1.3f, p.Y - 1.3f, p.X + 1.3f, p.Y + 1.3f);   // the widest wire is 2.6 px
                    Assert.False(label.IntersectsWith(wire), $"route {route} runs through the router's label at {p} ({at})");
                }
        }
        Assert.Equal(2 * L.Lanes + 3 + 4, routes.Length);
        for (int k = 0; k < 2; k++)
        {
            var end = routes[L.BranchRoute(k)].Positions[^1];
            Assert.True(L.QueueBoxes[k].Contains(end.X, end.Y), $"branch {k + 1} ends at {end}, not in its queue ({at})");
            var start = routes[L.ReturnRoute(k)].Positions[0];
            Assert.InRange(start.X, L.SlotGrids[k].Left, L.SlotGrids[k].Right);
            Assert.True(L.IsReturnRoute(L.ReturnRoute(k)) && !L.IsReturnRoute(L.BranchRoute(k)));
        }
        for (int lane = 0; lane < L.Lanes; lane++)
        {
            var end = routes[L.RequestRoute(lane)].Positions[^1];
            Assert.True(L.RouterBar.Contains(end.X, end.Y), $"lane {lane + 1}'s request ends at {end}, not in the router ({at})");
            Assert.True(L.EndsAtRouter(L.RequestRoute(lane)) && !L.EndsAtRouter(L.TokenRoute(lane)));
        }
    }

    [Fact]
    public void OneReplicaIsLaidOutAsBefore()
    {
        foreach (var (w, h) in new[] { (829, 558), (1429, 893) })
        {
            var L = new ObservatoryLayout(w, h, 16);
            Assert.Equal(1, L.Replicas);
            Assert.True(L.RouterBar.IsEmpty);
            Assert.Equal(L.ContentZones[3].Top + 24f, L.QueueBox.Top);
            Assert.Equal(L.QueueBox.Right + 22f, L.SlotGrid.Left);
            Assert.Equal(L.ContentZones[3].Right - 4f, L.SlotGrid.Right);
            Assert.Equal(SKRect.Union(L.QueueBox, L.SlotGrid), L.EngineArea);
            Assert.Equal(2 * 16 + 3, L.BuildRoutes().Length);
            Assert.False(L.EndsAtRouter(L.RequestRoute(0)));
            Assert.All(Enumerable.Range(0, ObservatoryLayout.SlotCount), i => Assert.Equal(0, L.ReplicaOfSlot(i)));
        }
    }

    [Fact]
    public void AtTheSmallestCanvasSixteenLanesShareTheRoomLeft()
    {
        var L = new ObservatoryLayout(829, 558, 16);
        Assert.True(L.TextBox.IsEmpty, "the transcript gives way first");
        Assert.True(L.CompactPanels);
        Assert.True(L.VisibleLanes is > 8 and < 16, $"{L.VisibleLanes} lanes visible");
        Assert.Equal(8, L.SlotColumns);                         // 16 columns would be too thin to read
        // The "+N more" row is not a lane: clicking it picks nobody.
        Assert.Equal(-1, L.LaneAt(L.MoreRow.MidX, L.MoreRow.MidY));
        // Lanes past the visible ones meet the bus at the shared row.
        Assert.Equal(L.MoreRow.MidY, L.LanePort(15).Y);
    }

    [Fact]
    public void ALargeCanvasKeepsEveryPanel()
    {
        var L = new ObservatoryLayout(1429, 893, 16);
        Assert.False(L.TextBox.IsEmpty);
        Assert.False(L.CompactPanels);
        Assert.Equal(16, L.VisibleLanes);
        Assert.Equal(16, L.SlotColumns);
        Assert.True(L.GpuPowerGauge);
        Assert.Equal(SKRect.Empty, L.MoreRow);
    }
}
