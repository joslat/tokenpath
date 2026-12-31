using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using InferenceLabs.Observatory.Model;
using InferenceLabs.Observatory.Simulation;
using InferenceLabs.Observatory.Sources;

namespace InferenceLabs.Observatory.Agent;

public sealed record DemoAgentOptions
{
    public int PlanMaxTokens { get; init; } = AgentScript.PlanMaxTokens;
    public int AnswerMaxTokens { get; init; } = AgentScript.AnswerMaxTokens;
    /// <summary>
    /// A fixed demo pause in the tool step. The tool itself takes microseconds; the pause stands in for a real tool
    /// call and makes the step visible (the GPU does nothing for this agent meanwhile). The page labels it a demo pause.
    /// </summary>
    public TimeSpan ToolDelay { get; init; } = TimeSpan.FromMilliseconds(600);
    public double WeightsBytes { get; init; } = 1.2e9;
    public double BandwidthBytesPerSecond { get; init; } = 448e9;
}

/// <summary>
/// The scripted demo agent: plan (one streamed call) → a local tool → answer (a second streamed call that
/// includes the tool result). Every call shares the system prompt and the first user message, so the
/// answer call's prompt starts with the plan call's prompt: a prefix-cache hit by construction.
/// </summary>
public static class DemoAgent
{
    public static async Task RunAsync(int agent, IChatBackend backend, string model, ObservatoryHub hub, DemoAgentOptions? options, CancellationToken ct)
    {
        var o = options ?? new DemoAgentOptions();
        try
        {
            var system = new ChatMessage("system", AgentScript.SystemPrompt);
            var task = new ChatMessage("user", AgentScript.PlanUserMessage(agent));
            string plan = await CallAsync(agent, AgentStep.Plan, [system, task], o.PlanMaxTokens, backend, model, hub, ct).ConfigureAwait(false);

            hub.ToolStarted(agent);
            var result = AgentScript.Analyse(AgentScript.CaseLog(agent), o.WeightsBytes, o.BandwidthBytesPerSecond);
            if (o.ToolDelay > TimeSpan.Zero) await HubDelay(hub, o.ToolDelay, ct).ConfigureAwait(false);
            hub.ToolFinished(agent, result.ToString());

            await CallAsync(agent, AgentStep.Answer,
                [system, task, new ChatMessage("assistant", plan), new ChatMessage("user", AgentScript.AnswerUserMessage(result.ToString()))],
                o.AnswerMaxTokens, backend, model, hub, ct).ConfigureAwait(false);
            hub.AgentFinished(agent, LaneStatus.Done);
        }
        catch (OperationCanceledException)
        {
            hub.AgentFinished(agent, LaneStatus.Stopped);
        }
        catch (Exception e)
        {
            // An agent run reports its failure on its lane; it never takes the page down.
            hub.AgentFinished(agent, LaneStatus.Failed, Describe(e));
        }
    }

    /// <summary>Wait in hub time, so the tool keeps its length in slow time (the hub clock may run slower than the wall's).</summary>
    static async Task HubDelay(ObservatoryHub hub, TimeSpan delay, CancellationToken ct)
    {
        double until = hub.Now + delay.TotalSeconds;
        while (hub.Now < until)
        {
            double left = (until - hub.Now) / Math.Max(hub.Clock.Rate, 0.05);
            await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(left, 0.005, 0.05)), ct).ConfigureAwait(false);
        }
    }

    /// <summary>One line for a lane: what went wrong, in plain words (a server that went away is the common case).</summary>
    public static string Describe(Exception e)
    {
        string text = e switch
        {
            HttpRequestException { InnerException: SocketException { SocketErrorCode: SocketError.ConnectionRefused } } => "the server is not answering (connection refused)",
            HttpRequestException { InnerException: SocketException s } => $"could not reach the server ({s.SocketErrorCode})",
            HttpRequestException { InnerException: IOException } or IOException => "the server closed the connection (did it stop?)",
            HttpRequestException { InnerException: { } inner } => inner.Message,
            _ => e.Message,
        };
        return text.Trim().TrimEnd('.');
    }

    static async Task<string> CallAsync(int agent, AgentStep step, List<ChatMessage> messages, int maxTokens,
        IChatBackend backend, string model, ObservatoryHub hub, CancellationToken ct)
    {
        long id = hub.CallStarted(agent, step, PseudoTokenizer.Count(messages), maxTokens);
        var text = new StringBuilder();
        Usage? usage = null;
        try
        {
            await foreach (var e in backend.StreamAsync(new ChatRequest(model, messages, maxTokens, $"agent{agent + 1}.{step}") { CallId = id }, ct).ConfigureAwait(false))
            {
                switch (e)
                {
                    case ContentDelta d:
                        if (!d.Reasoning) text.Append(d.Text);
                        hub.Tokens(id, d.Text);
                        break;
                    case UsageReport u:
                        usage = u.Usage;
                        break;
                }
            }
        }
        catch (OperationCanceledException)
        {
            hub.CallFailed(id, "stopped", cancelled: true);
            throw;
        }
        catch (Exception e)
        {
            hub.CallFailed(id, Describe(e), cancelled: false);
            throw;
        }
        hub.CallFinished(id, usage, text.ToString());
        return text.ToString();
    }
}

/// <summary>Writes one batch of agent runs (every span, the texts and the usage) to a JSON file.</summary>
public static class TraceWriter
{
    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    public static string Write(string folder, ObservatoryHub hub, DateTimeOffset startedWall)
    {
        Directory.CreateDirectory(folder);
        var server = hub.Server;
        object doc;
        lock (hub.Sync)
        {
            double t0 = hub.BatchStartedAt;
            doc = new
            {
                Kind = "inference-labs.observe.trace/1",
                Started = startedWall.ToString("o"),
                Mode = server.Mode.ToString(),
                server.Endpoint,
                server.Model,
                Server = server.Kind + (server.Version is null ? "" : " " + server.Version),
                Agents = hub.Lanes.Count,
                Script = "plan (max 80 tokens) -> local tool -> answer (max 160 tokens); shared system prompt",
                // The tool step's time is this fixed pause, not measured work: the tool itself takes microseconds.
                ToolDelayMs = Math.Round(hub.ToolPause.TotalMilliseconds),
                DurationMs = Math.Round(((hub.BatchFinishedAt ?? hub.Now) - t0) * 1000, 1),
                Runs = hub.Lanes.Select(l => new
                {
                    Agent = l.Index + 1,
                    Status = l.Status.ToString(),
                    l.Error,
                    Scenario = AgentScript.ScenarioFor(l.Index),
                    Spans = l.Spans.Select(s => new
                    {
                        Step = s.Step.ToString().ToLowerInvariant(),
                        Kind = s.Kind switch { SpanKind.QueuePrefill => "queue+prefill (ttft)", SpanKind.Decode => "decode", _ => "tool" },
                        StartMs = Math.Round((s.Start - t0) * 1000, 1),
                        EndMs = Math.Round((s.End - t0) * 1000, 1),
                        DurationMs = Math.Round(s.Duration * 1000, 1),
                        Tokens = s.Kind == SpanKind.Decode ? s.Tokens : (int?)null,
                        ItlMs = s.Kind == SpanKind.Decode && s.Tokens > 1 ? Math.Round(s.Duration * 1000 / (s.Tokens - 1), 2) : (double?)null,
                        s.PromptTokens,
                        s.CachedTokens,
                        Cut = s.Cut ? true : (bool?)null,
                    }).ToList(),
                    Usage = l.Usages.Select(u => new { Step = u.Step.ToString().ToLowerInvariant(), u.Usage.PromptTokens, u.Usage.CompletionTokens, u.Usage.CachedTokens }).ToList(),
                    l.Plan,
                    l.ToolResult,
                    l.Answer,
                }).ToList(),
            };
        }
        string path = Path.Combine(folder, $"observe-{startedWall.LocalDateTime:yyyyMMdd-HHmmss}-{hub.Lanes.Count}agents-{server.Mode.ToString().ToLowerInvariant()}.json");
        File.WriteAllText(path, JsonSerializer.Serialize(doc, Json));
        return path;
    }
}
