namespace InferenceLabs.Observatory.Model;

/// <summary>
/// One narration card, filled with the numbers of the moment: the host draws it next to <see cref="Target"/> (a region
/// name from <see cref="ObserveRegions"/>) with a spotlight on it. <see cref="Pause"/>: the replay stands still until
/// the user continues (Live and Simulated never pause, so their cues always come with Pause false).
/// </summary>
public sealed record ObserveCue(string Id, string Target, string Title, string Text, bool Pause);

/// <summary>
/// The names of the parts of the Observe page a walkthrough or a narration card can point at.
/// <see cref="Controls.ObservatoryView.TourRegions"/> returns the scene's parts with their boxes (only the ones drawn
/// at this size); <see cref="ObserveBar"/> and <see cref="Road"/> are controls with those names.
/// </summary>
public static class ObserveRegions
{
    public const string Banner = "TourBanner";
    public const string AgentPane = "TourAgentPane";
    public const string Lanes = "TourLanes";
    public const string Transcript = "TourTranscript";
    public const string Spans = "TourSpans";
    public const string Split = "TourSplit";
    public const string Stack = "TourStack";
    public const string Engine = "TourEngine";
    public const string Queue = "TourQueue";
    public const string Batch = "TourBatch";
    public const string KvMeter = "TourKvMeter";
    public const string EngineNumbers = "TourEngineNumbers";
    public const string Gpu = "TourGpu";
    public const string GpuMemory = "TourGpuMemory";
    public const string Metrics = "TourMetrics";
    public const string CardTokens = "TourCardTokens";
    public const string CardRequests = "TourCardRequests";
    public const string CardKv = "TourCardKv";
    public const string CardTtft = "TourCardTtft";
    public const string CardPrefix = "TourCardPrefix";
    /// <summary>The control row (a WrapPanel of that name).</summary>
    public const string ObserveBar = "TourObserveBar";
    /// <summary>The Road to Live strip (a control of that name; only when the host has a local server).</summary>
    public const string Road = "TourRoad";

    /// <summary>Drawn by the scene: what <c>TourRegions()</c> can return.</summary>
    public static readonly IReadOnlyList<string> Scene =
    [
        Banner, AgentPane, Lanes, Transcript, Spans, Split, Stack, Engine, Queue, Batch, KvMeter, EngineNumbers, Gpu, GpuMemory,
        Metrics, CardTokens, CardRequests, CardKv, CardTtft, CardPrefix,
    ];

    /// <summary>Every name a cue may target.</summary>
    public static readonly IReadOnlySet<string> All = new HashSet<string>(Scene.Append(ObserveBar).Append(Road), StringComparer.Ordinal);

    /// <summary>
    /// The bigger region that holds this one, for when it isn't drawn (the transcript hides in a small window) or the
    /// host wants a calmer spotlight. Null for the top-level regions.
    /// </summary>
    public static string? Parent(string name) => name switch
    {
        Lanes or Transcript or Spans or Split => AgentPane,
        Engine or Gpu => Stack,
        Queue or Batch or KvMeter or EngineNumbers => Engine,
        GpuMemory => Gpu,
        CardTokens or CardRequests or CardKv or CardTtft or CardPrefix => Metrics,
        _ => null,
    };
}
