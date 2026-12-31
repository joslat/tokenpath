using System.Globalization;
using System.Numerics;
using InferenceLabs.Observatory.Engine;
using InferenceLabs.Observatory.Model;
using SkiaSharp;

namespace InferenceLabs.Observatory.Rendering;

/// <summary>
/// Paints the Observe page onto any <see cref="SKCanvas"/>: the agent lanes on the left, the eight-layer
/// stack with its particles on the right, sparklines at the bottom. Holds only caches; every value it
/// shows comes from the scene and the hub.
/// </summary>
public sealed class ObservatoryPainter : IDisposable
{
    /// <summary>Where the labs run vLLM: in WSL on Windows, on the machine itself on Linux.</summary>
    static readonly string OnHost = OperatingSystem.IsWindows() ? "in WSL" : "on Linux";

    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    readonly SpriteAtlas _atlas = new();
    readonly AtlasBatch _glow = new(8192), _cores = new(8192);
    readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round, StrokeJoin = SKStrokeJoin.Round };
    readonly SKPaint _additive = new() { IsAntialias = true, BlendMode = SKBlendMode.Plus };
    readonly SKPaint _atlasNormal = new() { IsAntialias = true };
    readonly SKPaint _dash = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = 2f, StrokeCap = SKStrokeCap.Round };
    readonly SKPathEffect _dashEffect = SKPathEffect.CreateDash([6f, 5f], 0);
    readonly SlabPainter _slab = new();
    readonly TextDrawer _t = new();
    readonly SKFont _fTitle = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 12.5f);
    readonly SKFont _fLabel = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 13f);
    readonly SKFont _fLabelSmall = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 12f);
    readonly SKFont _fSmall = ObservatoryFonts.Font(ObservatoryFonts.Regular, 11.5f);
    readonly SKFont _fSmallBold = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 11.5f);
    readonly SKFont _fTiny = ObservatoryFonts.Font(ObservatoryFonts.Regular, 10.5f);
    readonly SKFont _fMono = ObservatoryFonts.Font(ObservatoryFonts.Mono, 11.5f);
    readonly SKFont _fMonoSmall = ObservatoryFonts.Font(ObservatoryFonts.Mono, 10.5f);
    readonly SKFont _fBig = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 19f);
    readonly SKFont _fValue = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 15.5f);
    readonly SKFont _fValueSmall = ObservatoryFonts.Font(ObservatoryFonts.SemiBold, 13.5f);
    readonly SKPath _path = new();
    readonly float[] _series = new float[240];
    readonly float[] _series2 = new float[240];
    SKPath[] _routePaths = [];
    ObservatoryLayout? _routesFor;

    // Lane snapshot, copied under the hub's lock once per frame.
    struct LaneView
    {
        public AgentStep Step;
        public LaneStatus Status;
        public int CallTokens;
        public double CallStartedAt, StartedAt;
        public double? FirstTokenAt, FinishedAt, ToolStartedAt;
        public string? Error;
        public int? Replica;
    }
    LaneView[] _lanes = [];
    List<AgentSpan>[] _spans = [];
    int _laneCount;
    string _transcript = "";
    int _textVersion = -1, _textAgent = -1, _textBatch = -1;
    int _spanBatch = -1;
    // Two wrap caches: the live transcript and the help text.
    readonly (string? Text, float Width, List<string> Lines)[] _wraps = [(null, 0, []), (null, 0, [])];

    public void InvalidateStatic()
    {
        foreach (var p in _routePaths) p.Dispose();
        _routePaths = [];
        _routesFor = null;
        _wraps[0] = (null, 0, []); _wraps[1] = (null, 0, []);
    }

    public void Paint(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var hub = s.Hub;
        double now = hub.Now;
        c.Save();
        c.ClipRect(new SKRect(0, 0, L.Width, L.Height));
        _fill.Color = Palette.Bg;
        c.DrawRect(0, 0, L.Width, L.Height, _fill);
        Snapshot(hub, s.SelectedAgent);

        DrawBanner(c, s, L, now);
        DrawTitles(c, L);
        DrawLanes(c, s, L, now);
        DrawTranscript(c, s, L);
        DrawWaterfall(c, s, L, now);
        DrawSplit(c, s, L, now);
        DrawStack(c, s, L);
        if (L.Replicas > 1) DrawRouterBar(c, s, L);
        DrawWiring(c, s, L);
        DrawEngine(c, s, L, now);
        DrawGpu(c, s, L);
        DrawParticles(c, s, L);
        DrawPulses(c, s, L);
        DrawStrip(c, s, L);
        DrawHover(c, s, L);
        c.Restore();
    }

    // ---- snapshot ------------------------------------------------------------------------------

    void Snapshot(ObservatoryHub hub, int selected)
    {
        lock (hub.Sync)
        {
            var lanes = hub.Lanes;
            _laneCount = lanes.Count;
            if (hub.BatchId != _spanBatch) { foreach (var l in _spans) l?.Clear(); _spanBatch = hub.BatchId; }
            if (_lanes.Length < _laneCount)
            {
                _lanes = new LaneView[_laneCount];
                Array.Resize(ref _spans, _laneCount);
                for (int i = 0; i < _spans.Length; i++) _spans[i] ??= [];
            }
            for (int i = 0; i < _laneCount; i++)
            {
                var l = lanes[i];
                _lanes[i] = new LaneView
                {
                    Step = l.Step, Status = l.Status, CallTokens = l.CallTokens, CallStartedAt = l.CallStartedAt, StartedAt = l.StartedAt,
                    FirstTokenAt = l.FirstTokenAt, FinishedAt = l.FinishedAt, ToolStartedAt = l.ToolStartedAt, Error = l.Error,
                    Replica = l.Replica,
                };
                if (_spans[i].Count != l.Spans.Count) { _spans[i].Clear(); _spans[i].AddRange(l.Spans); }
            }
            int sel = Math.Clamp(selected, 0, Math.Max(0, _laneCount - 1));
            if (_laneCount > 0 && (lanes[sel].Version != _textVersion || sel != _textAgent || hub.BatchId != _textBatch))
            {
                _transcript = lanes[sel].Transcript.ToString();
                _textVersion = lanes[sel].Version;
                _textAgent = sel;
                _textBatch = hub.BatchId;
            }
            else if (_laneCount == 0) _transcript = "";
        }
    }

    // ---- banner and titles ---------------------------------------------------------------------

    void DrawBanner(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now)
    {
        var hub = s.Hub;
        var server = hub.Server;
        _fill.Color = Palette.Panel;
        c.DrawRect(L.Banner, _fill);
        _fill.Color = Palette.Line;
        c.DrawRect(0, L.Banner.Bottom - 1, L.Width, 1, _fill);

        if (server.IsReplay && hub.Replay is { } replay)
        {
            DrawReplayBanner(c, s, L, now, replay);
            return;
        }
        bool connecting = server.Connecting;
        bool sim = !connecting && server.Mode == ObservatoryMode.Simulated;
        string badge = connecting ? "CONNECTING" : sim ? "SIMULATED" : server.Connected ? "LIVE" : "OFFLINE";
        float bw = _t.Measure(badge, _fBig) + 26f;
        var br = new SKRect(ObservatoryLayout.Pad, 6, ObservatoryLayout.Pad + bw, L.Banner.Bottom - 7);
        _fill.Color = connecting ? Palette.Soft : sim ? Palette.Amb : server.Connected ? Palette.Nv : Palette.Critical;
        c.DrawRoundRect(br, 6, 6, _fill);
        _t.Draw(c, badge, br.MidX, br.MidY + 7f, _fBig, Palette.Bg, SKTextAlign.Center);

        float x = br.Right + 14f;
        string right = RunSummary(hub, now);
        float rightW = MathF.Min(_t.Measure(right, _fSmall), L.Width * 0.3f);
        // Recording: a red dot and the seconds so far, ahead of the run summary.
        if (hub.RecordingSince is double since)
        {
            string rec = string.Create(Inv, $"● REC {Math.Max(0, now - since):0} s");
            float rw = _t.Measure(rec, _fSmallBold);
            _t.Draw(c, rec, L.Width - ObservatoryLayout.Pad - rightW - 14f - rw, 25f, _fSmallBold, Palette.CriticalText);
            rightW += rw + 14f;
        }
        float maxW = L.Width - x - rightW - 2 * ObservatoryLayout.Pad;
        string line1 = connecting
            ? $"Looking for a server at {server.Endpoint} · nothing is known about it yet"
            : sim
            ? $"No server: a model of {(server.Replicas > 1 ? $"two replicas behind a {RouterName(server.Routing)} router" : "one replica")} · {server.Model} on the simulated {SimulatedGpu(hub)}{(server.Replicas > 1 ? ", one each" : "")}{(hub.Clock.Speed < 0.999 ? " · slow time, " + SpeedText(hub.Clock.Speed) : "")} · tokens, metrics and GPU numbers all come from the model"
            : $"{server.Kind}{(server.Version is null ? "" : " " + server.Version)} · {server.Model} · {server.Endpoint} · {server.MetricsStatus}";
        _t.DrawFit(c, line1, x, 18f, maxW, _fSmallBold, Palette.Ink);
        string line2 = connecting ? "Asking it for /v1/models: Live if it answers, otherwise the simulator." : server.Message;
        _t.DrawFit(c, line2, x, 33f, maxW, _fTiny, !connecting && !sim && !server.Connected ? Palette.CriticalText : Palette.Soft);
        _t.DrawFit(c, right, L.Width - ObservatoryLayout.Pad, 25f, L.Width * 0.3f, _fSmall, Palette.Soft, SKTextAlign.Right);
    }

    /// <summary>
    /// REPLAY: a blue badge, where and when it was recorded, the speed, and what to do now (continue a card, or play
    /// again at the end). A thin line under the banner shows how far it has played.
    /// </summary>
    void DrawReplayBanner(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now, ReplayInfo replay)
    {
        var hub = s.Hub;
        var server = hub.Server;
        const string badge = "REPLAY";
        float bw = _t.Measure(badge, _fBig) + 26f;
        var br = new SKRect(ObservatoryLayout.Pad, 6, ObservatoryLayout.Pad + bw, L.Banner.Bottom - 7);
        _fill.Color = Palette.Info;
        c.DrawRoundRect(br, 6, 6, _fill);
        _t.Draw(c, badge, br.MidX, br.MidY + 7f, _fBig, Palette.Bg, SKTextAlign.Center);

        float x = br.Right + 14f;
        double pos = replay.Position(now);
        string right = RunSummary(hub, now) + string.Create(Inv, $" · {pos:0.0} of {replay.Duration:0.0} s");
        float rightW = MathF.Min(_t.Measure(right, _fSmall), L.Width * 0.34f);
        float maxW = L.Width - x - rightW - 2 * ObservatoryLayout.Pad;
        string where = replay.RecordedMode == ObservatoryMode.Simulated ? "recorded in the simulator" : "recorded live";
        string when = replay.RecordedAt == default ? "" : ", " + replay.RecordedAt.ToLocalTime().ToString("d MMM HH:mm", Inv);
        string kind = server.Kind + (server.Version is null ? "" : " " + server.Version);
        string gpu = replay.Gpu is { Length: > 0 } g ? " · " + g.Replace("NVIDIA GeForce ", "", StringComparison.Ordinal) : "";
        string speed = SpeedText(hub.Clock.Speed);
        string line1 = $"{where}{when} · {kind} · {Replay.SessionHeader.ShortModel(server.Model)}{gpu} · {speed}";
        string brief1 = $"{where}{when} · {Replay.SessionHeader.ShortModel(server.Model)} · {speed}";
        DrawEither(c, line1, brief1, x, 18f, maxW, _fSmallBold, Palette.Ink);
        string line2 = replay.Ended
            ? "End of the recording: the page holds its last frame. Replay it again, or press Live or Simulated to leave the replay."
            : replay.WaitingForCue
            ? "Paused on a narration card: continue when you have read it."
            : replay.UserPaused
            ? "Paused. Every number stays as it was at this moment of the recording."
            : hub.Clock.Speed < 0.999
            ? $"Played back at {speed}: every duration, rate and age shown is the recorded one. Nothing is sent to a server."
            : "Played back at the recorded pace. Nothing is sent to a server: every number is the recorded one.";
        _t.DrawFit(c, line2, x, 33f, maxW, _fTiny, replay.WaitingForCue || replay.UserPaused ? Palette.Info : Palette.Soft);
        _t.DrawFit(c, right, L.Width - ObservatoryLayout.Pad, 25f, L.Width * 0.34f, _fSmall, Palette.Soft, SKTextAlign.Right);

        // Progress along the banner's bottom edge.
        if (replay.Duration > 0)
        {
            float w = (float)(pos / replay.Duration) * L.Width;
            _fill.Color = Palette.Info.WithAlpha(200);
            c.DrawRect(0, L.Banner.Bottom - 2, w, 2, _fill);
        }
    }

    /// <summary>"¼× speed", "½× speed", "1× (recorded pace)", "0.3× speed".</summary>
    public static string SpeedText(double speed) =>
        Math.Abs(speed - 0.25) < 1e-6 ? "¼× speed"
        : Math.Abs(speed - 0.5) < 1e-6 ? "½× speed"
        : Math.Abs(speed - 1) < 1e-6 ? "1× (recorded pace)"
        : string.Create(Inv, $"{speed:0.##}× speed");

    static string RunSummary(ObservatoryHub hub, double now)
    {
        if (hub.Server.IsReplay && hub.Lanes.Count == 0) return "before the recorded run";
        if (hub.BatchId == 0) return "no run yet";
        double t = (hub.BatchFinishedAt ?? now) - hub.BatchStartedAt;
        string state = hub.BatchRunning ? "running" : "finished";
        string trace = !hub.BatchRunning && hub.LastTracePath is { } p ? " · trace " + Path.GetFileName(p) : "";
        // A replay's runs are numbered by the page, not by the recording: just say it is the recorded one.
        string run = hub.Server.IsReplay ? "recorded run" : string.Create(Inv, $"run {hub.BatchId}");
        return string.Create(Inv, $"{run} · {hub.Lanes.Count} agent{(hub.Lanes.Count == 1 ? "" : "s")} · {state} {t:0.0} s{trace}");
    }

    void DrawTitles(SKCanvas c, ObservatoryLayout L)
    {
        float y = L.Banner.Bottom + 20f;
        _t.Draw(c, "AGENT PROCESS", L.Left.Left, y, _fTitle, Palette.Nv);
        _t.DrawFit(c, "A scripted demo agent: the same plan → tool → answer loop every run, so runs compare.", L.Left.Left, y + 17f, L.Left.Width, _fSmall, Palette.Soft);
        _t.Draw(c, "INFERENCE STACK", L.Stack.Left, y, _fTitle, Palette.Nv);
        _t.DrawFit(c, "what the server does with those requests", L.Stack.Left + _t.Measure("INFERENCE STACK", _fTitle) + 10f, y, L.Stack.Width * 0.5f, _fSmall, Palette.Dim);

        // Legend: one marker per particle kind. Short labels when the long ones don't fit; never past the edge.
        float lx = L.Stack.Left, ly = y + 17f;
        float longW = 0;
        foreach (var it in LegendItems) longW += LegendWidth(it.Long, it.Shape);
        bool shortLabels = longW > L.Stack.Width;
        foreach (var it in LegendItems)
        {
            string text = shortLabels ? it.Short : it.Long;
            if (lx + LegendWidth(text, it.Shape) - 14f > L.Stack.Right) break;
            lx = Legend(c, lx, ly, it.Color, text, it.Shape);
        }
    }

    static readonly (SKColor Color, string Long, string Short, int Shape)[] LegendItems =
    [
        (Palette.S2, "prompt ↓ (queue, prefill)", "prompt ↓", 0),
        (Palette.S1, "tokens ↑ (decode)", "tokens ↑", 0),
        (Palette.G, "prefix-cache reuse", "cache reuse", 1),
        (Palette.External, "other clients", "others", 0),
        (Palette.G, "GPU work per step", "GPU work", 2),
    ];

    float LegendWidth(string text, int shape) => (shape == 1 ? 16f : shape == 2 ? 9f : 12f) + _t.Measure(text, _fSmall) + 14f;

    float Legend(SKCanvas c, float x, float y, SKColor color, string text, int shape)
    {
        float cy = y - 4f;
        switch (shape)
        {
            case 1:
                _dash.Color = color; _dash.PathEffect = null; _dash.StrokeWidth = 2f;
                _path.Reset(); _path.MoveTo(x, cy + 3); _path.QuadTo(x + 6, cy - 6, x + 12, cy + 3);
                c.DrawPath(_path, _dash);
                x += 16f;
                break;
            case 2:
                _fill.Color = color.WithAlpha(200);
                c.DrawCircle(x + 3, cy, 2.2f, _fill);
                x += 9f;
                break;
            default:
                _fill.Color = color;
                c.DrawCircle(x + 4, cy, 4f, _fill);
                x += 12f;
                break;
        }
        return x + _t.Draw(c, text, x, y, _fSmall, Palette.Soft) + 14f;
    }

    // ---- left: lanes ---------------------------------------------------------------------------

    void DrawLanes(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now)
    {
        var hub = s.Hub;
        float x0 = L.Left.Left;
        float hy = L.LanesArea.Top + 12f;
        _t.Draw(c, "agent", x0 + 6, hy, _fTiny, Palette.Dim);
        _t.Draw(c, "step", L.StepX, hy, _fTiny, Palette.Dim);
        float statusX = L.StateX;
        float stateW = _t.Draw(c, "state", statusX, hy, _fTiny, Palette.Dim);
        if (L.TextBox.IsEmpty)
        {
            // The window is too small for the live transcript: say so where the eye already is.
            float nx = statusX + stateW + 10, room = L.GanttLeft - 10 - nx;
            string note = _t.Measure("(transcript hidden: small window)", _fTiny) <= room ? "(transcript hidden: small window)" : "(transcript hidden)";
            if (_t.Measure(note, _fTiny) <= room) _t.Draw(c, note, nx, hy, _fTiny, Palette.Dim);
        }
        double t0 = hub.BatchStartedAt, span = NiceSpan(((hub.BatchFinishedAt ?? now) - t0));
        _t.Draw(c, "timeline", L.GanttLeft, hy, _fTiny, Palette.Dim);
        _t.Draw(c, string.Create(Inv, $"{span:0.#} s"), L.GanttRight, hy, _fTiny, Palette.Dim, SKTextAlign.Right);

        if (_laneCount == 0)
        {
            var r = L.RowOf(0);
            _fill.Color = Palette.Panel;
            c.DrawRoundRect(r, 5, 5, _fill);
            _t.DrawFit(c, "No agents yet: choose 1, 4 or 16 and press Run agents.", x0 + 10, r.MidY + 4, r.Width - 20, _fSmall, Palette.Soft);
            return;
        }

        int sel = Math.Clamp(s.SelectedAgent, 0, _laneCount - 1);
        float fs = L.LaneH < 24 ? 10.5f : 11.5f;
        var font = L.LaneH < 24 ? _fTiny : _fSmall;
        double pause = hub.ToolPause.TotalSeconds;
        int shown = Math.Min(_laneCount, L.LaneRects.Length);
        for (int i = 0; i < shown; i++)
        {
            var lv = _lanes[i];
            var r = L.LaneRects[i];
            var rr = new SKRect(r.Left, r.Top + 1, r.Right, r.Bottom - 1);
            _fill.Color = i == sel ? Palette.CardHi : (i % 2 == 0 ? Palette.Card : Palette.Panel);
            c.DrawRoundRect(rr, 4, 4, _fill);
            if (i == sel) { _fill.Color = Palette.Nv; c.DrawRoundRect(new SKRect(rr.Left, rr.Top, rr.Left + 3, rr.Bottom), 1.5f, 1.5f, _fill); }
            float cy = r.MidY;
            float base_ = cy + fs * 0.36f;
            _t.Draw(c, "A" + (i + 1).ToString(Inv), x0 + 8, base_, i == sel ? _fSmallBold : font, Palette.Ink);

            // step chips: all three, or (a narrow column) only the current step
            float cx = L.StepX;
            float chipH = MathF.Min(L.LaneH - (L.LaneH < 18 ? 2f : 6f), 16f);
            for (int k = 0; k < 3; k++)
            {
                var step = (AgentStep)k;
                bool current = lv.Step == step && lv.Status is LaneStatus.WaitingFirstToken or LaneStatus.Streaming or LaneStatus.RunningTool;
                if (L.CompactLanes && lv.Step != step) continue;
                string name = k == 0 ? "plan" : k == 1 ? "tool" : "answer";
                float w = _t.Measure(name, _fTiny) + 10f;
                bool done = (int)lv.Step > k || lv.Status == LaneStatus.Done;
                var chip = new SKRect(cx, cy - chipH / 2, cx + w, cy + chipH / 2);
                if (current)
                {
                    var col = StepColor(lv.Status);
                    _fill.Color = col.WithAlpha(70);
                    c.DrawRoundRect(chip, chipH / 2, chipH / 2, _fill);
                    _stroke.Color = col; _stroke.StrokeWidth = 1f;
                    c.DrawRoundRect(chip, chipH / 2, chipH / 2, _stroke);
                }
                _t.Draw(c, name, cx + 5, cy + 3.6f, _fTiny, current ? Palette.Ink : done ? Palette.Soft : Palette.Dim);
                cx += w + 3f;
            }

            // state: an icon and a label, never colour alone; with two replicas, where its call went
            var (label, color) = StatusText(lv, now, pause);
            float room = L.GanttLeft - statusX - 20;
            if (L.Replicas > 1 && lv.Replica is int rp && lv.Status is LaneStatus.WaitingFirstToken or LaneStatus.Streaming)
            {
                string brief = StatusText(lv, now, pause, brief: true).Item1;
                label = FirstFit(room, font, string.Create(Inv, $"{label} · replica {rp + 1}"), string.Create(Inv, $"{brief} · replica {rp + 1}"),
                    string.Create(Inv, $"{brief} · R{rp + 1}"), brief);
            }
            if (_t.Measure(label, font) > room) label = StatusText(lv, now, pause, brief: true).Item1;
            Icon(c, lv.Status, statusX + 5, cy, 9f, color);
            _t.DrawFit(c, label, statusX + 14, base_, room, font, color);

            DrawGantt(c, i, lv, L, cy, t0, span, now);

            // port where the lane meets the bus
            float flash = i < s.LaneFlash.Length ? s.LaneFlash[i] : 0;
            _fill.Color = MathUtil.MixOklab(Palette.Outline, Palette.S1, flash);
            c.DrawCircle(L.Left.Right, cy, 2.5f + flash * 1.5f, _fill);
        }
        if (_laneCount > shown && !L.MoreRow.IsEmpty) DrawMoreRow(c, s, L, shown);
    }

    /// <summary>The lanes that don't fit share one row: how many, and what they are doing.</summary>
    void DrawMoreRow(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, int first)
    {
        var r = L.MoreRow;
        var rr = new SKRect(r.Left, r.Top + 1, r.Right, r.Bottom - 1);
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(rr, 4, 4, _fill);
        int waiting = 0, streaming = 0, tool = 0, done = 0, other = 0;
        for (int i = first; i < _laneCount; i++)
            switch (_lanes[i].Status)
            {
                case LaneStatus.WaitingFirstToken: waiting++; break;
                case LaneStatus.Streaming: streaming++; break;
                case LaneStatus.RunningTool: tool++; break;
                case LaneStatus.Done: done++; break;
                default: other++; break;
            }
        var parts = new List<string>();
        if (waiting > 0) parts.Add(waiting.ToString(Inv) + " waiting");
        if (streaming > 0) parts.Add(streaming.ToString(Inv) + " streaming");
        if (tool > 0) parts.Add(tool.ToString(Inv) + " in the tool");
        if (done > 0) parts.Add(done.ToString(Inv) + " done");
        if (other > 0) parts.Add(other.ToString(Inv) + " stopped");
        string text = string.Create(Inv, $"+{_laneCount - first} more (A{first + 1}–A{_laneCount}): ") + string.Join(", ", parts);
        _t.DrawFit(c, text, r.Left + 8, r.MidY + 3.8f, r.Width - 16, _fTiny, Palette.Soft);
        float flash = 0;
        for (int i = first; i < _laneCount && i < s.LaneFlash.Length; i++) flash = MathF.Max(flash, s.LaneFlash[i]);
        _fill.Color = MathUtil.MixOklab(Palette.Outline, Palette.S1, flash);
        c.DrawCircle(L.Left.Right, r.MidY, 2.5f + flash * 1.5f, _fill);
    }

    static double NiceSpan(double seconds)
    {
        double[] nice = [2, 3, 5, 8, 10, 15, 20, 30, 45, 60, 90, 120, 180, 300, 600];
        foreach (var n in nice) if (seconds <= n * 0.97) return n;
        return Math.Ceiling(seconds / 60) * 60;
    }

    void DrawGantt(SKCanvas c, int lane, LaneView lv, ObservatoryLayout L, float cy, double t0, double span, double now)
    {
        float left = L.GanttLeft, right = L.GanttRight;
        float h = MathF.Min(10f, L.LaneH * 0.42f);
        var track = new SKRect(left, cy - h / 2, right, cy + h / 2);
        _fill.Color = Palette.Bg;
        c.DrawRoundRect(track, 2, 2, _fill);
        float X(double t) => left + (float)Math.Clamp((t - t0) / span, 0, 1) * (right - left);
        void Seg(double a, double b, SKColor col)
        {
            float xa = X(a), xb = MathF.Max(X(b), xa + 1.5f);
            _fill.Color = col;
            c.DrawRect(new SKRect(xa, track.Top, xb, track.Bottom), _fill);
        }
        foreach (var sp in _spans[lane])
        {
            Seg(sp.Start, sp.End, sp.Cut ? KindColor(sp.Kind).WithAlpha(130) : KindColor(sp.Kind));
            if (sp.Cut) CutMark(c, MathF.Max(X(sp.End), X(sp.Start) + 1.5f), track.Top - 1, track.Bottom + 1);
        }
        switch (lv.Status)
        {
            case LaneStatus.WaitingFirstToken: Seg(lv.CallStartedAt, now, Palette.S2); break;
            case LaneStatus.Streaming: Seg(lv.CallStartedAt, lv.FirstTokenAt ?? now, Palette.S2); Seg(lv.FirstTokenAt ?? now, now, Palette.S1); break;
            case LaneStatus.RunningTool: Seg(lv.ToolStartedAt ?? now, now, Palette.S3); break;
        }
    }

    static SKColor KindColor(SpanKind k) => k switch { SpanKind.QueuePrefill => Palette.S2, SpanKind.Decode => Palette.S1, _ => Palette.S3 };

    /// <summary>Where a span was cut short (stopped, or the server went away): a bright tick at its end.</summary>
    void CutMark(SKCanvas c, float x, float top, float bottom)
    {
        _stroke.Color = Palette.Ink; _stroke.StrokeWidth = 1.5f;
        c.DrawLine(x, top, x, bottom, _stroke);
    }

    static SKColor StepColor(LaneStatus st) => st switch
    {
        LaneStatus.WaitingFirstToken => Palette.S2,
        LaneStatus.Streaming => Palette.S1,
        LaneStatus.RunningTool => Palette.S3,
        _ => Palette.Line,
    };

    /// <param name="pause">The demo agent's fixed tool pause, seconds.</param>
    /// <param name="brief">The short form, for a narrow state column.</param>
    static (string, SKColor) StatusText(LaneView lv, double now, double pause, bool brief = false) => lv.Status switch
    {
        LaneStatus.WaitingFirstToken => (string.Create(Inv, $"{(brief ? "waiting" : "waiting 1st token")} · {Secs(now - lv.CallStartedAt)}"), SKColor.Parse("#f29a6a")),
        LaneStatus.Streaming => (brief ? string.Create(Inv, $"{lv.CallTokens} tok") : string.Create(Inv, $"streaming · {lv.CallTokens} tok"), SKColor.Parse("#6fb0f5")),
        LaneStatus.RunningTool => (brief
            ? string.Create(Inv, $"tool pause · {Secs(now - (lv.ToolStartedAt ?? now))}")
            : string.Create(Inv, $"tool ({Secs(pause)} demo pause) · {Secs(now - (lv.ToolStartedAt ?? now))}"), SKColor.Parse("#3fd0b0")),
        LaneStatus.Done => (string.Create(Inv, $"done in {Secs((lv.FinishedAt ?? now) - lv.StartedAt)}"), Palette.GoodText),
        LaneStatus.Failed => ("failed: " + (lv.Error ?? "error"), Palette.CriticalText),
        LaneStatus.Stopped => ("stopped", Palette.Soft),
        _ => ("starting", Palette.Dim),
    };

    static string Secs(double s) => s < 1 ? string.Create(Inv, $"{s * 1000:0} ms") : string.Create(Inv, $"{s:0.0} s");

    static string Ms(double s) => s < 1 ? string.Create(Inv, $"{s * 1000:0} ms") : string.Create(Inv, $"{s:0.00} s");

    void Icon(SKCanvas c, LaneStatus st, float cx, float cy, float size, SKColor color)
    {
        float r = size / 2;
        _stroke.Color = color; _stroke.StrokeWidth = 1.4f;
        _fill.Color = color;
        _path.Reset();
        switch (st)
        {
            case LaneStatus.WaitingFirstToken:   // a clock
                c.DrawCircle(cx, cy, r, _stroke);
                c.DrawLine(cx, cy, cx, cy - r * 0.6f, _stroke);
                c.DrawLine(cx, cy, cx + r * 0.45f, cy, _stroke);
                break;
            case LaneStatus.Streaming:           // play
                _path.MoveTo(cx - r * 0.6f, cy - r); _path.LineTo(cx + r, cy); _path.LineTo(cx - r * 0.6f, cy + r); _path.Close();
                c.DrawPath(_path, _fill);
                break;
            case LaneStatus.RunningTool:         // a wrench-like gear: ring with spokes
                c.DrawCircle(cx, cy, r * 0.55f, _stroke);
                for (int k = 0; k < 6; k++)
                {
                    float a = k * MathF.PI / 3f;
                    c.DrawLine(cx + MathF.Cos(a) * r * 0.62f, cy + MathF.Sin(a) * r * 0.62f, cx + MathF.Cos(a) * r, cy + MathF.Sin(a) * r, _stroke);
                }
                break;
            case LaneStatus.Done:                // check
                _path.MoveTo(cx - r, cy); _path.LineTo(cx - r * 0.25f, cy + r * 0.7f); _path.LineTo(cx + r, cy - r * 0.7f);
                _stroke.StrokeWidth = 1.8f;
                c.DrawPath(_path, _stroke);
                break;
            case LaneStatus.Failed:              // cross
                _stroke.StrokeWidth = 1.8f;
                c.DrawLine(cx - r * 0.8f, cy - r * 0.8f, cx + r * 0.8f, cy + r * 0.8f, _stroke);
                c.DrawLine(cx - r * 0.8f, cy + r * 0.8f, cx + r * 0.8f, cy - r * 0.8f, _stroke);
                break;
            case LaneStatus.Stopped:             // square
                c.DrawRect(new SKRect(cx - r * 0.7f, cy - r * 0.7f, cx + r * 0.7f, cy + r * 0.7f), _fill);
                break;
            default:
                c.DrawCircle(cx, cy, r * 0.35f, _fill);
                break;
        }
    }

    // ---- left: transcript, waterfall, split ------------------------------------------------------

    void DrawTranscript(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var box = L.TextBox;
        if (box.IsEmpty || box.Height < 30) return;   // too small a window: the waterfall says so
        _fill.Color = Palette.Code;
        c.DrawRoundRect(box, 8, 8, _fill);
        _stroke.Color = Palette.Line; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(box, 8, 8, _stroke);
        float x = box.Left + 12, y = box.Top + 18;
        if (_laneCount == 0)
        {
            _t.Draw(c, "What happens when you press Run agents", x, y, _fSmallBold, Palette.Ink);
            string help = "Each agent plans (up to 80 tokens), runs a local tool (a KV-cache and decode-floor calculation), then answers with the tool result (up to 160 tokens). " +
                          "Every call starts with the same ~1,200-token system prompt, so from the second call on the server reuses those KV blocks from its prefix cache. " +
                          "With 16 agents the batch grows and the queue appears: watch the waiting queue, the batch slots and the KV cache fill.";
            DrawWrapped(c, help, x, y + 18, box.Width - 24, box.Bottom - 8, _fSmall, Palette.Soft, 15f, fromEnd: false);
            return;
        }
        int sel = Math.Clamp(s.SelectedAgent, 0, _laneCount - 1);
        var lv = _lanes[sel];
        var (label, color) = StatusText(lv, s.Hub.Now, s.Hub.ToolPause.TotalSeconds);
        string step = lv.Step.ToString().ToLowerInvariant();
        float w = _t.Draw(c, string.Create(Inv, $"A{sel + 1} · {step} · "), x, y, _fSmallBold, Palette.Ink);
        // The hint gives way to the status: long hint, short hint, or none.
        float room = box.Width - 24 - w;
        float labelW = _t.Measure(label, _fSmall);
        string hint = "click a lane to follow another agent";
        if (labelW + 12 + _t.Measure(hint, _fTiny) > room) hint = "click a lane to follow";
        if (labelW + 12 + _t.Measure(hint, _fTiny) > room) hint = "";
        float hintW = hint.Length > 0 ? _t.Measure(hint, _fTiny) + 12 : 0;
        _t.DrawFit(c, label, x + w, y, room - hintW, _fSmall, color);
        if (hint.Length > 0) _t.Draw(c, hint, box.Right - 12, y, _fTiny, Palette.Dim, SKTextAlign.Right);
        DrawWrapped(c, _transcript, x, y + 19, box.Width - 24, box.Bottom - 8, _fMono, Palette.CodeInk, 15f, fromEnd: true);
    }

    void DrawWrapped(SKCanvas c, string text, float x, float y, float width, float bottom, SKFont font, SKColor color, float lineH, bool fromEnd)
    {
        int slot = fromEnd ? 0 : 1;
        var cache = _wraps[slot];
        if (!ReferenceEquals(text, cache.Text) || MathF.Abs(width - cache.Width) > 0.5f)
            _wraps[slot] = cache = (text, width, TextDrawer.Wrap(text, font, width));
        var _wrapped = cache.Lines;
        int fit = Math.Max(1, (int)((bottom - y + lineH * 0.7f) / lineH));
        int start = fromEnd ? Math.Max(0, _wrapped.Count - fit) : 0;
        for (int i = start; i < _wrapped.Count && i < start + fit; i++)
        {
            string line = _wrapped[i];
            float lx = x;
            foreach (var (marker, mcol) in Markers)
            {
                if (!line.StartsWith(marker, StringComparison.Ordinal)) continue;
                lx += _t.Draw(c, marker, lx, y, font, mcol);
                line = line[marker.Length..];
                break;
            }
            _t.Draw(c, line, lx, y, font, color);
            y += lineH;
        }
    }

    static readonly (string, SKColor)[] Markers = [("PLAN  ", Palette.S1), ("TOOL  ", Palette.S3), ("ANSWER  ", Palette.S1)];

    void DrawWaterfall(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now)
    {
        var r = L.Waterfall;
        bool compact = L.CompactPanels;
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(r, 8, 8, _fill);
        float x = r.Left + 12, y = r.Top + (compact ? 14 : 16);
        int sel = _laneCount == 0 ? -1 : Math.Clamp(s.SelectedAgent, 0, _laneCount - 1);
        string title = sel < 0 ? "Spans of one run" : string.Create(Inv, $"A{sel + 1}: spans of this run");
        float titleW = _t.Draw(c, title, x, y, _fSmallBold, Palette.Ink);
        // The TTFT here is the client's: from sending the request to its first streamed token.
        float room = r.Width - 24 - titleW - 12;
        string ttftName = LegendRightWidth("client TTFT (queue + prefill + HTTP)") + LegendRightWidth("decode") + LegendRightWidth("tool") <= room
            ? "client TTFT (queue + prefill + HTTP)" : "TTFT (client)";
        if (LegendRightWidth(ttftName) + LegendRightWidth("decode") + LegendRightWidth("tool") <= room)
        {
            float lx = r.Right - 12;
            lx = LegendRight(c, lx, y, Palette.S3, "tool");
            lx = LegendRight(c, lx, y, Palette.S1, "decode");
            LegendRight(c, lx, y, Palette.S2, ttftName);
        }

        float labelW = 52f, barL = r.Left + 12 + labelW, barR = r.Right - 12;
        float rowTop = compact ? 21f : 28f, pitch = compact ? 13f : 17f, barH = compact ? 10f : 12f, textDy = compact ? 8.2f : 9.5f;
        string[] rows = ["plan", "tool", "answer"];
        double t0 = sel >= 0 ? _lanes[sel].StartedAt : now;
        double t1 = sel >= 0 ? (_lanes[sel].FinishedAt ?? now) : now + 1;
        double span = Math.Max(1.0, t1 - t0);
        double pause = s.Hub.ToolPause.TotalSeconds;
        float X(double t) => barL + (float)Math.Clamp((t - t0) / span, 0, 1) * (barR - barL);
        for (int k = 0; k < 3; k++)
        {
            float ry = r.Top + rowTop + k * pitch;
            _t.Draw(c, rows[k], x, ry + textDy, _fTiny, Palette.Soft);
            _fill.Color = Palette.Bg;
            c.DrawRoundRect(new SKRect(barL, ry, barR, ry + barH), 2, 2, _fill);
            if (sel < 0) continue;
            var step = (AgentStep)k;
            float rowL = float.MaxValue, rowR = float.MinValue;
            string summary = "", brief = "";
            void Seg(double a, double b, SKColor col, bool cut = false)
            {
                float xa = X(a), xb = MathF.Max(X(b), xa + 2f);
                _fill.Color = cut ? col.WithAlpha(130) : col;
                c.DrawRoundRect(new SKRect(xa, ry, xb, ry + barH), 2, 2, _fill);
                if (cut) CutMark(c, xb, ry - 1, ry + barH + 1);
                rowL = MathF.Min(rowL, xa); rowR = MathF.Max(rowR, xb);
            }
            foreach (var sp in _spans[sel])
            {
                if (sp.Step != step) continue;
                Seg(sp.Start, sp.End, KindColor(sp.Kind), sp.Cut);
                string cut = sp.Cut ? " (cut)" : "";
                string part = sp.Kind switch
                {
                    SpanKind.QueuePrefill => "TTFT " + Ms(sp.Duration) + cut + (sp.CachedTokens is int ct && ct > 0 ? string.Create(Inv, $" ({ct:#,0} cached)") : ""),
                    SpanKind.Decode => (sp.Tokens > 1 ? string.Create(Inv, $"{sp.Tokens} tok at {sp.Duration * 1000 / (sp.Tokens - 1):0.0} ms/tok") : $"{sp.Tokens} tok") + cut,
                    _ => sp.Cut ? "tool pause cut at " + Ms(sp.Duration) : "tool · " + Secs(pause) + " demo pause",
                };
                summary = summary.Length == 0 ? part : summary + " · " + part;
                string shortPart = sp.Kind switch { SpanKind.QueuePrefill => "TTFT " + Ms(sp.Duration), SpanKind.Decode => $"{sp.Tokens} tok", _ => Ms(sp.Duration) + " demo pause" } + cut;
                brief = brief.Length == 0 ? shortPart : brief + " · " + shortPart;
            }
            var lv = _lanes[sel];
            if (lv.Step == step)
            {
                if (lv.Status == LaneStatus.WaitingFirstToken) { Seg(lv.CallStartedAt, now, Palette.S2); summary = "waiting for the first token…"; brief = "waiting…"; }
                else if (lv.Status == LaneStatus.Streaming)
                {
                    Seg(lv.CallStartedAt, lv.FirstTokenAt ?? now, Palette.S2);
                    Seg(lv.FirstTokenAt ?? now, now, Palette.S1);
                    string ttft = "TTFT " + Ms((lv.FirstTokenAt ?? now) - lv.CallStartedAt);
                    summary = ttft + " · " + lv.CallTokens + " tok so far";
                    brief = ttft + " · " + lv.CallTokens + " tok";
                }
                else if (lv.Status == LaneStatus.RunningTool) { Seg(lv.ToolStartedAt ?? now, now, Palette.S3); summary = "tool step: a " + Secs(pause) + " demo pause…"; brief = "demo pause…"; }
            }
            if (summary.Length > 0 && rowR > rowL)
            {
                bool placed = false;
                foreach (var text in brief.Length > 0 ? new[] { summary, brief } : [summary])
                {
                    float tw = _t.Measure(text, _fTiny);
                    if (rowR + 6 + tw <= barR) { _t.Draw(c, text, rowR + 6, ry + textDy, _fTiny, Palette.Soft); placed = true; break; }
                    if (rowL - 6 - tw >= barL) { _t.Draw(c, text, rowL - 6, ry + textDy, _fTiny, Palette.Soft, SKTextAlign.Right); placed = true; break; }
                }
                string inside = brief.Length > 0 ? brief : summary;
                if (!placed && _t.Measure(inside, _fTiny) <= rowR - rowL - 8) _t.Draw(c, inside, rowL + 4, ry + textDy, _fTiny, Palette.Bg);
            }
        }
        if (compact) return;    // no room for the time axis
        float ay = r.Bottom - 6;
        _t.Draw(c, "0", barL, ay, _fTiny, Palette.Dim);
        _t.Draw(c, sel < 0 ? "time" : string.Create(Inv, $"{span:0.00} s since the agent started"), barR, ay, _fTiny, Palette.Dim, SKTextAlign.Right);
    }

    float LegendRightWidth(string text) => _t.Measure(text, _fTiny) + 22f;

    float LegendRight(SKCanvas c, float right, float y, SKColor color, string text)
    {
        float w = _t.Measure(text, _fTiny);
        _t.Draw(c, text, right, y, _fTiny, Palette.Soft, SKTextAlign.Right);
        _fill.Color = color;
        c.DrawRect(new SKRect(right - w - 12, y - 8, right - w - 4, y), _fill);
        return right - w - 22;
    }

    void DrawSplit(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now)
    {
        var r = L.Split;
        bool compact = L.CompactPanels;
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(r, 8, 8, _fill);
        // While AIPerf benchmarks this server, the panel puts its view beside the server's.
        if (s.Hub.Aiperf is { } ap && s.Hub.CompareAiperf() is { } cmp) { DrawClientVsServer(c, r, compact, ap, cmp); return; }
        double qp = 0, dec = 0, tool = 0;
        for (int i = 0; i < _laneCount; i++)
        {
            foreach (var sp in _spans[i])
            {
                if (sp.Kind == SpanKind.QueuePrefill) qp += sp.Duration; else if (sp.Kind == SpanKind.Decode) dec += sp.Duration; else tool += sp.Duration;
            }
            var lv = _lanes[i];
            if (lv.Status == LaneStatus.WaitingFirstToken) qp += now - lv.CallStartedAt;
            else if (lv.Status == LaneStatus.Streaming) { qp += (lv.FirstTokenAt ?? now) - lv.CallStartedAt; dec += now - (lv.FirstTokenAt ?? now); }
            else if (lv.Status == LaneStatus.RunningTool) tool += now - (lv.ToolStartedAt ?? now);
        }
        double total = qp + dec + tool;
        float x = r.Left + 12, y = r.Top + (compact ? 14 : 16);
        string title = _laneCount <= 1 ? "Where the agent's time went" : string.Create(Inv, $"Where the agents' time went (all {_laneCount}, summed)");
        if (_t.Measure(title, _fSmallBold) > r.Width - 24) title = _laneCount <= 1 ? "Where the time went" : string.Create(Inv, $"Where the time went ({_laneCount} agents)");
        _t.DrawFit(c, title, x, y, r.Width - 24, _fSmallBold, Palette.Ink);
        var bar = compact ? new SKRect(x, r.Top + 20, r.Right - 12, r.Top + 33) : new SKRect(x, r.Top + 24, r.Right - 12, r.Top + 38);
        float legendY = compact ? r.Top + 47 : r.Top + 54;
        _fill.Color = Palette.Bg;
        c.DrawRoundRect(bar, 3, 3, _fill);
        if (total <= 1e-6)
        {
            _t.Draw(c, "nothing measured yet", x, legendY, _fTiny, Palette.Dim);
            return;
        }
        float bx = bar.Left;
        (double v, SKColor col, string name)[] parts = [(qp, Palette.S2, "queue + prefill"), (dec, Palette.S1, "decode"), (tool, Palette.S3, "tool")];
        foreach (var (v, col, _) in parts)
        {
            float w = (float)(v / total) * bar.Width;
            if (w <= 0) continue;
            _fill.Color = col;
            c.DrawRect(new SKRect(bx, bar.Top, bx + w, bar.Bottom), _fill);
            string pct = string.Create(Inv, $"{v / total * 100:0}%");
            if (_t.Measure(pct, _fTiny) + 6 < w) _t.Draw(c, pct, bx + w / 2, bar.Bottom - (compact ? 3f : 3.5f), _fTiny, Palette.Bg, SKTextAlign.Center);
            bx += w;
        }
        // The tool's time is the demo agent's fixed pause, not measured work: the legend says so.
        string pause = Secs(s.Hub.ToolPause.TotalSeconds);
        string[] names = ["queue + prefill", "decode", "tool (" + pause + " demo pause)"];
        float need = 0;
        for (int i = 0; i < 3; i++) need += 12 + _t.Measure(string.Create(Inv, $"{names[i]} {parts[i].v:0.0} s"), _fTiny) + 16;
        if (need > r.Width - 12) names[2] = "tool pause";
        float lx = x, ly = legendY;
        for (int i = 0; i < 3; i++)
        {
            string text = string.Create(Inv, $"{names[i]} {parts[i].v:0.0} s");
            if (lx + 12 + _t.Measure(text, _fTiny) > r.Right - 8) break;
            _fill.Color = parts[i].col;
            c.DrawRect(new SKRect(lx, ly - 8, lx + 8, ly), _fill);
            lx += 12 + _t.Draw(c, text, lx + 12, ly, _fTiny, Palette.Soft) + 16;
        }
        if (compact) return;    // no room for the insight line
        string insight = dec >= qp && dec >= tool ? FirstFit(r.Width - 24, _fTiny, "Decode dominates: one token per step, each step reads all the weights.", "Decode dominates: one token per step.")
            : qp >= tool ? FirstFit(r.Width - 24, _fTiny, "Most time is before the first token: waiting in the queue or prefill.", "Most time is before the first token: queue or prefill.")
            : FirstFit(r.Width - 24, _fTiny, $"The tool wins only because its step is a fixed {pause} demo pause, standing in for a real tool call.",
                $"The tool wins only because it is a fixed {pause} demo pause.");
        _t.DrawFit(c, insight, x, r.Top + 69, r.Width - 24, _fTiny, Palette.Dim);
    }

    /// <summary>"simulated AIPerf · concurrency 8 · 62 % · 356 tok/s · 2 errors": the run in one line.</summary>
    static string AiperfLine(AiperfSnapshot ap)
    {
        var parts = new List<string> { ap.Name };
        if (ap.Concurrency is int n) parts.Add(string.Create(Inv, $"concurrency {n}"));
        else if (ap.RequestRate is double rate) parts.Add(string.Create(Inv, $"{rate:0.#} requests/s"));
        if (!ap.Profiling) parts.Add("warming up (not counted)");
        else if (ap.Percent is double p) parts.Add(string.Create(Inv, $"{p:0} %"));
        if (ap.OutputTokensPerSecond is double t) parts.Add(string.Create(Inv, $"{t:#,0} tok/s"));
        if (ap.Errors > 0) parts.Add(string.Create(Inv, $"{ap.Errors} error{(ap.Errors == 1 ? "" : "s")}"));
        return string.Join(" · ", parts);
    }

    static string AiperfBrief(AiperfSnapshot ap) =>
        ap.Name + (ap.Concurrency is int n ? string.Create(Inv, $" · c{n}") : "")
        + (!ap.Profiling ? " · warmup" : ap.Percent is double p ? string.Create(Inv, $" · {p:0} %") : "");

    /// <summary>
    /// The same requests from both ends, since Observe found the run: AIPerf's TTFT, ITL, throughput and prompt length
    /// beside the server's, and a line on the biggest difference and what causes it.
    /// </summary>
    void DrawClientVsServer(SKCanvas c, SKRect r, bool compact, AiperfSnapshot ap, AiperfComparison cmp)
    {
        float x = r.Left + 12, right = r.Right - 12, w = right - x, y = r.Top + (compact ? 14 : 16);
        string since = cmp.Seconds >= 1 ? string.Create(Inv, $"last {cmp.Seconds:0} s") : "just found";
        float sinceW = _t.Measure(since, _fTiny);
        string title = FirstFit(w - sinceW - 10, _fSmallBold, $"Two views of the same requests: {ap.Name} (client) | server",
            $"{ap.Name} (client) | server", "client | server");
        _t.DrawFit(c, title, x, y, w - sinceW - 10, _fSmallBold, Palette.Ink);
        _t.Draw(c, since, right, y, _fTiny, Palette.Dim, SKTextAlign.Right);

        static string V(double? v, string fmt) => v is double d && double.IsFinite(d) ? d.ToString(fmt, Inv) : "–";
        (string Label, string Value)[] cells =
        [
            ("TTFT mean", $"{V(cmp.ClientTtftMs, "0")} | {V(cmp.ServerTtftMs, "0")} ms"),
            ("ITL mean", $"{V(cmp.ClientItlMs, "0.0")} | {V(cmp.ServerItlMs, "0.0")} ms"),
            ("tokens/s out", $"{V(cmp.ClientTokensPerSecond, "#,0")} | {V(cmp.ServerTokensPerSecond, "#,0")}"),
            ("prompt tokens", $"{V(cmp.ClientPromptTokens, "#,0")} | {V(cmp.ServerPromptTokens, "#,0")}"),
        ];
        float colW = w / 2, row = compact ? 13f : 15f, y0 = r.Top + (compact ? 29 : 33);
        for (int i = 0; i < cells.Length; i++)
        {
            float cx = x + (i % 2) * colW, cy = y0 + (i / 2) * row;
            float lw = _t.Draw(c, cells[i].Label, cx, cy, _fTiny, Palette.Soft);
            _t.DrawFit(c, cells[i].Value, cx + lw + 8, cy, colW - lw - 16, _fTiny, Palette.Ink);
        }
        if (compact) return;
        double tg = cmp.TokensGapHeldPercent ?? 0, pg = cmp.PromptGap ?? 0, g = cmp.TtftGapMs ?? 0;
        string insight = cmp.Insight(ap) switch
        {
            AiperfInsight.AgentsShared => FirstFit(w, _fTiny, "Your agents use the server too, so its means mix their requests with AIPerf's: compare with the agents idle.",
                "The server's numbers include your agents' requests."),
            AiperfInsight.Waiting => FirstFit(w, _fTiny, "Waiting for a few rounds of requests to finish on both sides, so both means cover the same requests…",
                "Waiting for a few rounds of requests…"),
            AiperfInsight.Share => FirstFit(w, _fTiny, string.Create(Inv, $"The server generates {tg:0}% more than AIPerf receives: another client (your agents?) shares it."),
                string.Create(Inv, $"Server +{tg:0}% tok/s: another client shares it.")),
            AiperfInsight.Prompt => FirstFit(w, _fTiny, string.Create(Inv, $"The server counts {pg:+0;-0} prompt tokens per request: the chat template's role markers, or a tokenizer that isn't the model's."),
                string.Create(Inv, $"Server counts {pg:+0;-0} prompt tokens: chat template or tokenizer.")),
            AiperfInsight.NoNetwork => FirstFit(w, _fTiny, "The simulator has no network, so both views agree. On a real server AIPerf's TTFT is higher: network, HTTP, API server.",
                "No network in the simulator: both views agree."),
            AiperfInsight.TtftGap => FirstFit(w, _fTiny, string.Create(Inv, $"AIPerf waits {g:0} ms longer for a first token: the network, HTTP and the API server's work before the engine."),
                string.Create(Inv, $"+{g:0} ms TTFT outside the engine: network, HTTP, API server.")),
            AiperfInsight.TtftNotYet => FirstFit(w, _fTiny, "TTFT differs: the two sides don't cover the same requests yet (AIPerf counts a request when it ends).",
                "Not the same requests yet: give it a few seconds."),
            _ => "Waiting for requests to finish on both sides…",
        };
        _t.DrawFit(c, insight, x, r.Top + 69, w, _fTiny, Palette.Dim);
    }

    // ---- right: the stack ------------------------------------------------------------------------

    /// <summary>A layer that exists in the design but not on this server: the NIM wrapper, or Docker for a server not in a container.</summary>
    static bool Bypassed(string id, ServerInfo server) => id switch
    {
        StackLayers.Nim => !server.IsNim,
        StackLayers.Docker => !server.InContainer,
        _ => false,
    };

    /// <summary>Draw <paramref name="text"/> if it fits, else <paramref name="brief"/> (cut to fit if need be).</summary>
    void DrawEither(SKCanvas c, string text, string brief, float x, float y, float max, SKFont font, SKColor color)
        => _t.DrawFit(c, _t.Measure(text, font) <= max ? text : brief, x, y, max, font, color);

    /// <summary>The first of <paramref name="texts"/> (longest first) that fits; the last one, cut, if none does.</summary>
    string FirstFit(float max, SKFont font, params string[] texts)
    {
        foreach (var t in texts) if (_t.Measure(t, font) <= max) return t;
        return texts[^1];
    }

    void DrawStack(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var hub = s.Hub;
        var server = hub.Server;
        var m = hub.Metrics;
        var win = hub.Window;
        var ext = hub.External;
        // Simulated, or a replay of a session recorded in the simulator: the same labels.
        bool simulated = server.Source == ObservatoryMode.Simulated && !server.Connecting;
        for (int i = 0; i < 8; i++)
        {
            var layer = StackLayers.All[i];
            bool bypassed = Bypassed(layer.Id, server);
            var slab = L.Slabs[i];
            _slab.Draw(c, slab, s.Activity[i], bypassed, s.HoverLayer == i);
            var lz = L.LabelZones[i];
            bool roomy = slab.Height >= 36;
            float ny = slab.Top + (roomy ? 16f : slab.Height / 2 + 4);
            var lf = _fLabel;
            string label = layer.Label;
            if (_t.Measure(label, lf) > lz.Width) { lf = _fLabelSmall; if (_t.Measure(label, lf) > lz.Width) label = layer.ShortLabel; }
            _t.DrawFit(c, label, lz.Left, ny, lz.Width, lf, bypassed ? Palette.Soft : Palette.Ink);
            // The GPU slab's gauges need the role's line when the slab is short.
            bool role = roomy && (i != 7 || L.GpuInfoY >= slab.Top + 44f);
            if (role)
            {
                if (slab.Height >= 50 && _t.Measure(layer.Role, _fTiny) > lz.Width && i != 3 && i != 7)
                {
                    var lines = TextDrawer.Wrap(layer.Role, _fTiny, lz.Width);
                    for (int li = 0; li < Math.Min(2, lines.Count); li++) _t.DrawFit(c, lines[li], lz.Left, ny + 14f + li * 12.5f, lz.Width, _fTiny, Palette.Soft);
                }
                else _t.DrawFit(c, layer.Role, lz.Left, ny + 14f, lz.Width, _fTiny, Palette.Soft);
            }

            var cz = L.ContentZones[i];
            float tx = L.NoteX, tw = cz.Right - tx;
            bool thin = slab.Height < ObservatoryLayout.ThinSlab;
            float y1 = slab.Top + slab.Height * 0.42f, y2 = y1 + 14f, mid = slab.MidY + 4;
            switch (layer.Id)
            {
                case StackLayers.Client:
                {
                    int ours = hub.InFlight;
                    string a = ours > 0 ? $"{ours} agent request{(ours == 1 ? "" : "s")} in flight" : hub.BatchRunning ? "agents are between calls" : "idle";
                    string aBrief = ours > 0 ? $"{ours} in flight" : hub.BatchRunning ? "between calls" : "idle";
                    var col = ours > 0 ? Palette.G : Palette.Soft;
                    var ap = hub.Aiperf;
                    bool apHere = ap is not null && ap.Benchmarks(hub.Server.Model);
                    if (thin)
                    {
                        string more = apHere ? " · " + AiperfBrief(ap!) : ext.Active ? string.Create(Inv, $" · +{ext.InSystem} from another client") : "";
                        DrawEither(c, a + more, aBrief + (apHere ? " · " + ap!.Name : ext.Active ? string.Create(Inv, $" · +{ext.InSystem} other") : ""), tx, mid, tw, _fSmall, col);
                    }
                    else
                    {
                        DrawEither(c, a, aBrief, tx, y1, tw, _fSmall, col);
                        if (apHere)
                            DrawEither(c, "+ " + AiperfLine(ap!), "+ " + AiperfBrief(ap!), tx, y2, tw, _fTiny, ap!.Errors > 0 ? Palette.Warn : Palette.Ink2);
                        else if (ap is not null)
                            DrawEither(c, $"AIPerf is benchmarking another server ({ap.Model})", "AIPerf: another server", tx, y2, tw, _fTiny, Palette.Dim);
                        else if (ext.Active)
                            DrawEither(c, string.Create(Inv, $"+ {ext.InSystem} from another client (e.g. AIPerf) · {ext.TokensPerSecond:#,0} tok/s"),
                                string.Create(Inv, $"+ {ext.InSystem} from another client"), tx, y2, tw, _fTiny, Palette.Ink2);
                        else DrawEither(c, "no other clients seen", "no others", tx, y2, tw, _fTiny, Palette.Dim);
                    }
                    break;
                }
                case StackLayers.Api:
                {
                    int open = hub.InFlight + (ext.Active ? ext.InSystem : 0);
                    string tps = win?.GenerationTokensPerSecond is double g ? string.Create(Inv, $" · {g:#,0} tok/s out") : "";
                    string streams = $"{open} open stream{(open == 1 ? "" : "s")}{tps}", brief = $"{open} stream{(open == 1 ? "" : "s")}";
                    var col = open > 0 ? Palette.G : Palette.Soft;
                    if (thin) DrawEither(c, streams, brief, tx, mid, tw, _fSmall, col);
                    else
                    {
                        _t.DrawFit(c, "POST /v1/chat/completions  stream=true", tx, y1, tw, _fMonoSmall, Palette.Dim);
                        DrawEither(c, streams, brief, tx, y2, tw, _fTiny, col);
                    }
                    break;
                }
                case StackLayers.Nim:
                    if (bypassed)
                        _t.DrawFit(c, FirstFit(tw, _fSmall, simulated ? "bypassed: the simulator models plain vLLM" : $"bypassed: this server is plain {server.Kind}, not a NIM",
                            "bypassed: not a NIM", "bypassed"), tx, mid, tw, _fSmall, Palette.Soft);
                    else DrawEither(c, "NIM: profile picked at start · /v1/health/ready", "NIM: running", tx, mid, tw, _fSmall, Palette.G);
                    break;
                case StackLayers.Engine:
                {
                    float ly = slab.Top + 64f;
                    if (server.Connecting)
                    {
                        _t.DrawFit(c, "waiting for the server…", lz.Left, ly, lz.Width, _fSmall, Palette.Soft);
                        break;
                    }
                    if (server.Source == ObservatoryMode.Live && !server.Connected)
                    {
                        _t.DrawFit(c, "server not answering", lz.Left, ly, lz.Width, _fSmall, Palette.CriticalText);
                        break;
                    }
                    if (m is null)
                    {
                        _t.DrawFit(c, FirstFit(lz.Width, _fSmall, "server metrics not reported", "metrics not reported"), lz.Left, ly, lz.Width, _fSmall, Palette.Warn);
                        break;
                    }
                    double age = Math.Max(0, hub.Now - m.At);
                    // A replay shows what the server said then; its age is in recorded seconds too.
                    string says = server.IsReplay ? "server said" : "server says";
                    DrawEither(c, string.Create(Inv, $"{says} ({m.Path}, {age:0.0} s ago):"), string.Create(Inv, $"{says} ({age:0.0} s ago):"), lz.Left, ly - 16, lz.Width, _fTiny, Palette.Dim);
                    _t.DrawFit(c, string.Create(Inv, $"running {m.Running ?? 0:0} · waiting {m.Waiting ?? 0:0}"), lz.Left, ly, lz.Width, _fSmallBold, (m.Waiting ?? 0) > 0 ? Palette.Warn : Palette.G);
                    // ITL of this poll window only: an idle server has none, rather than an old value shown as current.
                    string itl = win?.ItlMean is double it ? string.Create(Inv, $" · ITL {it * 1000:0.0} ms") : "";
                    if (L.Replicas > 1 && m.Engines is { } engines && engines.Count >= L.Replicas)
                    {
                        // Each replica's cache and its prefix hits so far: what the router's policy changes.
                        for (int k = 0; k < L.Replicas; k++)
                        {
                            var e = engines[k];
                            string ekv = e.KvUsage is double u ? string.Create(Inv, $"KV {u * 100:0}%") : "KV ?";
                            string hit = e.PrefixHitRate is double h ? string.Create(Inv, $"hits {h * 100:0}%") : "no lookups yet";
                            _t.DrawFit(c, FirstFit(lz.Width, _fSmall, string.Create(Inv, $"replica {k + 1}: {ekv} · {hit}"), string.Create(Inv, $"R{k + 1}: {ekv} · {hit}"), string.Create(Inv, $"R{k + 1}: {hit}")),
                                lz.Left, ly + 15 + 15 * k, lz.Width, _fSmall, (e.KvUsage ?? 0) > 0.9 ? Palette.Warn : Palette.Soft);
                        }
                        float py = ly + 15 + 15 * L.Replicas;
                        string pre2 = m.Preemptions is double pp2 ? string.Create(Inv, $"preemptions {pp2:0}") : "preemptions not reported";
                        if (py <= slab.Bottom - 4)
                            _t.DrawFit(c, pre2 + itl, lz.Left, py, lz.Width, _fTiny, (m.Preemptions ?? 0) > 0 ? Palette.Warn : Palette.Dim);
                        break;
                    }
                    string kv = m.KvUsage is double k0 ? string.Create(Inv, $"KV {k0 * 100:0}%") : "KV not reported";
                    _t.DrawFit(c, kv + itl, lz.Left, ly + 15, lz.Width, _fSmall, Palette.Soft);
                    string pre = m.Preemptions is double pp ? string.Create(Inv, $"preemptions {pp:0}") : "preemptions not reported";
                    _t.DrawFit(c, pre, lz.Left, ly + 30, lz.Width, _fTiny, (m.Preemptions ?? 0) > 0 ? Palette.Warn : Palette.Dim);
                    if (s.LastPrefillAgent >= 0 && ly + 45 <= slab.Bottom - 4)
                    {
                        string head = string.Create(Inv, $"last prefill A{s.LastPrefillAgent + 1}: ≈{s.LastPrefillTokens:#,0} ");
                        string last = s.LastCachedTokens > 0
                            ? FirstFit(lz.Width, _fTiny, head + string.Create(Inv, $"tok, ≈{s.LastCachedTokens:#,0} from cache"), head + "tok")
                            : FirstFit(lz.Width, _fTiny, head + "prompt tok", head + "tok");
                        _t.DrawFit(c, last, lz.Left, ly + 45, lz.Width, _fTiny, Palette.Dim);
                    }
                    break;
                }
                case StackLayers.Docker:
                    if (bypassed)
                        _t.DrawFit(c, FirstFit(tw, _fSmall, simulated
                                ? $"bypassed: the simulator models vLLM straight {OnHost}; in these labs only a NIM runs in Docker"
                                : $"bypassed: in these labs vLLM runs from ~/.venvs/vllm straight {OnHost}; only a NIM runs in Docker",
                            $"bypassed: vLLM runs straight {OnHost}", "bypassed: not in a container", "bypassed"), tx, mid, tw, _fSmall, Palette.Soft);
                    else _t.DrawFit(c, FirstFit(tw, _fMonoSmall, "docker run --gpus all · kernels pass straight through", "docker run --gpus all", "--gpus all"), tx, mid, tw, _fMonoSmall, Palette.Dim);
                    break;
                case StackLayers.Wsl:
                    DrawEither(c, "CUDA → /dev/dxg → the Windows driver", "CUDA → /dev/dxg", tx, mid, tw, _fMonoSmall, Palette.Dim);
                    break;
                case StackLayers.Windows:
                    if (hub.DriverVersion is { } dv) DrawEither(c, $"WDDM driver {dv} · serves Windows and WSL", $"driver {dv}", tx, mid, tw, _fMonoSmall, Palette.Dim);
                    else DrawEither(c, simulated ? "driver: simulated" : "driver version: not reported", simulated ? "simulated" : "not reported", tx, mid, tw, _fMonoSmall, Palette.Dim);
                    break;
            }
        }
    }

    void DrawWiring(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        if (!ReferenceEquals(_routesFor, L))
        {
            foreach (var p in _routePaths) p.Dispose();
            int n = s.Flow.RouteCount;
            _routePaths = new SKPath[n];
            for (int i = 0; i < n; i++)
            {
                var route = s.Flow.Route(i);
                var path = new SKPath();
                path.MoveTo(route.Positions[0].X, route.Positions[0].Y);
                for (int k = 1; k < route.Positions.Length; k++) path.LineTo(route.Positions[k].X, route.Positions[k].Y);
                _routePaths[i] = path;
            }
            _routesFor = L;
        }
        // Which lanes have a request on the wire right now: their routes are drawn brighter, so the eye can
        // follow a prompt down and its tokens back up. The followed agent's routes are the brightest.
        Span<bool> busy = stackalloc bool[Math.Max(1, L.Lanes)];
        foreach (var r in s.Requests)
            if (r.Phase != VisPhase.Done && r.Agent >= 0 && r.Agent < L.Lanes) busy[r.Agent] = true;
        int followed = _laneCount == 0 ? -1 : Math.Clamp(s.SelectedAgent, 0, _laneCount - 1);
        // A bypassed layer is not in the path: the wires skip it (cut out here, dashed through it below).
        Span<SKRect> skipped = stackalloc SKRect[2];
        int nSkipped = BypassedSlabs(s.Hub.Server, L, skipped);
        c.Save();
        for (int k = 0; k < nSkipped; k++) c.ClipRect(skipped[k], SKClipOperation.Difference);
        for (int i = 0; i < _routePaths.Length; i++)
        {
            SKColor col;
            float width;
            if (i < 2 * L.Lanes)
            {
                int lane = i < L.Lanes ? i : i - L.Lanes;
                var baseColor = i < L.Lanes ? Palette.S2 : Palette.S1;
                if (lane >= _laneCount) { col = baseColor.WithAlpha(34); width = 1.2f; }          // no agent on this lane
                else if (lane == followed) { col = baseColor.WithAlpha(235); width = 2.6f; }    // the agent you follow
                else if (busy[lane]) { col = baseColor.WithAlpha(185); width = 2.2f; }          // a request in flight
                else { col = baseColor.WithAlpha(110); width = 1.8f; }                          // an agent, idle
            }
            else if (i == L.KernelRoute) { col = Palette.G.WithAlpha(120); width = 1.8f; }
            else if (i > L.KernelRoute)
            {
                // The router's branches (prompts) and returns (tokens): brighter while one of our requests is on that replica.
                bool ret = L.IsReturnRoute(i);
                int k = ret ? i - L.ReturnRoute(0) : i - L.BranchRoute(0);
                bool used = false;
                foreach (var r in s.Requests) if (r.Phase != VisPhase.Done && Math.Max(0, r.Replica) == k) { used = true; break; }
                col = (ret ? Palette.S1 : Palette.S2).WithAlpha(used ? (byte)185 : (byte)110);
                width = used ? 2.2f : 1.8f;
            }
            else { col = Palette.External.WithAlpha(s.Hub.External.Active ? (byte)150 : (byte)0); width = 2f; }
            if (col.Alpha == 0) continue;
            _stroke.Color = col;
            _stroke.StrokeWidth = width;
            c.DrawPath(_routePaths[i], _stroke);
        }
        c.Restore();
        for (int k = 0; k < nSkipped; k++)
        {
            c.Save();
            c.ClipRect(skipped[k]);
            _dash.PathEffect = _dashEffect; _dash.StrokeWidth = 1.4f;
            for (int i = 0; i < _routePaths.Length; i++)
            {
                bool lane = i < 2 * L.Lanes;
                int ln = lane ? (i < L.Lanes ? i : i - L.Lanes) : -1;
                if (lane && ln >= _laneCount && _laneCount > 0) continue;
                if (i == L.ExternalRequestRoute || i == L.ExternalTokenRoute) { if (!s.Hub.External.Active) continue; }
                _dash.Color = (lane ? (i < L.Lanes ? Palette.S2 : Palette.S1) : i == L.KernelRoute ? Palette.G : Palette.External).WithAlpha(110);
                c.DrawPath(_routePaths[i], _dash);
            }
            _dash.PathEffect = null;
            c.Restore();
        }
        // Small labels where the wires turn, so the direction reads at a glance (when they fit inside the stack).
        var prompt = SKColor.Parse("#f29a6a");
        if (L.ReqX - 6 - _t.Measure("prompt ↓", _fTiny) >= L.Stack.Left + 4)
            _t.Draw(c, "prompt ↓", L.ReqX - 6, L.ClientReqY + 13, _fTiny, prompt, SKTextAlign.Right);
        if (L.TokX - 6 - _t.Measure("tokens ↑", _fTiny) >= L.ReqX + 6)
            _t.Draw(c, "tokens ↑", L.TokX - 6, L.ClientTokY - 4, _fTiny, SKColor.Parse("#6fb0f5"), SKTextAlign.Right);
    }

    /// <summary>The slabs of the layers this server bypasses (NIM, Docker), for clipping wires and particles out of them.</summary>
    static int BypassedSlabs(ServerInfo server, ObservatoryLayout L, Span<SKRect> into)
    {
        int n = 0;
        if (Bypassed(StackLayers.Nim, server)) into[n++] = L.Slabs[StackLayers.IndexOf(StackLayers.Nim)];
        if (Bypassed(StackLayers.Docker, server)) into[n++] = L.Slabs[StackLayers.IndexOf(StackLayers.Docker)];
        return n;
    }

    void DrawEngine(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, double now)
    {
        if (L.Replicas > 1) { DrawReplicas(c, s, L); return; }
        var hub = s.Hub;
        var m = hub.Metrics;
        var ext = hub.External;
        var q = L.QueueBox;
        int ourQueued = 0;
        foreach (var r in s.Requests) if (r.Phase == VisPhase.Pending && r.InQueue) ourQueued++;
        int extWaiting = ext.Active ? ext.Waiting : 0;
        int queued = ourQueued + extWaiting;
        string count = queued.ToString(Inv);
        float countW = _t.Draw(c, count, q.Right, q.Top - 7, _fSmallBold, queued > 0 ? Palette.Warn : Palette.Dim, SKTextAlign.Right);
        float qRoom = q.Width - countW - 6;
        _t.DrawFit(c, m is null ? FirstFit(qRoom, _fTiny, "waiting or prefill", "queue/prefill", "queue") : FirstFit(qRoom, _fTiny, "waiting queue", "queue"),
            q.Left, q.Top - 7, qRoom, _fTiny, Palette.Soft);
        DrawQueue(c, s, L, 0, extWaiting);

        // Batch slots.
        int extRunning = ext.Active ? ext.Running : 0;
        int ourRunning = 0;
        foreach (var r in s.Requests) if (r.Phase is VisPhase.Running || (r.Phase == VisPhase.Pending && !r.InQueue)) ourRunning++;
        int running = m?.Running is double mr ? Math.Max((int)mr, ourRunning) : ourRunning + extRunning;
        float runW = _t.Draw(c, string.Create(Inv, $"{running} running"), L.SlotGrid.Right, L.SlotGrid.Top - 7, _fSmallBold, running > 0 ? Palette.G : Palette.Dim, SKTextAlign.Right);
        DrawEither(c, "running batch · one slot per sequence", "running batch", L.SlotGrid.Left, L.SlotGrid.Top - 7, L.SlotGrid.Width - runW - 8, _fTiny, Palette.Soft);
        DrawSlots(c, s, L, 0, extRunning, ourRunning, s.Overflowing);

        // KV meter under the slots: a track with an outline, so an empty cache still reads as a meter.
        var kvr = L.KvMeter;
        DrawKvTrack(c, kvr, m?.KvUsage);
        if (m?.KvUsage is double kv2)
        {
            var col = kv2 > 0.9 ? Palette.Warn : Palette.Soft;
            string used = string.Create(Inv, $"KV cache {kv2 * 100:0}% used");
            string of = m.KvCapacityTokens is double t ? string.Create(Inv, $" of {t:#,0} tokens") : "";
            string blocks = m.KvCapacityTokens is not null ? string.Create(Inv, $" ({m.NumGpuBlocks:#,0} blocks of {m.BlockSize})") : "";
            _t.DrawFit(c, FirstFit(kvr.Width, _fTiny, used + of + blocks, used + of, used), kvr.Left, kvr.Bottom + 12, kvr.Width, _fTiny, col);
        }
        else _t.DrawFit(c, "KV cache usage not reported", kvr.Left, kvr.Bottom + 12, kvr.Width, _fTiny, Palette.Dim);
        _ = now;
    }

    /// <summary>
    /// Two replicas behind the router: the router bar with its policy, then each replica's own queue, batch and KV meter,
    /// its counts in its header and its prefix-cache hit rate under its meter (the number the two policies differ in).
    /// Each replica's numbers are its engine's series; the other client's share of them is what ours don't account for.
    /// </summary>
    void DrawReplicas(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var hub = s.Hub;
        var m = hub.Metrics;
        var ext = hub.External;
        var engines = m?.Engines is { } es && es.Count >= L.Replicas ? es : null;

        // The router's policy, in its bar under the wires, where none crosses it; the long form when there is room.
        var place = L.RouterLabel;
        string policy = RouterName(hub.Server.Routing);
        string why = hub.Server.Routing == "kv-aware" ? ": to the replica caching the prompt's start" : ": the replicas in turn";
        string label = FirstFit(place.Width, _fTiny, "router · " + policy + why, "router · " + policy, policy);
        _t.DrawFit(c, label, place.Left, place.Bottom - 3f, place.Width, _fTiny, Palette.Ink2);

        // The captions under the KV meters are read side by side: both take the longest form that fits each.
        int form = 0;
        for (int k = 0; k < L.Replicas; k++)
        {
            var forms = KvCaption(engines?[k], engines?[k].KvUsage ?? (engines is null ? m?.KvUsage : null));
            var (_, capW) = CaptionPlace(L, k);
            int f = 0;
            while (f < forms.Length - 1 && _t.Measure(forms[f], _fTiny) > capW) f++;
            form = Math.Max(form, f);
        }

        for (int k = 0; k < L.Replicas; k++)
        {
            var q = L.QueueBoxes[k];
            var grid = L.SlotGrids[k];
            var e = engines?[k];
            int ourQueued = 0, ourRunning = 0;
            foreach (var r in s.Requests)
            {
                if (Math.Max(0, r.Replica) != k) continue;
                if (r.Phase == VisPhase.Pending && r.InQueue) ourQueued++;
                else if (r.Phase is VisPhase.Running || r.Phase == VisPhase.Pending) ourRunning++;
            }
            // Without per-engine numbers (none yet), the other client is drawn split evenly.
            int extWaiting = !ext.Active ? 0 : e?.Waiting is double ew ? Math.Max(0, (int)Math.Round(ew) - ourQueued) : ext.Waiting / L.Replicas;
            int extRunning = !ext.Active ? 0 : e?.Running is double er ? Math.Max(0, (int)Math.Round(er) - ourRunning) : ext.Running / L.Replicas;
            int waiting = ourQueued + extWaiting;
            int running = e?.Running is double rr ? Math.Max((int)Math.Round(rr), ourRunning) : ourRunning + extRunning;

            // Header: which replica, and its queue and batch.
            float hy = L.ReplicaHeaderY;
            float nameW = _t.Draw(c, string.Create(Inv, $"replica {k + 1}"), q.Left, hy, _fSmallBold, Palette.Ink);
            float room = grid.Right - q.Left - nameW - 8;
            string counts = FirstFit(room, _fTiny,
                string.Create(Inv, $"{waiting} waiting · {running} running"), string.Create(Inv, $"{waiting} wait · {running} run"), string.Create(Inv, $"{running} run"));
            _t.DrawFit(c, counts, grid.Right, hy, room, _fTiny, waiting > 0 ? Palette.Warn : running > 0 ? Palette.G : Palette.Dim, SKTextAlign.Right);

            DrawQueue(c, s, L, k, extWaiting);
            DrawSlots(c, s, L, k, extRunning, ourRunning, s.OverflowingOn[k]);

            // KV meter and the hit rate so far (hits ÷ queries since this replica started, in tokens).
            var kvr = L.KvMeters[k];
            double? kv = e?.KvUsage ?? (engines is null ? m?.KvUsage : null);
            DrawKvTrack(c, kvr, kv);
            var (capLeft, capW) = CaptionPlace(L, k);
            _t.DrawFit(c, KvCaption(e, kv)[form], capLeft, kvr.Bottom + 12, capW, _fTiny, (kv ?? 0) > 0.9 ? Palette.Warn : Palette.Soft);
        }
    }

    /// <summary>Where a replica's caption goes: under its KV meter, from its queue's left edge if the meter is below the queue.</summary>
    static (float Left, float Width) CaptionPlace(ObservatoryLayout L, int replica)
    {
        var kvr = L.KvMeters[replica];
        float left = kvr.Bottom + 2 >= L.QueueBoxes[replica].Bottom ? L.QueueBoxes[replica].Left : kvr.Left;
        return (left, kvr.Right - left);
    }

    /// <summary>A replica's caption, longest form first: its KV usage and its prefix-cache hit rate so far.</summary>
    static string[] KvCaption(EngineMetrics? engine, double? kv)
    {
        string kvText = kv is double u ? string.Create(Inv, $"KV {u * 100:0}%") : "KV ?";
        return engine?.PrefixHitRate is double hit
            ? [string.Create(Inv, $"{kvText} · prefix hits {hit * 100:0}% so far"), string.Create(Inv, $"{kvText} · hits {hit * 100:0}%"), string.Create(Inv, $"hits {hit * 100:0}%")]
            : [kvText + " · no prefix lookups yet", kvText, kvText];
    }

    /// <summary>
    /// The router's bar, under the wires: the prompts come down into it and branch to their replica along it, and the
    /// tokens come back along it to the wire up to the lanes. It lights up while our requests are in flight.
    /// </summary>
    void DrawRouterBar(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var bar = L.RouterBar;
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(bar, 5, 5, _fill);
        _stroke.Color = s.Requests.Count > 0 ? Palette.Nv.WithAlpha(170) : Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(bar, 5, 5, _stroke);
    }

    /// <summary>A replica's queue: the box, our requests' capsules (orange, numbered) first, then other clients' (grey).</summary>
    void DrawQueue(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, int replica, int extWaiting)
    {
        var q = L.QueueBoxes[replica];
        bool two = L.Replicas > 1;
        int ourQueued = 0;
        foreach (var r in s.Requests) if (r.Phase == VisPhase.Pending && r.InQueue && (!two || Math.Max(0, r.Replica) == replica)) ourQueued++;
        int queued = ourQueued + extWaiting;
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(q, 6, 6, _fill);
        _stroke.Color = queued > 0 ? Palette.S2.WithAlpha(190) : Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(q, 6, 6, _stroke);

        int cols = L.QueueColumns;
        float cg = 3f, cw = (q.Width - 10 - cg * (cols - 1)) / cols, ch = 12f;
        int capacity = Math.Max(1, (int)((q.Height - 10 + cg) / (ch + cg))) * cols;
        int k = 0;
        var mine = s.Requests.Where(r => r.Phase == VisPhase.Pending && r.InQueue && (!two || Math.Max(0, r.Replica) == replica)).OrderBy(r => r.SentAt);
        foreach (var r in mine)
        {
            if (k >= capacity - 1 && queued > capacity) break;
            Capsule(c, q, k++, cols, cw, ch, cg, Palette.S2, (r.Agent + 1).ToString(Inv));
        }
        for (int e = 0; e < extWaiting && k < capacity; e++) Capsule(c, q, k++, cols, cw, ch, cg, Palette.External, null);
        if (queued > k) _t.Draw(c, "+" + (queued - k).ToString(Inv), q.Right - 6, q.Bottom - 5, _fTiny, Palette.Warn, SKTextAlign.Right);

        // Arrow: admitted when there is room.
        var grid = L.SlotGrids[replica];
        float ay = q.MidY;
        _stroke.Color = Palette.Dim; _stroke.StrokeWidth = 1.2f;
        c.DrawLine(q.Right + 4, ay, grid.Left - 5, ay, _stroke);
        c.DrawLine(grid.Left - 9, ay - 4, grid.Left - 5, ay, _stroke);
        c.DrawLine(grid.Left - 9, ay + 4, grid.Left - 5, ay, _stroke);
    }

    /// <summary>
    /// A replica's batch slots: ours by agent (prefill pulsing orange, decode filling blue), then the other client's
    /// running requests (grey) from the end, and "+N more" for what the grid can't show.
    /// </summary>
    void DrawSlots(SKCanvas c, ObservatoryScene s, ObservatoryLayout L, int replica, int extRunning, int ourRunning, int overflowing)
    {
        int per = L.SlotsPerReplica, first = replica * per;
        int freeFromEnd = extRunning;
        for (int i = first + per - 1; i >= first; i--)
        {
            var slot = L.Slots[i];
            var owner = i < s.SlotOwner.Length ? s.SlotOwner[i] : null;
            if (owner is null && freeFromEnd > 0)
            {
                freeFromEnd--;
                _fill.Color = Palette.External.WithAlpha(120);
                c.DrawRoundRect(slot, 3, 3, _fill);
                continue;
            }
            _fill.Color = Palette.Panel;
            c.DrawRoundRect(slot, 3, 3, _fill);
            if (owner is null)
            {
                _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
                c.DrawRoundRect(slot, 3, 3, _stroke);
                continue;
            }
            bool prefill = owner.Phase == VisPhase.Pending;
            if (prefill)
            {
                float a = 0.45f + 0.35f * (0.5f + 0.5f * MathF.Sin(s.Time * 9f + i));
                _fill.Color = MathUtil.WithAlpha(Palette.S2, a);
                c.DrawRoundRect(slot, 3, 3, _fill);
            }
            else
            {
                float frac = owner.MaxTokens > 0 ? Math.Clamp(owner.Tokens / (float)owner.MaxTokens, 0.05f, 1f) : 0.5f;
                _fill.Color = MathUtil.WithAlpha(Palette.S1, 0.28f);
                c.DrawRoundRect(slot, 3, 3, _fill);
                _fill.Color = MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.S1, owner.Flash * 0.45f), 0.75f + 0.25f * owner.Flash);
                c.DrawRoundRect(new SKRect(slot.Left, slot.Bottom - slot.Height * frac, slot.Right, slot.Bottom), 3, 3, _fill);
            }
            // The agent's number: bold in a roomy slot, small in a tight one, none when it can't be read.
            var digits = slot.Width >= 12 && slot.Height >= 16 ? _fSmallBold : slot.Width >= 14 && slot.Height >= 12 ? _fTiny : null;
            if (digits is not null)
            {
                // Dark digits on the bright decode fill once it reaches the middle of the slot, light ones otherwise.
                bool bright = !prefill && owner.MaxTokens > 0 && owner.Tokens / (float)owner.MaxTokens > 0.42f;
                _t.Draw(c, (owner.Agent + 1).ToString(Inv), slot.MidX, slot.MidY + (digits == _fTiny ? 3.6f : 3.5f), digits, bright ? Palette.Bg : Palette.Ink, SKTextAlign.Center);
            }
        }
        int hidden = overflowing + Math.Max(0, extRunning - Math.Max(0, per - ourRunning));
        if (hidden > 0) _t.Draw(c, "+" + hidden.ToString(Inv) + " more", L.SlotGrids[replica].Right, L.Slots[first + per - 1].Bottom + 1, _fTiny, Palette.Soft, SKTextAlign.Right);
    }

    /// <summary>A KV meter: a track with an outline, so an empty cache still reads as a meter, filled to the usage.</summary>
    void DrawKvTrack(SKCanvas c, SKRect kvr, double? usage)
    {
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(kvr, 3, 3, _fill);
        if (usage is double kv)
        {
            _fill.Color = kv > 0.9 ? Palette.Warn : Palette.S1;
            c.DrawRoundRect(new SKRect(kvr.Left, kvr.Top, kvr.Left + (float)Math.Clamp(kv, 0, 1) * kvr.Width, kvr.Bottom), 3, 3, _fill);
        }
        _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(kvr, 3, 3, _stroke);
    }

    /// <summary>The router's policy as the page names it.</summary>
    static string RouterName(string? routing) => routing == "kv-aware" ? "KV-aware" : "round-robin";

    void Capsule(SKCanvas c, SKRect q, int index, int cols, float cw, float ch, float cg, SKColor color, string? text)
    {
        int row = index / cols, col = index % cols;
        float x = q.Left + 5 + col * (cw + cg), y = q.Top + 5 + row * (ch + cg);
        if (y + ch > q.Bottom - 3) return;
        var r = new SKRect(x, y, x + cw, y + ch);
        _fill.Color = color.WithAlpha(150);
        c.DrawRoundRect(r, ch / 2, ch / 2, _fill);
        if (text is not null && cw >= 14) _t.Draw(c, text, r.MidX, r.Bottom - 2.5f, _fTiny, Palette.Ink, SKTextAlign.Center);
    }

    /// <summary>A GPU sample older than this is shown as stale (nvidia-smi samples every 500 ms).</summary>
    const double GpuStaleAfter = 2.0;

    void DrawGpu(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var hub = s.Hub;
        var g = hub.Gpu;
        var m = hub.Metrics;
        var slab = L.Slabs[7];
        var lz = L.LabelZones[7];
        var bar = L.MemoryBar;
        const double MiB = 1024 * 1024;
        bool stale = g is not null && !g.Simulated && hub.Now - g.At > GpuStaleAfter;
        var valueColor = stale ? Palette.Dim : Palette.Ink;

        // Label zone: the card and its gauges.
        float y = L.GpuInfoY;
        if (g is null)
        {
            // Why there are no GPU numbers, wrapped in the label zone (it can be a long nvidia-smi message).
            var lines = TextDrawer.Wrap(hub.GpuStatus, _fSmall, lz.Width);
            for (int i = 0; i < lines.Count && y + i * 14f <= slab.Bottom - 6; i++)
                _t.DrawFit(c, lines[i], lz.Left, y + i * 14f, lz.Width, _fSmall, Palette.Warn);
        }
        else
        {
            string name = g.Name + (g.Simulated ? " (simulated)" : "");
            // Two replicas run on two cards of this kind: the gauges are their mean, the memory bar one card's.
            if (L.Replicas > 1) name = FirstFit(lz.Width, _fTiny, string.Create(Inv, $"{L.Replicas} × {name}, one per replica"), string.Create(Inv, $"{L.Replicas} × {name}"));
            if (stale) name = string.Create(Inv, $"stale ({hub.Now - g.At:0} s old): {hub.GpuStatus}");
            _t.DrawFit(c, name, lz.Left, y, lz.Width, _fTiny, stale ? Palette.Warn : Palette.Soft);
            // "busy" is nvidia-smi's utilization: the share of time a kernel was running (hover the slab for more).
            string util = g.UtilizationPercent is double u ? string.Create(Inv, $"{u:0}%") : "not reported";
            string pw = g.PowerW is double p ? string.Create(Inv, $"{p:0} W") + (g.PowerLimitW is double pl ? string.Create(Inv, $" of {pl:0} W") : "") : "not reported";
            if (L.GpuPowerGauge)
            {
                Gauge(c, lz.Left, y + 8, lz.Width, L.Replicas > 1 ? "GPUs busy (their mean)" : "GPU busy (a kernel running)", util, (g.UtilizationPercent ?? 0) / 100.0, valueColor);
                Gauge(c, lz.Left, y + 36, lz.Width, L.Replicas > 1 ? "power, each" : "power", pw, g.PowerW is double p2 && g.PowerLimitW is double pl2 && pl2 > 0 ? p2 / pl2 : 0, valueColor);
            }
            else
            {
                string both = util + (g.PowerW is double p3 ? string.Create(Inv, $" · {p3:0} W") : "");
                Gauge(c, lz.Left, y + 8, lz.Width, "GPU busy", both, (g.UtilizationPercent ?? 0) / 100.0, valueColor);
            }
        }

        // Memory bar to scale.
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(bar, 4, 4, _fill);
        if (g?.MemoryTotalMiB is not double total || g.MemoryUsedMiB is not double used || total <= 0)
        {
            _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
            c.DrawRoundRect(bar, 4, 4, _stroke);
            DrawEither(c, "GPU memory not reported (nvidia-smi missing or not started)", "GPU memory not reported", bar.Left + 6, bar.MidY + 4, bar.Width - 12, _fSmall, Palette.Dim);
            return;
        }
        // The weights of the model actually served when the hub knows them (from the labs' list of models), else the
        // scene's own model. KV bytes per token are known for the scene's model only (Qwen3-0.6B by default).
        double weights = (hub.WeightsBytes > 0 ? hub.WeightsBytes : s.WeightsBytes) / MiB;
        // With several engines the bar is one card's: its own engine's KV cache, not the sum of them all.
        double? kvTokens = m?.Engines is { Count: > 1 } per && per[0].NumGpuBlocks is int b0 && m.BlockSize is int bs0 ? (double)b0 * bs0 : m?.KvCapacityTokens;
        double? kvRes = kvTokens is double cap ? cap * s.KvBytesPerToken / MiB : null;
        bool serving = hub.Server.Connected && m is not null;
        bool sized = hub.Server.Source == ObservatoryMode.Simulated || string.Equals(hub.Server.Model, s.SizedModel, StringComparison.OrdinalIgnoreCase);
        if (!sized) { kvRes = null; }
        var segs = new List<(double MiB, SKColor Color, string Label)>();
        if (serving && !sized && !(hub.WeightsBytes > 0))
            segs.Add((used, Palette.Dim.WithAlpha(150), $"weights + KV cache + other ({hub.Server.Model} not sized)"));
        else if (serving)
        {
            if (kvRes is double kr) segs.Add((Math.Min(kr, Math.Max(0, used - weights)), Palette.S1.WithAlpha(90), "KV cache (reserved)"));
            segs.Add((Math.Min(weights, used), Palette.Soft.WithAlpha(150), "weights"));
            double rest = Math.Max(0, used - weights - (kvRes ?? 0));
            segs.Add((rest, Palette.Dim.WithAlpha(150), kvRes is not null ? "other" : sized ? "KV + other (KV size not reported)" : "KV cache + other"));
        }
        else segs.Add((used, Palette.Dim.WithAlpha(150), "used"));
        // Drawn in memory order (weights first), listed with the KV cache first: it is the part that moves.
        var drawOrder = segs.OrderBy(x => x.Label == "weights" ? 0 : x.Label.StartsWith("KV cache (", StringComparison.Ordinal) ? 1 : 2).ToList();
        float x = bar.Left;
        float scale = bar.Width / (float)total;
        for (int i = 0; i < drawOrder.Count; i++)
        {
            float w = (float)drawOrder[i].MiB * scale;
            if (w <= 0.5f) continue;
            var r = new SKRect(x, bar.Top, x + w, bar.Bottom);
            _fill.Color = drawOrder[i].Color;
            c.DrawRect(r, _fill);
            // One card's bar: with several engines, its own engine's usage (KvUsage is the fullest engine's).
            if (drawOrder[i].Label.StartsWith("KV cache (", StringComparison.Ordinal) && (m?.Engines is { Count: > 1 } pe ? pe[0].KvUsage : m?.KvUsage) is double kv)
            {
                _fill.Color = Palette.S1;
                c.DrawRect(new SKRect(r.Left, r.Top, r.Left + w * (float)Math.Clamp(kv, 0, 1), r.Bottom), _fill);
            }
            _fill.Color = Palette.Bg;
            c.DrawRect(new SKRect(x + w - 1, bar.Top, x + w, bar.Bottom), _fill);
            x += w;
        }
        _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(bar, 4, 4, _stroke);
        if (s.GpuFlash > 0.02f && !s.ReducedMotion)
        {
            _glow.Add(_atlas.Halo, L.KernelX, bar.Top + 2, 26f, 0, MathUtil.WithAlpha(Palette.G, 0.5f * s.GpuFlash));
            _glow.Flush(c, _atlas.Image, _additive);
        }

        // Legend under the bar: a flow of swatches that wraps, and stops at the slab's edge (never on top of it).
        var items = new List<(SKColor Color, string Text)>();
        foreach (var (mib, col, label) in segs)
            items.Add((col, label == "KV cache (reserved)" && m?.KvUsage is double kv2
                ? string.Create(Inv, $"KV cache {Gb(mib)} · {kv2 * 100:0}% used")
                : $"{label} {Gb(mib)}"));
        items.Add((Palette.Panel, $"free {Gb(total - used)}"));
        float lx = bar.Left, ly = bar.Bottom + 15f, bottom = slab.Bottom - 4f;
        foreach (var (col, text) in items)
        {
            if (ly > bottom) break;
            float nx = Swatch(c, lx, ly, col, text, bar.Right);
            if (nx == lx && lx > bar.Left)
            {
                lx = bar.Left; ly += 15f;
                if (ly > bottom) break;
                nx = Swatch(c, lx, ly, col, text, bar.Right);
            }
            lx = nx;
        }
        if (ly + 16f <= bottom)
        {
            string src = g.Simulated ? "simulated card" : stale ? "nvidia-smi, stale" : "nvidia-smi";
            // A data-center card runs no desktop: its "other" is the CUDA context and activations only.
            bool desktop = !g.Simulated || g.Name.Contains("RTX", StringComparison.Ordinal) || g.Name.Contains("GeForce", StringComparison.Ordinal);
            string other = desktop ? "activations, CUDA graphs, the desktop" : "activations, CUDA graphs";
            DrawEither(c, string.Create(Inv, $"{Gb(used)} of {Gb(total)} used ({src}) · other = {other}"),
                string.Create(Inv, $"{Gb(used)} of {Gb(total)} used ({src})"), bar.Left, ly + 16f, bar.Width, _fTiny, Palette.Dim);
        }
    }

    static string Gb(double mib) => string.Create(Inv, $"{mib / 1024:0.0} GiB");

    float Swatch(SKCanvas c, float x, float y, SKColor color, string text, float right)
    {
        float w = _t.Measure(text, _fTiny);
        if (x + 12 + w > right) return x;
        _fill.Color = color.Alpha < 40 ? Palette.Panel : color;
        var r = new SKRect(x, y - 8, x + 8, y);
        c.DrawRect(r, _fill);
        _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRect(r, _stroke);
        _t.Draw(c, text, x + 12, y, _fTiny, Palette.Soft);
        return x + 12 + w + 12;
    }

    void Gauge(SKCanvas c, float x, float y, float width, string label, string value, double frac, SKColor valueColor)
    {
        float vw = _t.Draw(c, value, x + width, y + 9, _fSmallBold, valueColor, SKTextAlign.Right);
        _t.DrawFit(c, label, x, y + 9, width - vw - 8, _fTiny, Palette.Soft);
        var track = new SKRect(x, y + 13, x + width, y + 18);
        _fill.Color = Palette.Panel;
        c.DrawRoundRect(track, 2.5f, 2.5f, _fill);
        _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(track, 2.5f, 2.5f, _stroke);
        _fill.Color = valueColor == Palette.Ink ? Palette.G : Palette.Dim;
        c.DrawRoundRect(new SKRect(track.Left, track.Top, track.Left + track.Width * (float)Math.Clamp(frac, 0, 1), track.Bottom), 2.5f, 2.5f, _fill);
    }

    // ---- particles and pulses ----------------------------------------------------------------------

    void DrawParticles(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        // Particles never travel through a bypassed layer: they vanish at its edge and reappear past it.
        Span<SKRect> skipped = stackalloc SKRect[2];
        int nSkipped = BypassedSlabs(s.Hub.Server, L, skipped);
        c.Save();
        for (int k = 0; k < nSkipped; k++) c.ClipRect(skipped[k], SKClipOperation.Difference);
        var items = s.Pool.Items;
        foreach (int idx in s.Pool.ActiveIndices)
        {
            ref var p = ref items[idx];
            float alpha = MathUtil.SmoothStep(0f, 0.05f, p.Progress) * (1f - 0.5f * MathUtil.SmoothStep(0.92f, 1f, p.Progress));
            if (alpha < 0.02f) continue;
            float ang = MathF.Atan2(p.Velocity.Y, p.Velocity.X);
            switch (p.Kind)
            {
                case ParticleKind.Request:
                case ParticleKind.ExternalRequest:
                {
                    bool ours = p.Kind == ParticleKind.Request;
                    var col = ours ? Palette.S2 : Palette.External;
                    if (p.Velocity.LengthSquared() > 1f)
                        _glow.Add(_atlas.Comet, p.Position.X, p.Position.Y, p.Size, ang, MathUtil.WithAlpha(MathUtil.WhiteMix(col, 0.15f), alpha * 0.9f), anchorRight: true);
                    _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size * 0.9f, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(col, 0.5f), alpha));
                    break;
                }
                case ParticleKind.Token:
                    _glow.Add(_atlas.Halo, p.Position.X, p.Position.Y, p.Size * 2.6f, 0, MathUtil.WithAlpha(Palette.S1, alpha * 0.35f));
                    _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.S1, 0.4f), alpha));
                    break;
                case ParticleKind.ExternalToken:
                    _glow.Add(_atlas.Halo, p.Position.X, p.Position.Y, p.Size * 2.4f, 0, MathUtil.WithAlpha(Palette.External, alpha * 0.25f));
                    _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.External, 0.3f), alpha * 0.9f));
                    break;
                case ParticleKind.Kernel:
                    _glow.Add(_atlas.Halo, p.Position.X, p.Position.Y, p.Size * 2.4f, 0, MathUtil.WithAlpha(Palette.G, alpha * 0.4f));
                    _cores.Add(_atlas.Core, p.Position.X, p.Position.Y, p.Size, 0, MathUtil.WithAlpha(MathUtil.WhiteMix(Palette.G, 0.4f), alpha * 0.85f));
                    break;
            }
        }
        _glow.Flush(c, _atlas.Image, _additive);
        _cores.Flush(c, _atlas.Image, _atlasNormal);
        c.Restore();
    }

    void DrawPulses(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        int newestShortcut = -1;
        for (int i = 0; i < s.Pulses.Count; i++) if (s.Pulses[i].Shortcut) newestShortcut = i;
        for (int i = 0; i < s.Pulses.Count; i++)
        {
            var p = s.Pulses[i];
            float t = MathUtil.Clamp01(p.Age / p.Life);
            if (!p.Shortcut)
            {
                float rad = s.ReducedMotion ? p.Radius : 4f + p.Radius * MathUtil.EaseOutCubic(t);
                _stroke.Color = MathUtil.WithAlpha(Palette.Amb, (1f - t) * 0.95f);
                _stroke.StrokeWidth = 2f;
                c.DrawCircle(p.At.X, p.At.Y, rad, _stroke);
                _glow.Add(_atlas.Halo, p.At.X, p.At.Y, p.Radius * 1.6f * (1f - 0.4f * t), 0, MathUtil.WithAlpha(Palette.Amb, (1f - t) * 0.8f));
            }
            else
            {
                // The prefix-cache shortcut: reused blocks skip prefill and jump from the queue into the slot.
                var a = p.From; var b = p.At;
                var ctrl = new Vector2((a.X + b.X) / 2, MathF.Min(a.Y, b.Y) - 12f);
                _path.Reset();
                _path.MoveTo(a.X, a.Y);
                _path.QuadTo(ctrl.X, ctrl.Y, b.X, b.Y);
                _dash.Color = MathUtil.WithAlpha(Palette.G, MathF.Pow(1f - t, 0.6f));
                _dash.StrokeWidth = 2f;
                _dash.PathEffect = _dashEffect;
                c.DrawPath(_path, _dash);
                _dash.PathEffect = null;
                if (!s.ReducedMotion)
                {
                    float u = MathUtil.EaseOutCubic(MathUtil.Clamp01(t * 1.8f));
                    var dot = (1 - u) * (1 - u) * a + 2 * (1 - u) * u * ctrl + u * u * b;
                    _glow.Add(_atlas.Halo, dot.X, dot.Y, 14f, 0, MathUtil.WithAlpha(Palette.G, (1f - t) * 0.9f));
                }
                _ = newestShortcut;
            }
        }
        _glow.Flush(c, _atlas.Image, _additive);
        _ = L;
    }

    // ---- bottom strip ----------------------------------------------------------------------------

    void DrawStrip(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var hub = s.Hub;
        double now = hub.Now;
        static string MsText(float v) => v < 1000 ? string.Create(Inv, $"{v:0} ms") : string.Create(Inv, $"{v / 1000:0.00} s");
        Card(c, L.Cards[0], CardTitles[0], hub.TokensPerSecond, null, v => string.Create(Inv, $"{v:#,0} tok/s"), "Δ vllm:generation_tokens_total ÷ Δt", Palette.S1, 50, now);
        Card(c, L.Cards[1], CardTitles[1], hub.Running, hub.Waiting, null, "vllm:num_requests_running / _waiting", Palette.S1, 4, now);
        Card(c, L.Cards[2], CardTitles[2], hub.KvPercent, null, v => string.Create(Inv, $"{v:0}%"), "vllm:kv_cache_usage_perc", Palette.S1, 100, now, fixedMax: true);
        // TTFT: the exact mean of the window; the p50 only as the bucket it falls in (anything finer is a guess).
        string ttftHint = hub.Window?.TtftP50Bucket is (double lo, double hi)
            ? FirstFit(L.Cards[3].Width - 24, _fTiny, $"p50 in the {BucketText(lo, hi)} bucket", $"p50: {BucketText(lo, hi)} bucket", $"p50 {BucketText(lo, hi)}")
            : "vllm:time_to_first_token_seconds, mean per poll";
        Card(c, L.Cards[3], CardTitles[3], hub.TtftMeanMs, null, MsText, ttftHint, Palette.S2, 50, now,
            held: hub.LastTtftMean * 1000, heldAt: hub.LastTtftAt);
        Card(c, L.Cards[4], CardTitles[4], hub.PrefixHitPercent, null, v => string.Create(Inv, $"{v:0}%"), "prefix_cache_hits ÷ _queries (tokens)", Palette.G, 100, now,
            fixedMax: true, held: hub.LastHitRate * 100, heldAt: hub.LastHitAt);
    }

    /// <summary>A histogram bucket as "100–250 ms" (or "1–2.5 s", "10 s or more").</summary>
    static string BucketText(double lo, double hi)
    {
        if (double.IsPositiveInfinity(hi)) return lo < 1 ? string.Create(Inv, $"{lo * 1000:0} ms or more") : string.Create(Inv, $"{lo:0.##} s or more");
        return hi < 1 ? string.Create(Inv, $"{lo * 1000:0.##}–{hi * 1000:0.##} ms") : string.Create(Inv, $"{lo:0.###}–{hi:0.##} s");
    }

    /// <summary>Card titles, long and short (the short one when the card is narrow).</summary>
    static readonly (string Long, string Short)[] CardTitles =
    [
        ("Tokens per second", "Tokens/s"),
        ("Requests", "Requests"),
        ("KV cache used", "KV cache"),
        ("TTFT mean (server)", "TTFT (server)"),
        ("Prefix-cache hit rate", "Prefix hits"),
    ];

    /// <param name="held">The last value seen (display units), shown dimmed with its age when the current window has none.</param>
    void Card(SKCanvas c, SKRect r, (string Long, string Short) title, MetricSeries a, MetricSeries? b, Func<float, string>? format, string hint, SKColor color, float minMax,
        double now, bool fixedMax = false, double? held = null, double? heldAt = null)
    {
        _fill.Color = Palette.Card;
        c.DrawRoundRect(r, 10, 10, _fill);
        _stroke.Color = Palette.Line; _stroke.StrokeWidth = 1f;
        c.DrawRoundRect(r, 10, 10, _stroke);
        float x = r.Left + 12, y = r.Top + 18, right = r.Right - 12;
        int n = a.CopyTo(_series);
        int n2 = b?.CopyTo(_series2) ?? 0;
        float last = n > 0 ? _series[n - 1] : float.NaN;
        // The value first (right-aligned); the title takes the room that is left.
        var vf = r.Width < 180 ? _fValueSmall : _fValue;
        float valueW;
        if (b is null)
        {
            if (!float.IsNaN(last)) valueW = _t.Draw(c, format!(last), right, y + 1, vf, Palette.Ink, SKTextAlign.Right);
            else if (held is double hv)
            {
                valueW = _t.Draw(c, format!((float)hv), right, y + 1, vf, Palette.Soft, SKTextAlign.Right);
                double ago = Math.Max(0, now - (heldAt ?? now));
                hint = FirstFit(r.Width - 24, _fTiny, string.Create(Inv, $"last value, {ago:0} s ago (none in this window)"), string.Create(Inv, $"last value, {ago:0} s ago"));
            }
            else valueW = 0;
        }
        else
        {
            float last2 = n2 > 0 ? _series2[n2 - 1] : float.NaN;
            if (float.IsNaN(last)) valueW = 0;
            else
            {
                int run = (int)last, wait = float.IsNaN(last2) ? 0 : (int)last2;
                string w1 = string.Create(Inv, $"{wait} waiting"), r1 = string.Create(Inv, $"{run} running");
                if (_t.Measure(w1, _fSmallBold) + 8 + _t.Measure(r1, _fSmallBold) > r.Width - 24) { w1 = string.Create(Inv, $"{wait} wait"); r1 = string.Create(Inv, $"{run} run"); }
                float ww = _t.Draw(c, w1, right, y + 1, _fSmallBold, SKColor.Parse("#f29a6a"), SKTextAlign.Right) + 8;
                valueW = ww + _t.Draw(c, r1, right - ww, y + 1, _fSmallBold, SKColor.Parse("#6fb0f5"), SKTextAlign.Right);
            }
        }
        float titleRoom = r.Width - 24 - (valueW > 0 ? valueW + 8 : 0);
        var tf = _t.Measure(title.Short, _fSmall) <= titleRoom ? _fSmall : _fTiny;
        _t.DrawFit(c, FirstFit(titleRoom, tf, title.Long, title.Short), x, y, titleRoom, tf, Palette.Soft);
        var plot = new SKRect(r.Left + 12, r.Top + 28, r.Right - 12, r.Bottom - 20);
        // Nothing to show yet: say so in the empty chart, so the title keeps its room.
        if (valueW == 0) _t.Draw(c, "not reported", plot.MidX, plot.MidY + 8, _fSmall, Palette.Dim, SKTextAlign.Center);
        float max = minMax;
        if (!fixedMax)
        {
            for (int i = 0; i < n; i++) if (!float.IsNaN(_series[i])) max = MathF.Max(max, _series[i]);
            for (int i = 0; i < n2; i++) if (!float.IsNaN(_series2[i])) max = MathF.Max(max, _series2[i]);
            max = NiceCeiling(max);
        }
        _stroke.Color = Palette.Outline; _stroke.StrokeWidth = 1f;
        c.DrawLine(plot.Left, plot.Bottom, plot.Right, plot.Bottom, _stroke);
        _t.Draw(c, string.Create(Inv, $"scale 0–{max:#,0.##}"), plot.Left, plot.Top + 8, _fTiny, Palette.Dim);
        Spark(c, plot, _series, n, max, color, a.Capacity);
        if (b is not null) Spark(c, plot, _series2, n2, max, Palette.S2, b.Capacity);
        _t.DrawFit(c, hint, x, r.Bottom - 6, r.Width - 24, _fTiny, Palette.Dim);
    }

    static float NiceCeiling(float v)
    {
        if (v <= 0) return 1;
        float mag = MathF.Pow(10, MathF.Floor(MathF.Log10(v)));
        foreach (float f in new[] { 1f, 1.5f, 2f, 2.5f, 3f, 4f, 5f, 6f, 8f, 10f })
            if (v <= f * mag) return f * mag;
        return 10 * mag;
    }

    void Spark(SKCanvas c, SKRect plot, float[] v, int n, float max, SKColor color, int capacity)
    {
        if (n < 1) return;
        float dx = plot.Width / Math.Max(1, capacity - 1);
        float x0 = plot.Right - (n - 1) * dx;
        _path.Reset();
        bool pen = false;
        _fill.Color = color;
        for (int i = 0; i < n; i++)
        {
            if (float.IsNaN(v[i])) { pen = false; continue; }
            float x = x0 + i * dx, y = plot.Bottom - MathUtil.Clamp01(v[i] / max) * plot.Height;
            if (!pen) { _path.MoveTo(x, y); pen = true; } else _path.LineTo(x, y);
            // A value with gaps on both sides (one window with data) is a dot, not an invisible zero-length line.
            bool before = i > 0 && !float.IsNaN(v[i - 1]), after = i < n - 1 && !float.IsNaN(v[i + 1]);
            if (!before && !after) c.DrawCircle(x, y, 1.8f, _fill);
        }
        _stroke.Color = color; _stroke.StrokeWidth = 1.6f;
        c.DrawPath(_path, _stroke);
    }

    // ---- hover card ------------------------------------------------------------------------------

    static readonly (string Title, string Text)[] CardHelp =
    [
        ("Tokens per second", "Generated tokens per second for the whole server, all clients together: the change in vllm:generation_tokens_total between two polls. More sequences in the batch raise it, because one step reads the weights once for all of them."),
        ("Requests", "Running: sequences in the batch this step (one slot each). Waiting: requests the scheduler could not admit yet, because the KV cache or the per-step token budget is full. Waiting above zero means TTFT is now mostly queueing."),
        ("KV cache used", "Share of the KV-cache blocks in use (vllm:kv_cache_usage_perc). Each token of context keeps its keys and values here: about 112 KiB per token for Qwen3-0.6B. Near 100%, new requests wait and running ones can be preempted."),
        ("TTFT mean (server)", "Measured by the server: from the request reaching the engine (after HTTP and tokenization) to its first token, so queueing plus prefill. The exact mean of the requests that got their first token in the last poll window (sum ÷ count of vllm:time_to_first_token_seconds); the p50 is only known to its histogram bucket. The client's TTFT on the left is longer: it also includes HTTP, the chat template and tokenization. With no new request, the card shows the last value and its age."),
        ("Prefix-cache hit rate", "Measured by the server: the share of prompt tokens found already in the KV cache in the last poll window (hits ÷ queries, both in tokens). The agents share one long system prompt, so from the second call on most of it is reused and prefill only computes the new part. With no new prompt, the card shows the last value and its age."),
    ];

    void DrawHover(SKCanvas c, ObservatoryScene s, ObservatoryLayout L)
    {
        var pt = s.HoverPoint;
        if (pt.X < 0) return;
        string title, body;
        List<string> lines;
        if (s.HoverLayer is int li and >= 0 and < 8)
        {
            var layer = StackLayers.All[li];
            bool bypassed = Bypassed(layer.Id, s.Hub.Server);
            title = layer.Label + (bypassed ? " (bypassed here)" : "");
            body = layer.Explain;
            lines = LayerNumbers(s, layer.Id, bypassed);
        }
        else if (s.HoverCard is int ci and >= 0 and < 5)
        {
            (title, body) = CardHelp[ci];
            lines = [];
        }
        else return;

        const float W = 330f, padX = 12f;
        var wrapped = TextDrawer.Wrap(body, _fSmall, W - 2 * padX);
        float h = 30f + wrapped.Count * 15f + (lines.Count > 0 ? 10f + lines.Count * 15f : 0f) + 8f;
        float x = pt.X + 16f, y = pt.Y + 16f;
        if (x + W > L.Width - 6) x = pt.X - 16f - W;
        if (y + h > L.Height - 6) y = MathF.Max(6, L.Height - 6 - h);
        var r = new SKRect(x, y, x + W, y + h);
        _fill.Color = SKColors.Black.WithAlpha(120);
        c.DrawRoundRect(new SKRect(r.Left + 3, r.Top + 4, r.Right + 3, r.Bottom + 4), 9, 9, _fill);
        _fill.Color = Palette.CardHi;
        c.DrawRoundRect(r, 9, 9, _fill);
        _stroke.Color = Palette.Nv; _stroke.StrokeWidth = 1.2f;
        c.DrawRoundRect(r, 9, 9, _stroke);
        float ty = y + 20f;
        _t.DrawFit(c, title, x + padX, ty, W - 2 * padX, _fLabel, Palette.Ink);
        ty += 18f;
        foreach (var w in wrapped) { _t.Draw(c, w, x + padX, ty, _fSmall, Palette.Soft); ty += 15f; }
        if (lines.Count > 0)
        {
            ty += 4f;
            _fill.Color = Palette.Line;
            c.DrawRect(x + padX, ty - 8, W - 2 * padX, 1, _fill);
            ty += 6f;
            foreach (var line in lines) { _t.DrawFit(c, line, x + padX, ty, W - 2 * padX, _fMonoSmall, Palette.Ink2); ty += 15f; }
        }
    }

    static List<string> LayerNumbers(ObservatoryScene s, string id, bool bypassed)
    {
        var hub = s.Hub;
        var m = hub.Metrics;
        var w = hub.Window;
        var g = hub.Gpu;
        var ext = hub.External;
        string Or(double? v, string fmt, string unit = "") => v is double d ? d.ToString(fmt, Inv) + unit : "not reported";
        var list = new List<string>();
        switch (id)
        {
            case StackLayers.Client:
                list.Add($"our agent requests in flight  {hub.InFlight}");
                list.Add(ext.Active ? $"other clients (estimated)     {ext.InSystem}" : "other clients                 none seen");
                if (ext.Active) list.Add("other clients' tok/s          " + ext.TokensPerSecond.ToString("#,0", Inv));
                if (hub.Aiperf is { } ap)
                {
                    list.Add((ap.Name + " run").PadRight(30) + AiperfBrief(ap));
                    list.Add(string.Create(Inv, $"  sent / done / errors        {ap.Sent:#,0} / {ap.Completed:#,0} / {ap.Errors:#,0}"));
                    list.Add(ap.Benchmarks(hub.Server.Model) ? "  model                       " + ap.Model : "  another server's model      " + ap.Model);
                    if (ap.Port > 0) list.Add(string.Create(Inv, $"  live page                   127.0.0.1:{ap.Port}/dashboard"));
                }
                break;
            case StackLayers.Api:
                list.Add($"endpoint   {hub.Server.Endpoint}");
                list.Add("tok/s out  " + Or(w?.GenerationTokensPerSecond, "#,0"));
                list.Add("tok/s in   " + Or(w?.PromptTokensPerSecond, "#,0") + " (prompt)");
                list.Add("done/s     " + Or(w?.RequestsPerSecond, "0.0"));
                break;
            case StackLayers.Nim:
                list.Add(bypassed ? "this server: " + hub.Server.Kind : "NIM detected (GET /v1/metadata)");
                if (bypassed) list.Add("NIM wraps the same vLLM engine");
                break;
            case StackLayers.Docker when bypassed:
                list.Add("not in the path: no container here");
                list.Add($"vLLM runs from ~/.venvs/vllm {OnHost}");
                break;
            case StackLayers.Engine:
                list.Add("running     " + Or(m?.Running, "0"));
                list.Add("waiting     " + Or(m?.Waiting, "0"));
                list.Add("KV cache    " + Or(m?.KvUsage * 100, "0.0", "%"));
                // Current window when it has data, else the last value with its age.
                string Held(double? current, double? last, double? at, string fmt, string unit, double scale)
                    => current is double c ? (c * scale).ToString(fmt, Inv) + unit
                     : last is double l ? (l * scale).ToString(fmt, Inv) + unit + string.Create(Inv, $" ({Math.Max(0, hub.Now - (at ?? hub.Now)):0} s ago)")
                     : "not reported";
                list.Add("ITL mean    " + Held(w?.ItlMean, hub.LastItlMean, hub.LastItlAt, "0.0", " ms", 1000));
                list.Add("TTFT mean   " + Held(w?.TtftMean, hub.LastTtftMean, hub.LastTtftAt, "0", " ms", 1000) + " (server)");
                if (hub.LastTtftP50Bucket is (double lo, double hi))
                    list.Add("TTFT p50    " + string.Create(Inv, $"{lo * 1000:0}–{(double.IsPositiveInfinity(hi) ? "∞" : (hi * 1000).ToString("0", Inv))} ms bucket"));
                list.Add("prefix hit  " + Held(w?.PrefixHitRate, hub.LastHitRate, hub.LastHitAt, "0", "%", 100));
                list.Add("preempted   " + Or(m?.Preemptions, "0"));
                // Two replicas: each engine's own numbers, its hit rate since it started.
                if (m?.Engines is { Count: > 1 } engines)
                {
                    // Only the simulator's replicas have a router Observe knows; a live server's engines (data parallel) don't.
                    if (hub.Server.Replicas > 1) list.Add("router      " + RouterName(hub.Server.Routing));
                    for (int k = 0; k < engines.Count; k++)
                        list.Add(string.Create(Inv, $"replica {k + 1}   {engines[k].Running ?? 0:0} run · {engines[k].Waiting ?? 0:0} wait · KV ") + Or(engines[k].KvUsage * 100, "0", "%")
                            + (engines[k].PrefixHitRate is double h ? string.Create(Inv, $" · hits {h * 100:0}%") : " · no lookups yet"));
                }
                break;
            case StackLayers.Docker:
            case StackLayers.Wsl:
                list.Add("no metrics here: this layer only passes the GPU through");
                break;
            case StackLayers.Windows:
                list.Add("driver  " + (hub.DriverVersion ?? (g?.Simulated == true ? "simulated" : "not reported")));
                break;
            case StackLayers.Gpu:
                list.Add("card     " + (g?.Name ?? "not reported"));
                list.Add("memory   " + (g?.MemoryUsedMiB is double u && g.MemoryTotalMiB is double t ? string.Create(Inv, $"{u:#,0} of {t:#,0} MiB") : "not reported"));
                list.Add("busy     " + Or(g?.UtilizationPercent, "0", "%") + " (a kernel running)");
                list.Add("power    " + Or(g?.PowerW, "0", " W"));
                list.Add("weights  " + (hub.WeightsBytes > 0
                    ? (hub.WeightsBytes / (1024.0 * 1024 * 1024)).ToString("0.00", Inv) + " GiB (from the model size)"
                    : "not sized (" + (hub.Server.Model is { Length: > 0 } sm ? sm : "this model") + " isn't in content/models.json)"));
                break;
        }
        return list;
    }

    /// <summary>The simulated card's short name, from its latest GPU sample ("RTX 3070", "H100 SXM").</summary>
    static string SimulatedGpu(ObservatoryHub hub) =>
        hub.Gpu?.Name is { Length: > 0 } n ? System.Text.RegularExpressions.Regex.Replace(n, @"^(NVIDIA\s+)?(GeForce\s+)?", "") : "GPU";

    public void Dispose()
    {
        InvalidateStatic();
        _atlas.Dispose();
        _fill.Dispose(); _stroke.Dispose(); _additive.Dispose(); _atlasNormal.Dispose(); _dash.Dispose(); _dashEffect.Dispose();
        _slab.Dispose(); _t.Dispose(); _path.Dispose();
        _fTitle.Dispose(); _fLabel.Dispose(); _fLabelSmall.Dispose(); _fSmall.Dispose(); _fSmallBold.Dispose(); _fTiny.Dispose(); _fMono.Dispose(); _fMonoSmall.Dispose(); _fBig.Dispose(); _fValue.Dispose(); _fValueSmall.Dispose();
    }
}
