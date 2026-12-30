using System.Numerics;
using InferenceLabs.Observatory.Model;
using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>
/// Where everything sits for one canvas size and lane count (DIPs). Immutable: the render thread
/// swaps in a new one and the UI thread reads it for hit-testing.
/// <para>
/// Everything is budgeted top-down so the parts never overlap, down to the canvas a 1100x720 window gives the page
/// (about 829x558). When space runs out, the left column first shrinks the live transcript, then compacts the
/// waterfall and the split, then hides the transcript, and last shows only as many lanes as fit, with a "+N more" row.
/// The stack keeps the engine and the GPU slabs readable and thins the pass-through layers to one line.
/// </para>
/// <para>
/// With two replicas (the simulator's model of Lab 7's router) the engine slab holds a router bar across its top and
/// two engines side by side under it, each with its own queue, half the batch slots and its own KV meter. Requests
/// come down to the router and branch to the replica it picks; tokens go up from that replica through the router.
/// </para>
/// </summary>
public sealed class ObservatoryLayout
{
    public const float Pad = 14f;
    public const float BannerH = 42f;
    /// <summary>Batch slots drawn: 16 x 2 when the engine is wide, 8 x 4 when it is narrow (the scene keeps one owner per slot).</summary>
    public const int SlotCount = 32;
    public const float MinLaneH = 14f, MaxLaneH = 44f, LaneHeaderH = 18f;
    const float LeftGap = 10f;

    public float Width { get; }
    public float Height { get; }
    public int Lanes { get; }
    /// <summary>Engines drawn: 1, or 2 behind a router.</summary>
    public int Replicas { get; }

    public SKRect Banner { get; }
    public SKRect Left { get; }
    public SKRect LanesArea { get; }
    /// <summary>One rect per lane that is drawn (<see cref="VisibleLanes"/>); lanes past those share <see cref="MoreRow"/>.</summary>
    public SKRect[] LaneRects { get; }
    public int VisibleLanes { get; }
    /// <summary>The "+N more" row when not every lane fits; <see cref="SKRect.Empty"/> otherwise.</summary>
    public SKRect MoreRow { get; }
    public float LaneH { get; }
    /// <summary>Lanes show only the current step's chip (a narrow column).</summary>
    public bool CompactLanes { get; }
    public float StepX { get; }
    public float StateX { get; }
    /// <summary>The live transcript; <see cref="SKRect.Empty"/> when the window is too small for it.</summary>
    public SKRect TextBox { get; }
    public SKRect Waterfall { get; }
    public SKRect Split { get; }
    /// <summary>The waterfall and the split drop their footers (axis label, insight line) to fit.</summary>
    public bool CompactPanels { get; }
    public float GanttLeft { get; }
    public float GanttRight { get; }

    public SKRect Stack { get; }
    public SKRect[] Slabs { get; } = new SKRect[8];
    public SKRect[] LabelZones { get; } = new SKRect[8];
    public SKRect[] ContentZones { get; } = new SKRect[8];
    /// <summary>Pass-through slabs this thin hold one line: the label, and a short note beside it.</summary>
    public const float ThinSlab = 30f;
    /// <summary>The first replica's queue, batch and KV meter (the only ones with one replica).</summary>
    public SKRect QueueBox { get; }
    public int QueueColumns { get; }
    public SKRect SlotGrid { get; }
    /// <summary>Slot columns and rows of one replica's grid.</summary>
    public int SlotColumns { get; }
    public int SlotRows { get; }
    /// <summary>Every replica's slots, replica by replica: <see cref="SlotsPerReplica"/> each.</summary>
    public SKRect[] Slots { get; }
    public SKRect KvMeter { get; }
    /// <summary>Each replica's queue, batch and KV meter, in replica order.</summary>
    public SKRect[] QueueBoxes { get; }
    public SKRect[] SlotGrids { get; }
    public SKRect[] KvMeters { get; }
    /// <summary>The router across the top of the engine slab, with two replicas; <see cref="SKRect.Empty"/> with one.</summary>
    public SKRect RouterBar { get; }
    /// <summary>
    /// Where the router's policy is written: the lower half of its bar, between the wire that comes up from replica 1
    /// and the one that goes down to replica 2's queue, so no wire crosses the words (the wires along the bar run above).
    /// </summary>
    public SKRect RouterLabel { get; }
    /// <summary>The engine's drawn parts: the router and every replica's queue and batch.</summary>
    public SKRect EngineArea { get; }
    public int SlotsPerReplica => SlotCount / Replicas;
    /// <summary>The replica a batch slot belongs to.</summary>
    public int ReplicaOfSlot(int slot) => Math.Clamp(slot / SlotsPerReplica, 0, Replicas - 1);
    /// <summary>Baseline of a replica's header line ("replica 1", its counts), above its queue and batch.</summary>
    public float ReplicaHeaderY => QueueBox.Top - 6f;
    public SKRect MemoryBar { get; }
    /// <summary>Baseline of the GPU card's name in the GPU slab's label zone; the gauges follow it.</summary>
    public float GpuInfoY { get; }
    /// <summary>Whether the power gauge fits under the utilisation gauge (otherwise power joins the utilisation line).</summary>
    public bool GpuPowerGauge { get; }

    public float BusUp { get; }
    public float BusDown { get; }
    public float ReqX { get; }
    public float TokX { get; }
    public float ExtReqX { get; }
    public float ExtTokX { get; }
    public float KernelX { get; }
    public float ClientReqY { get; }
    public float ClientTokY { get; }
    /// <summary>Where the one-line notes of the thin layers start (right of the vertical wires).</summary>
    public float NoteX { get; }

    public SKRect Strip { get; }
    public SKRect[] Cards { get; } = new SKRect[5];

    public ObservatoryLayout(float width, float height, int lanes, int replicas = 1)
    {
        Width = width; Height = height; Lanes = Math.Max(1, lanes);
        Replicas = Math.Clamp(replicas, 1, ServerInfo.MaxReplicas);
        float p = Pad;
        Banner = new SKRect(0, 0, width, BannerH);
        float stripH = Math.Clamp(height * 0.125f, 92f, 118f);
        Strip = new SKRect(p, height - p - stripH, width - p, height - p);
        float top = BannerH + 48f, bottom = MathF.Max(top + 40f, Strip.Top - 12f);

        float lw = Math.Clamp(width * 0.37f, 360f, 560f);
        Left = new SKRect(p, top, p + lw, bottom);
        float gutter = 40f;
        Stack = new SKRect(Left.Right + gutter, top, MathF.Max(Left.Right + gutter + 200f, width - p), bottom);
        BusUp = Left.Right + 13f;
        BusDown = Left.Right + 25f;

        // ---- left: lanes, live text, waterfall, split (budgeted top-down) ----
        float H = Left.Height;
        float textMin = Lanes > 8 ? 72f : 92f, wfH = 92f, splitH = 76f;
        int rows = Lanes;
        float Fixed(float text) => LaneHeaderH + LeftGap + (text > 0 ? text + LeftGap : 0) + wfH + LeftGap + splitH;
        bool Fits(float text) => Fixed(text) + rows * MinLaneH <= H;
        if (!Fits(textMin)) textMin = 46f;                                   // the transcript keeps two lines
        if (!Fits(textMin)) { wfH = 64f; splitH = 56f; CompactPanels = true; }
        if (!Fits(textMin)) textMin = 0f;                                    // then it goes
        if (!Fits(textMin)) rows = Math.Max(2, (int)((H - Fixed(0)) / MinLaneH));   // then lanes past the space share "+N more"
        bool more = rows < Lanes;
        VisibleLanes = more ? rows - 1 : Lanes;
        LaneH = Math.Clamp((H - Fixed(textMin)) / rows, MinLaneH, MaxLaneH);
        if (more) LaneH = MathF.Max(MinLaneH, (H - Fixed(0)) / rows);
        LanesArea = new SKRect(Left.Left, Left.Top, Left.Right, Left.Top + LaneHeaderH + LaneH * rows);
        LaneRects = new SKRect[VisibleLanes];
        for (int i = 0; i < VisibleLanes; i++)
            LaneRects[i] = Row(i);
        MoreRow = more ? Row(VisibleLanes) : SKRect.Empty;
        CompactLanes = lw < 420f;
        StepX = Left.Left + 38f;
        StateX = CompactLanes ? StepX + 52f : StepX + 136f;
        GanttLeft = Left.Left + Math.Min(350f, lw * 0.66f);
        GanttRight = Left.Right - 14f;
        Split = new SKRect(Left.Left, Left.Bottom - splitH, Left.Right, Left.Bottom);
        Waterfall = new SKRect(Left.Left, Split.Top - LeftGap - wfH, Left.Right, Split.Top - LeftGap);
        TextBox = textMin > 0 ? new SKRect(Left.Left, LanesArea.Bottom + LeftGap, Left.Right, Waterfall.Top - LeftGap) : SKRect.Empty;

        // ---- right: the eight slabs ----
        float[] weights = [1.0f, 0.9f, 0.85f, 3.3f, 0.75f, 0.75f, 0.75f, 2.45f];
        float gap = Stack.Height < 420f ? 4f : 6f;
        float avail = Stack.Height - gap * 7;
        float unit = avail / weights.Sum();
        var h = weights.Select(w => w * unit).ToArray();
        // The engine and the GPU carry the picture: they keep a readable minimum, taken from the pass-through layers.
        // A pass-through slab holds one line of text: 20 px when there is room, 16 px at the very least.
        const float engineMin = 118f, gpuMin = 84f, thinMin = 20f, thinFloor = 16f;
        if (h[3] < engineMin || h[7] < gpuMin)
        {
            float eng = MathF.Max(h[3], engineMin), gpuH = MathF.Max(h[7], gpuMin);
            float thin = avail - eng - gpuH;
            if (thin < 6 * thinFloor)
            {
                thin = MathF.Min(6 * thinFloor, avail * 0.4f);
                float rest = avail - thin;
                eng = rest * 3.3f / 5.75f; gpuH = rest * 2.45f / 5.75f;
            }
            float thinWeights = weights.Sum() - weights[3] - weights[7];
            for (int i = 0; i < 8; i++)
                if (i != 3 && i != 7) h[i] = thin * weights[i] / thinWeights;
            if (h.Where((_, i) => i != 3 && i != 7).Min() < thinMin)
                for (int i = 0; i < 8; i++) if (i != 3 && i != 7) h[i] = thin / 6f;
            h[3] = eng; h[7] = gpuH;
        }
        float y = Stack.Top;
        float labelW = Math.Clamp(Stack.Width * 0.31f, 140f, 260f);
        for (int i = 0; i < 8; i++)
        {
            Slabs[i] = new SKRect(Stack.Left, y, Stack.Right, y + h[i]);
            LabelZones[i] = new SKRect(Stack.Right - labelW, y, Stack.Right - 10f, y + h[i]);
            ContentZones[i] = new SKRect(Stack.Left + 10f, y, Stack.Right - labelW - 10f, y + h[i]);
            y += h[i] + gap;
        }

        // ---- the engine: one queue and batch, or a router over two side by side ----
        var eng3 = ContentZones[3];
        bool two = Replicas > 1;
        // Two replicas: the router bar takes the top (its wires along its upper edge, its label under them, see
        // RouterLabel), and each column's header line sits under it.
        // Their KV meters are a little thinner than the one replica's, to leave the slots the height the bar takes.
        RouterBar = two ? new SKRect(eng3.Left + 4f, eng3.Top + 4f, eng3.Right - 4f, eng3.Top + 26f) : SKRect.Empty;
        float colTop = two ? RouterBar.Bottom + 19f : eng3.Top + 24f, colBottom = eng3.Bottom - (two ? 30f : 34f);
        float meterGap = two ? 6f : 8f;
        const float sg = 3f, colGap = 14f;
        float colW = (eng3.Width - 8f - colGap * (Replicas - 1)) / Replicas;
        int per = SlotCount / Replicas, wideCols = per / 2;
        QueueBoxes = new SKRect[Replicas];
        SlotGrids = new SKRect[Replicas];
        KvMeters = new SKRect[Replicas];
        Slots = new SKRect[SlotCount];
        for (int k = 0; k < Replicas; k++)
        {
            float x0 = eng3.Left + 4f + k * (colW + colGap);
            float qw = two ? Math.Clamp(colW * 0.32f, 34f, 100f) : Math.Clamp(eng3.Width * 0.25f, 56f, 140f);
            var q = new SKRect(x0, colTop, x0 + qw, colBottom);
            var grid = new SKRect(q.Right + (two ? 14f : 22f), colTop, x0 + colW, colBottom);
            int cols = grid.Width >= wideCols * 14f + (wideCols - 1) * sg ? wideCols : wideCols / 2, gridRows = per / cols;
            float sw = (grid.Width - sg * (cols - 1)) / cols;
            float sh = MathF.Min(34f, (grid.Height - sg * (gridRows - 1)) / gridRows);
            for (int r = 0; r < gridRows; r++)
                for (int c = 0; c < cols; c++)
                {
                    float sx = grid.Left + c * (sw + sg), sy = grid.Top + r * (sh + sg);
                    Slots[k * per + r * cols + c] = new SKRect(sx, sy, sx + sw, sy + sh);
                }
            float slotsBottom = Slots[k * per + per - 1].Bottom;
            QueueBoxes[k] = q;
            SlotGrids[k] = grid;
            KvMeters[k] = new SKRect(grid.Left, slotsBottom + meterGap, grid.Right, slotsBottom + 2 * meterGap);
            if (k == 0) { SlotColumns = cols; SlotRows = gridRows; QueueColumns = qw >= 100f ? 4 : 2; }
        }
        QueueBox = QueueBoxes[0];
        SlotGrid = SlotGrids[0];
        KvMeter = KvMeters[0];
        // One replica: its queue and batch. Two: the router, and each replica's queue, batch and KV meter with its
        // caption (where its hit rate is).
        var area = two ? RouterBar : QueueBox;
        foreach (var r in QueueBoxes.Concat(SlotGrids)) area = SKRect.Union(area, r);
        if (two)
            foreach (var kv in KvMeters) area = SKRect.Union(area, new SKRect(kv.Left, kv.Top, kv.Right, MathF.Min(kv.Bottom + 14f, Slabs[3].Bottom)));
        EngineArea = area;

        var gpu = ContentZones[7];
        MemoryBar = new SKRect(gpu.Left + 4f, gpu.Top + 26f, gpu.Right - 4f, gpu.Top + 26f + Math.Clamp(gpu.Height * 0.2f, 16f, 26f));
        var gpuSlab = Slabs[7];
        GpuInfoY = gpuSlab.Top + MathF.Min(50f, gpuSlab.Height * 0.36f);
        GpuPowerGauge = GpuInfoY + 56f <= gpuSlab.Bottom;

        ReqX = QueueBox.MidX;
        ExtReqX = QueueBox.MidX + Math.Min(30f, QueueBox.Width * 0.3f);
        TokX = SlotGrid.Left + 18f;
        ExtTokX = TokX + 30f;
        KernelX = QueueBox.MidX;
        ClientReqY = Slabs[0].Top + Slabs[0].Height * 0.32f;
        ClientTokY = Slabs[0].Top + Slabs[0].Height * 0.72f;
        NoteX = MathF.Min(SlotGrid.Left + 72f, ExtTokX + 14f);
        RouterLabel = two ? new SKRect(TokX + 6f, RouterBar.Top + 11f, QueueBoxes[1].MidX - 6f, RouterBar.Bottom - 1f) : SKRect.Empty;

        // ---- bottom strip ----
        float cw = (Strip.Width - 4 * 10f) / 5f;
        for (int i = 0; i < 5; i++) Cards[i] = new SKRect(Strip.Left + i * (cw + 10f), Strip.Top, Strip.Left + i * (cw + 10f) + cw, Strip.Bottom);
    }

    SKRect Row(int i) => new(Left.Left, Left.Top + LaneHeaderH + i * LaneH, Left.Right, Left.Top + LaneHeaderH + (i + 1) * LaneH);

    /// <summary>The row a lane is drawn in: its own, or the shared "+N more" row.</summary>
    public SKRect RowOf(int lane) => lane < VisibleLanes ? LaneRects[Math.Max(0, lane)] : MoreRow;

    public Vector2 LanePort(int lane) => new(Left.Right, RowOf(Math.Clamp(lane, 0, Lanes - 1)).MidY);

    // ---- routes (index order: 0..L-1 requests, L..2L-1 tokens, then external request, external token, kernel;
    //      with two replicas, then the router's branch to each replica's queue and each replica's return to it) ----

    public int RequestRoute(int lane) => lane;
    public int TokenRoute(int lane) => Lanes + lane;
    public int ExternalRequestRoute => 2 * Lanes;
    public int ExternalTokenRoute => 2 * Lanes + 1;
    public int KernelRoute => 2 * Lanes + 2;
    /// <summary>With two replicas: from the router to <paramref name="replica"/>'s queue.</summary>
    public int BranchRoute(int replica) => 2 * Lanes + 3 + replica;
    /// <summary>With two replicas: from <paramref name="replica"/>'s batch up to the router, where the tokens join the wire to the lanes.</summary>
    public int ReturnRoute(int replica) => 2 * Lanes + 3 + Replicas + replica;
    /// <summary>Whether a route is one replica's return to the router (its particle goes on up to its lane).</summary>
    public bool IsReturnRoute(int route) => Replicas > 1 && route >= ReturnRoute(0) && route < ReturnRoute(Replicas);
    /// <summary>Whether a route ends at the router (a request that still has to branch to its replica).</summary>
    public bool EndsAtRouter(int route) => Replicas > 1 && route < Lanes;

    public Engine.SampledRoute[] BuildRoutes()
    {
        bool two = Replicas > 1;
        var routes = new Engine.SampledRoute[2 * Lanes + 3 + (two ? 2 * Replicas : 0)];
        // With two replicas the requests end in the router bar (just above its middle) and the tokens leave it from
        // just below, so the branches and the returns along the bar don't share a wire.
        float queueTop = two ? RouterBar.Top + 3.5f : QueueBox.Top + 4f;
        float tokStart = two ? RouterBar.Top + 8.5f : SlotGrid.Top - 2f;
        for (int i = 0; i < Lanes; i++)
        {
            var port = LanePort(i);
            float laneY = port.Y;
            int k = Math.Min(i, VisibleLanes);   // lanes in the "+N more" row share one route
            float upX = BusUp - (k % 3) * 1.5f;
            routes[RequestRoute(i)] = Engine.SampledRoute.Polyline(
            [
                port, new Vector2(upX, laneY), new Vector2(upX, ClientReqY), new Vector2(ReqX, ClientReqY), new Vector2(ReqX, queueTop),
            ], 12f);
            float downX = BusDown + (k % 3) * 1.5f;
            routes[TokenRoute(i)] = Engine.SampledRoute.Polyline(
            [
                new Vector2(TokX, tokStart), new Vector2(TokX, ClientTokY), new Vector2(downX, ClientTokY), new Vector2(downX, laneY), port,
            ], 12f);
        }
        // Other clients come in through the top edge of the client layer.
        routes[ExternalRequestRoute] = Engine.SampledRoute.Polyline([new Vector2(ExtReqX, Stack.Top + 1f), new Vector2(ExtReqX, queueTop)], 10f);
        routes[ExternalTokenRoute] = Engine.SampledRoute.Polyline([new Vector2(ExtTokX, tokStart), new Vector2(ExtTokX, Stack.Top + 1f)], 10f);
        routes[KernelRoute] = Engine.SampledRoute.Polyline([new Vector2(KernelX, Slabs[3].Bottom - 4f), new Vector2(KernelX, MemoryBar.Top)], 10f);
        if (two)
            for (int k = 0; k < Replicas; k++)
            {
                var q = QueueBoxes[k];
                routes[BranchRoute(k)] = Branch(new Vector2(ReqX, queueTop), new Vector2(q.MidX, queueTop), new Vector2(q.MidX, q.Top + 4f));
                float x = SlotGrids[k].Left + 18f;
                routes[ReturnRoute(k)] = Branch(new Vector2(x, SlotGrids[k].Top - 2f), new Vector2(x, tokStart), new Vector2(TokX, tokStart));
            }
        return routes;
    }

    /// <summary>A three-point wire whose middle point may coincide with an end (the first replica sits under the wires).</summary>
    static Engine.SampledRoute Branch(Vector2 a, Vector2 b, Vector2 c) =>
        Engine.SampledRoute.Polyline(Vector2.DistanceSquared(a, b) < 0.25f ? [a, c] : Vector2.DistanceSquared(b, c) < 0.25f ? [a, b] : [a, b, c], 8f);

    // ---- hit testing ----

    public int LayerAt(float x, float y)
    {
        for (int i = 0; i < 8; i++) if (Slabs[i].Contains(x, y)) return i;
        return -1;
    }

    /// <summary>The lane under the point: only drawn lanes count (not the "+N more" row, nor anything under it).</summary>
    public int LaneAt(float x, float y)
    {
        for (int i = 0; i < LaneRects.Length; i++) if (LaneRects[i].Contains(x, y)) return i;
        return -1;
    }

    public int CardAt(float x, float y)
    {
        for (int i = 0; i < Cards.Length; i++) if (Cards[i].Contains(x, y)) return i;
        return -1;
    }

    public static string LayerId(int index) => index >= 0 && index < StackLayers.All.Count ? StackLayers.All[index].Id : "";
}
