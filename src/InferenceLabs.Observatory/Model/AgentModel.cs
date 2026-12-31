using System.Text;

namespace InferenceLabs.Observatory.Model;

/// <summary>The scripted agent's three steps.</summary>
public enum AgentStep { Plan, Tool, Answer }

/// <summary>What an agent lane is doing now.</summary>
public enum LaneStatus { Idle, WaitingFirstToken, Streaming, RunningTool, Done, Failed, Stopped }

/// <summary>The three kinds of span on the waterfall.</summary>
public enum SpanKind
{
    /// <summary>From sending the request to its first token: waiting in the server's queue, then prefill (TTFT).</summary>
    QueuePrefill,
    /// <summary>From the first token to the last: one token per engine step.</summary>
    Decode,
    /// <summary>The local tool step (no GPU work for this agent).</summary>
    Tool,
}

/// <summary>One timed span of one agent run. Times are seconds on the observatory clock.</summary>
public sealed record AgentSpan(int Agent, AgentStep Step, SpanKind Kind, double Start, double End,
    int Tokens = 0, int? PromptTokens = null, int? CachedTokens = null)
{
    public double Duration => Math.Max(0, End - Start);
    /// <summary>The call or the tool step was stopped, or failed, before it finished: the span ends where it was cut.</summary>
    public bool Cut { get; init; }
}

/// <summary>Token counts the server reported at the end of a stream (the usage chunk).</summary>
public sealed record Usage(int PromptTokens, int CompletionTokens, int? CachedTokens);

/// <summary>
/// Live state of one agent in the current batch. Mutated by the agent under <see cref="ObservatoryHub.Sync"/>;
/// the painter reads it under the same lock.
/// </summary>
public sealed class AgentLane
{
    public AgentLane(int index) => Index = index;

    public int Index { get; }
    public AgentStep Step { get; internal set; } = AgentStep.Plan;
    public LaneStatus Status { get; internal set; } = LaneStatus.Idle;
    public List<AgentSpan> Spans { get; } = [];
    public StringBuilder Transcript { get; } = new();
    /// <summary>Bumped on every change, so the painter can cache wrapped text.</summary>
    public int Version { get; internal set; }
    public int CallTokens { get; internal set; }
    public double CallStartedAt { get; internal set; }
    public double? FirstTokenAt { get; internal set; }
    public double? LastTokenAt { get; internal set; }
    public double StartedAt { get; internal set; }
    public double? FinishedAt { get; internal set; }
    public double? ToolStartedAt { get; internal set; }
    public int EstimatedPromptTokens { get; internal set; }
    public Usage? LastUsage { get; internal set; }
    public string? Error { get; internal set; }
    public string Plan { get; internal set; } = "";
    public string ToolResult { get; internal set; } = "";
    public string Answer { get; internal set; } = "";
    public List<(AgentStep Step, Usage Usage)> Usages { get; } = [];
    /// <summary>With two replicas: the replica (0-based) the router sent this agent's latest call to, or null.</summary>
    public int? Replica { get; internal set; }
    /// <summary>With two replicas: a bit per replica this agent's calls went to in this run (3 = both).</summary>
    public int ReplicasUsed { get; internal set; }

    public bool Active => Status is LaneStatus.WaitingFirstToken or LaneStatus.Streaming or LaneStatus.RunningTool;
}

/// <summary>What the painter consumes from the agent side, in order (render thread drains them).</summary>
public enum VisualEventKind : byte
{
    BatchStarted,
    RequestSent,
    FirstToken,
    Tokens,
    RequestDone,
    RequestFailed,
    ToolStarted,
    ToolFinished,
    /// <summary>Every request leaves the picture (a replay starts or ends): the scene drops what it was drawing.</summary>
    Cleared,
    /// <summary>With two replicas, the router picked one for a request.</summary>
    Routed,
}

/// <summary>
/// A compact event for the visuals. <see cref="A"/>, <see cref="B"/>, <see cref="C"/> carry kind-specific numbers:
/// RequestSent: estimated prompt tokens, max tokens; Tokens: count; RequestDone: prompt, completion, cached (−1 = not reported);
/// Routed: the replica (0-based).
/// </summary>
public readonly record struct VisualEvent(VisualEventKind Kind, int Agent, long RequestId, AgentStep Step, int A, int B, int C, double At);
