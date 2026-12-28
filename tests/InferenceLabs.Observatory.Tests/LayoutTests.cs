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
        string at = $"{L.Width}x{L.Height}, {L.Lanes} lanes";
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
        Assert.Equal(ObservatoryLayout.SlotCount, L.SlotColumns * L.SlotRows);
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
