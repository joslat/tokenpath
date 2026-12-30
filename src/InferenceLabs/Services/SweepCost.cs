using System.Globalization;

namespace InferenceLabs;

/// <summary>One level of a concurrency sweep, priced: a million output tokens on a cloud GPU and in electricity, and
/// whether its p95 latencies met the lab's targets (null when the lab sets none).</summary>
public sealed record SweepLevel(int Users, AiperfResult Run, double? Cloud, double? Electricity, double? Itl, double? Ttft, bool? WithinTargets, int Errors = 0)
{
    /// <summary>What decides "cheaper": the cloud price when there is a throughput, else electricity.</summary>
    public double? Cost => Cloud ?? Electricity;
}

/// <summary>
/// A whole sweep priced at once: every level's cost per million output tokens, the cheapest level that still meets the
/// latency targets, and the cheapest level of all. Batching spreads the GPU's hour (and its watts) over more tokens,
/// so tokens get cheaper with users, until a latency target says stop: that level is what serving really costs.
/// </summary>
public sealed record SweepPricing(IReadOnlyList<SweepLevel> Levels, SweepLevel? Best, SweepLevel? Cheapest, double? ItlTarget, double? TtftTarget, string Percentile = "p95")
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public bool HasTargets => ItlTarget is not null && TtftTarget is not null;

    /// <summary>
    /// Prices each level. Targets are ITL and TTFT in ms at <paramref name="percentile"/> (the lab's own: Lab 2 judges
    /// p95, Lab 5's curve p50); null for a lab without them. A price of 0 or less means "no cloud price". A level with
    /// failed requests is kept, but never picked: its throughput isn't what the server held.
    /// </summary>
    public static SweepPricing Of(IEnumerable<AiperfResult> points, double kwhPrice, double gpuHourPrice, double? itlTarget, double? ttftTarget, string percentile = "p95")
    {
        bool targets = itlTarget is not null && ttftTarget is not null;
        var levels = points.Select(p =>
        {
            var (e, c) = ReportView.CostPerMillion(p.Get("nvidia_energy_per_output_token"), p.Get("output_token_throughput"), kwhPrice, gpuHourPrice);
            if (gpuHourPrice <= 0) c = null;
            double? itl = p.Get("inter_token_latency", percentile), ttft = p.Get("time_to_first_token", percentile);
            int errors = p.ErrorCount;
            bool? within = targets ? errors == 0 && itl <= itlTarget && ttft <= ttftTarget : null;
            return new SweepLevel(p.Concurrency ?? 1, p, c, e, itl, ttft, within, errors);
        }).Where(l => l.Cost is not null || l.Errors > 0).OrderBy(l => l.Users).ToList();   // a level that failed outright has no cost, but is still named
        var clean = levels.Where(l => l.Errors == 0).ToList();
        var cheapest = clean.MinBy(l => l.Cost!.Value);
        var best = targets ? clean.Where(l => l.WithinTargets == true).MinBy(l => l.Cost!.Value) : null;
        return new SweepPricing(levels, best, cheapest, targets ? itlTarget : null, targets ? ttftTarget : null, percentile);
    }

    /// <summary>"1 user", "8 users".</summary>
    public static string Users(int n) => n == 1 ? "1 user" : n.ToString(Inv) + " users";

    string Targets() => string.Create(Inv, $"{Percentile} ITL ≤ {ItlTarget:0.#} ms and {Percentile} TTFT ≤ {TtftTarget:0.#} ms");

    static string Price(SweepLevel l) =>
        (l.Cloud is double c ? ReportView.Money(c) + " on a cloud GPU" : "") +
        (l.Cloud is not null && l.Electricity is not null ? ", " : "") +
        (l.Electricity is double e ? ReportView.Money(e) + " in electricity" : "");

    /// <summary>The sweep in a few sentences: the range of prices, the level to serve at, and what lies past it.</summary>
    public string Describe(string sweep)
    {
        var clean = Levels.Where(l => l.Errors == 0).ToList();
        if (clean.Count < 2 || Cheapest is null) return "";
        var first = clean[0];
        var last = clean[^1];
        var failed = Levels.Where(l => l.Errors > 0).ToList();
        string failedSay = failed.Count == 0 ? ""
            : " " + string.Join(", ", failed.Select(l => $"{Users(l.Users)} had {l.Errors} failed request{(l.Errors == 1 ? "" : "s")}")) +
              ": " + (failed.Count == 1 ? "it doesn't" : "they don't") + " count, since a throughput with failures isn't what the server held.";
        string unit = first.Cloud is not null ? "on a cloud GPU" : "in electricity";
        var parts = new List<string>
        {
            $"Across {sweep}: a million output tokens cost {ReportView.Money(first.Cost)} at {Users(first.Users)} and " +
            $"{ReportView.Money(last.Cost)} at {Users(last.Users)} {unit}.",
        };
        if (!HasTargets)
        {
            parts.Add($"Cheapest: {Users(Cheapest.Users)}, at {Price(Cheapest)}. Batching spreads the GPU's hour over more tokens.");
            return string.Join(" ", parts) + failedSay;
        }
        if (Best is null)
        {
            string why = first.Itl > ItlTarget ? string.Create(Inv, $"{Percentile} ITL is {first.Itl:0.#} ms") : string.Create(Inv, $"{Percentile} TTFT is {first.Ttft:0} ms");
            parts.Add($"No level meets your targets ({Targets()}): even at {Users(first.Users)} its {why}. Loosen a target, or serve a smaller model.");
            return string.Join(" ", parts) + failedSay;
        }
        string times = first.Cost is double c1 && Best.Cost is double cb && cb > 0 && Best != first
            ? string.Create(Inv, $", {c1 / cb:0.#}× cheaper per token than at {Users(first.Users)}") : "";
        parts.Add($"The cheapest level within your targets ({Targets()}) is {Users(Best.Users)}: {Price(Best)}{times}.");
        if (Cheapest != Best)
        {
            string miss = Cheapest.Itl > ItlTarget
                ? string.Create(Inv, $"{Percentile} ITL of {Cheapest.Itl:0.#} ms")
                : string.Create(Inv, $"{Percentile} TTFT of {Cheapest.Ttft:0} ms");
            double less = (1 - Cheapest.Cost!.Value / Best.Cost!.Value) * 100;
            parts.Add(string.Create(Inv, $"{Users(Cheapest.Users)} would cost {less:0}% less, but its {miss} misses the target: cheaper tokens, slower for each user."));
        }
        else if (Best == last && !failed.Any(l => l.Users > Best.Users))
            parts.Add("It's also the most users you swept: sweep further to find where the targets break and the price stops falling.");
        return string.Join(" ", parts) + failedSay;
    }
}
