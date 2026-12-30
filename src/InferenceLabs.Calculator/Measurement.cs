namespace InferenceLabs.Calculator;

/// <summary>
/// A benchmark the host hands in, for example a lab's run: what one copy held within the targets, and, when the host
/// knows them, the run's request lengths, the GPUs that copy used, and the energy it drew per output token.
/// </summary>
public sealed record Measurement(double RequestsPerSecond, string Source)
{
    /// <summary>The run's mean output tokens per request.</summary>
    public double? OutputTokens { get; init; }
    /// <summary>The run's mean input tokens per request.</summary>
    public double? InputTokens { get; init; }
    /// <summary>GPUs the measured copy ran on (1, 2, 4 or 8).</summary>
    public int? Gpus { get; init; }
    /// <summary>The measured GPU's name, for the text.</summary>
    public string? Gpu { get; init; }
    /// <summary>Energy per output token in millijoules: the whole GPU's draw during the run.</summary>
    public double? MjPerOutputToken { get; init; }
    /// <summary>The price of a kWh the host's report used, in the same currency as the Calculator's GPU-hour.</summary>
    public double? KwhPrice { get; init; }
}
