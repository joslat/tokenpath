using System.Globalization;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>
/// Lab 10's report from its script's output: compare rows keyed by kind of request ("free c1", "schema hot c1") read one
/// line each of one step's structured.txt. The numbers here are made up, in the script's exact format.
/// </summary>
public class StructuredOutputReportTests
{
    static string Result(string key, int json, int schema, int fields, double ttft, double itl, int tokens, int n = 20) =>
        string.Create(CultureInfo.InvariantCulture,
            $"result {key}: json {json}/{n}, schema {schema}/{n}, fields {fields}/{3 * n}, cut 0, errors 0, ttft {ttft:0.0} ms, itl {itl:0.00} ms, tokens {tokens}");

    static string Output(double itl1, double itl8, double compile, double first, int freeHot = 17) => string.Join("\n",
        "warm-up: 2 requests without a schema",
        Result("free c1", 20, 20, 50, 24.0, 9.30, 69), Result("free c8", 24, 24, 60, 36.0, 11.00, 69, 24),
        Result("schema c1", 20, 20, 50, 23.0, 9.40, 69), Result("schema c8", 24, 24, 60, 37.0, 11.40, 69, 24),
        Result("fresh c1", 20, 20, 50, 23.0 + compile, 9.45, 69), Result("fresh c8", 24, 24, 60, 38.0 + compile, 11.50, 69, 24),
        Result("free hot c1", freeHot, freeHot, 47, 23.5, 9.50, 72), Result("free hot c8", 22, 22, 58, 36.5, 11.20, 70, 24),
        Result("schema hot c1", 20, 20, 48, 23.5, 9.55, 68), Result("schema hot c8", 24, 24, 59, 38.0, 11.60, 68, 24),
        string.Create(CultureInfo.InvariantCulture, $"result change: itl1 {itl1:+0.0;-0.0}%, itl8 {itl8:+0.0;-0.0}%, compile {compile:+0;-0} ms, first {first:0} ms"));

    static string Run(string root, string step, string text)
    {
        var dir = Path.Combine(root, "lab10", step, "20261230-0130");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "structured.txt"), text + "\n");
        return dir;
    }

    [AvaloniaFact]
    public void The_report_reads_each_kind_of_request_and_each_engine_from_its_line()
    {
        using var tmp = new TempRuns();
        var lab = ContentLoader.LoadLabs().Single(l => l.Id == "lab10");
        var ctx = new LabContext(lab, new AppState(new Glossary()));
        ctx.Notebook.ReportOpened = true;
        foreach (var (step, text) in new[]
                 {
                     ("xgr", Output(0.6, 1.5, 2, 468)), ("guid", Output(1.2, 2.7, 0, 1978)),
                     ("outlines", Output(1.4, 42.8, 840, 1587)), ("small", Output(1.7, 3.6, 6, 859, freeHot: 18)),
                 })
            ctx.Notebook.Runs.Add(new RunRecord { StepId = step, StartedUtc = DateTime.UtcNow, RunDir = Run(tmp.Dir, step, text) });

        var view = new ReportView(ctx);
        var w = new Window { Width = 1400, Height = 1000, Content = view };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        string md = view.Markdown();
        if (Environment.GetEnvironmentVariable("TOKENPATH_DUMP") is { Length: > 0 } dump) File.WriteAllText(dump, md);

        // What the grammar cost: one row per engine, from each step's "result change" line.
        Assert.Contains("| 2. xgrammar, 1.7B | +0.6% | +1.5% | +2 ms | 468 ms |", md);
        Assert.Contains("| 3. llguidance, 1.7B | +1.2% | +2.7% | 0 ms | 1,978 ms |", md);      // zero has no sign
        Assert.Contains("| 4. Outlines, 1.7B | +1.4% | +42.8% | +840 ms | 1,587 ms |", md);
        Assert.Contains("| 5. xgrammar, 0.6B | +1.7% | +3.6% | +6 ms | 859 ms |", md);
        // Every kind of request: rows keyed "free c1" and "free hot c1" read different lines.
        Assert.Contains("| 2. Free, 1 user | 20 | 20 | 50 | 24 ms | 9.30 ms | 69 |", md);
        Assert.Contains("| 2. Free, sampled, 1 user | 17 | 17 | 47 | 24 ms | 9.50 ms | 72 |", md);
        Assert.Contains("| 2. Fresh schema, 8 users | 24 | 24 | 60 | 40 ms | 11.50 ms | 69 |", md);
        // The tiles and the say-it paragraph take xgrammar's numbers.
        Assert.Contains("17 of 20 did; with response_format json_schema, 20 of 20", md);
        Assert.Contains("+0.6% ITL at one user and +1.5% at 8", md);
        Assert.Contains("468 ms with xgrammar and 1,978 ms with llguidance", md);
        Assert.DoesNotContain("{=", md);
        Assert.DoesNotContain("{key}", md);
        Assert.DoesNotContain("{{", md);                                   // row labels and keys fill parameters too
        Assert.Contains("| 2. Schema, 8 users | 24 | 24 | 60 | 37 ms | 11.40 ms | 69 |", md);
        w.Close();
    }
}
