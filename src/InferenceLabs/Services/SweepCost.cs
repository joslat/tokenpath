using System.Globalization;

namespace InferenceLabs;

/// <summary>One level of a concurrency sweep, priced: a million output tokens on a cloud GPU and in electricity, and
/// whether its p95 latencies met the lab's targets (null when the lab sets none).</summary>
public sealed record SweepLevel(int Users, AiperfResult Run, double? Cloud, double? Electricity, double? ItlP95, double? TtftP95, bool? WithinTargets)
{
    /// <summary>What decides "cheaper": the cloud price when there is a throughput, else electricity.</summary>
    public double? Cost => Cloud ?? Electricity;
}

/// <summary>
/// A whole sweep priced at once: every level's cost per million output tokens, the cheapest level that still meets the
/// latency targets, and the cheapest level of all. Batching spreads the GPU's hour (and its watts) over more tokens,
/// so tokens get cheaper with users, until a latency target says stop: that level is what serving really costs.
/// </summary>
public sealed record SweepPricing(IReadOnlyList<SweepLevel> Levels, SweepLevel? Best, SweepLevel? Cheapest, double? ItlTarget, double? TtftTarget)
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    public bool HasTargets => ItlTarget is not null && TtftTarget is not null;

    /// <summary>Prices each error-free level. Targets are p95 ITL and p95 TTFT in ms; null for a lab without them.</summary>
    public static SweepPricing Of(IEnumerable<AiperfResult> points, double kwhPrice, double gpuHourPrice, double? itlTarget, double? ttftTarget)
    {
        bool targets = itlTarget is not null && ttftTarget is not null;
        var levels = points.Where(p => p.ErrorCount == 0).Select(p =>
        {
            var (e, c) = ReportView.CostPerMillion(p.Get("nvidia_energy_per_output_token"), p.Get("output_token_throughput"), kwhPrice, gpuHourPrice);
            double? itl = p.Get("inter_token_latency", "p95"), ttft = p.Get("time_to_first_token", "p95");
            bool? within = targets ? itl <= itlTarget && ttft <= ttftTarget : null;
            return new SweepLevel(p.Concurrency ?? 1, p, c, e, itl, ttft, within);
        }).Where(l => l.Cost is not null).OrderBy(l => l.Users).ToList();
        var cheapest = levels.MinBy(l => l.Cost!.Value);
        var best = targets ? levels.Where(l => l.WithinTargets == true).MinBy(l => l.Cost!.Value) : null;
        return new SweepPricing(levels, best, cheapest, targets ? itlTarget : null, targets ? ttftTarget : null);
    }

    static string Users(int n) => n == 1 ? "1 user" : n.ToString(Inv) + " users";

    string Targets() => string.Create(Inv, $"p95 ITL ≤ {ItlTarget:0.#} ms and p95 TTFT ≤ {TtftTarget:0.#} ms");

    static string Price(SweepLevel l) =>
        (l.Cloud is double c ? ReportView.Money(c) + " on a cloud GPU" : "") +
        (l.Cloud is not null && l.Electricity is not null ? ", " : "") +
        (l.Electricity is double e ? ReportView.Money(e) + " in electricity" : "");

    /// <summary>The sweep in a few sentences: the range of prices, the level to serve at, and what lies past it.</summary>
    public string Describe(string sweep)
    {
        if (Levels.Count < 2 || Cheapest is null) return "";
        var first = Levels[0];
        var last = Levels[^1];
        string unit = first.Cloud is not null ? "on a cloud GPU" : "in electricity";
        var parts = new List<string>
        {
            $"Across {sweep}: a million output tokens cost {ReportView.Money(first.Cost)} at {Users(first.Users)} and " +
            $"{ReportView.Money(last.Cost)} at {Users(last.Users)} {unit}.",
        };
        if (!HasTargets)
        {
            parts.Add($"Cheapest: {Users(Cheapest.Users)}, at {Price(Cheapest)}. Batching spreads the GPU's hour over more tokens.");
            return string.Join(" ", parts);
        }
        if (Best is null)
        {
            string why = first.ItlP95 > ItlTarget ? string.Create(Inv, $"p95 ITL is {first.ItlP95:0.#} ms") : string.Create(Inv, $"p95 TTFT is {first.TtftP95:0} ms");
            parts.Add($"No level meets your targets ({Targets()}): even at {Users(first.Users)} its {why}. Loosen a target, or serve a smaller model.");
            return string.Join(" ", parts);
        }
        string times = first.Cost is double c1 && Best.Cost is double cb && cb > 0 && Best != first
            ? string.Create(Inv, $", {c1 / cb:0.#}× cheaper per token than one user") : "";
        parts.Add($"The cheapest level within your targets ({Targets()}) is {Users(Best.Users)}: {Price(Best)}{times}.");
        if (Cheapest != Best)
        {
            string miss = Cheapest.ItlP95 > ItlTarget
                ? string.Create(Inv, $"p95 ITL of {Cheapest.ItlP95:0.#} ms")
                : string.Create(Inv, $"p95 TTFT of {Cheapest.TtftP95:0} ms");
            double less = (1 - Cheapest.Cost!.Value / Best.Cost!.Value) * 100;
            parts.Add(string.Create(Inv, $"{Users(Cheapest.Users)} would cost {less:0}% less, but its {miss} misses the target: cheaper tokens, slower for each user."));
        }
        else if (Best == last)
            parts.Add("It's also the most users you swept: sweep further to find where the targets break and the price stops falling.");
        return string.Join(" ", parts);
    }
}
