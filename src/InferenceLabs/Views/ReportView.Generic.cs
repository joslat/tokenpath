using System.Globalization;
using System.Text.RegularExpressions;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>
/// Report sections declared in a lab's JSON (Values, Report, Say), for the labs that don't need their own code:
/// tiles, run-by-run comparisons with a bar chart, and concurrency sweeps side by side.
/// </summary>
public sealed partial class ReportView
{
    readonly Dictionary<string, (double? n, string? s)> _vals = new();

    /// <summary>Set while the report is built: steps a shared result reads that different starts of one server
    /// answered, as the reason it isn't offered.</summary>
    string? _split;

    /// <summary>Set while the report is built: for each pinned server, the measured steps its pinned start answered.</summary>
    readonly Dictionary<string, List<string>> _answered = new();

    /// <summary>
    /// Pins, for the whole report build (RefreshCore), each server a lab's share block maps to the start that answered
    /// its measurements, so every section, the predictions and the shared JSON quote the same KV cache even after a
    /// later start (each start sizes it from the memory free then). Labs share one result at most.
    /// </summary>
    void PinAnsweringStarts()
    {
        _split = null;
        _answered.Clear();
        var share = _ctx.Lab.Report.FirstOrDefault(b => b.Type == "share")?.Share;
        _noteServer = share?.Server;
        _ctx.Pinned = share is null ? null : AnsweringStarts(share, out _split);
    }

    /// <summary>The server the report header's note describes: the share block's own (the model and KV cache).</summary>
    string? _noteServer;

    void Unpin()
    {
        _ctx.Pinned = null;
        _answered.Clear();
        _vals.Clear();
    }

    /// <summary>Builds every declared section; returns the filled "say it" paragraph.</summary>
    string GenericSections()
    {
        _vals.Clear();
        foreach (var b in _ctx.Lab.Report)
        {
            var title = H(Fill(b.Title));
            var sub = Fill(b.Sub);
            switch (b.Type)
            {
                case "tiles": _root.Children.Add(Section(title, sub, TilesBlock(b, title))); break;
                case "compare": _root.Children.Add(Section(title, sub, CompareBlock(b, title))); break;
                case "sweeps": _root.Children.Add(Section(title, sub, SweepsBlock(b, title))); break;
                case "csv": _root.Children.Add(Section(title, sub, CsvBlock(b))); break;
                case "share" when b.Share is { } share:
                    var result = LabResultFrom(share);
                    _root.Children.Add(ShareSection(title, sub, result.Problem(share), result.ToJson(), LabResult.Folder(_ctx.Lab.Id),
                        $"community/results/{_ctx.Lab.Id}", result.FileName(), Fill(share.Summary)));
                    break;
                default:
                    var text = Fill(b.Text);
                    _root.Children.Add(Section(title, sub, Ui.Card(RichText.Build(text, _ctx.Glossary, 15), 16)));
                    _md.AppendLine($"## {MdH(title)}").AppendLine().AppendLine(text).AppendLine();
                    break;
            }
        }
        return Fill(_ctx.Lab.Say);
    }

    // ---------------------------------------------------------- the card's result, for community/results

    /// <summary>
    /// The result a "share" block declares, from your runs: the card and driver Setup read with nvidia-smi, vLLM's
    /// version from the Ready check, the model as the server ran it, the settings and the numbers.
    /// </summary>
    LabResult LabResultFrom(ReportShare sh)
    {
        var reading = InferenceSizer.Core.GpuReading.Parse(_ctx.App.Ready.Gpu);
        var card = reading is null ? null : _ctx.App.Gpus.Match(reading);
        var steps = sh.Results.SelectMany(f => StepsOf(f.Value)).Distinct().ToList();
        // Built inside RefreshCore, with each server pinned to the start that answered (PinAnsweringStarts).
        var runs = steps.Select(_ctx.RunOf).OfType<RunRecord>().ToList();
        string modelStep = sh.Server ?? steps.FirstOrDefault() ?? "";
        string model = _ctx.ParamAtRun(sh.Model, modelStep).Trim();

        var settings = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var f in sh.Settings)
            if (Val(f.Value).n is double v && double.IsFinite(v)) settings[f.Key] = Math.Round(v, 3);
        var results = new SortedDictionary<string, double>(StringComparer.Ordinal);
        foreach (var f in sh.Results)
            if (Val(f.Value).n is double v && double.IsFinite(v)) results[f.Key] = Math.Round(v, 3);

        return new LabResult
        {
            Lab = _ctx.Lab.Id,
            Card = reading?.Name ?? "",
            CardId = card?.Id,
            MemoryGb = reading is { MemoryMiB: > 0 } r ? Math.Round(r.MemoryMiB / 1024, 1) : 0,
            Driver = reading?.Driver ?? "",
            Engine = CardResult.EngineFrom(_ctx.MeasureText(@"out:^vLLM (\S+)", sh.EngineStep), null),
            Date = (runs.Count > 0 ? runs.Min(x => x.StartedUtc).ToLocalTime() : DateTime.Now).ToString("yyyy-MM-dd", Inv),
            Model = model,
            Settings = settings,
            Results = results,
            Missing = WrongServer(sh) ?? _split ?? MixedRuns(sh, model, steps),
            EngineHint = $"run {Titled(sh.EngineStep)} again",
        };
    }

    /// <summary>
    /// For each server a share block maps, the start that answered its measured steps' latest runs, to read its model
    /// and log at; split names steps that different starts of one server answered (each start has its own model,
    /// settings and KV cache), which no single figure can describe.
    /// </summary>
    Dictionary<string, RunRecord>? AnsweringStarts(ReportShare sh, out string? split)
    {
        var pins = new Dictionary<string, RunRecord>();
        split = null;
        foreach (var server in sh.Served.Values.Distinct())
        {
            var answered = sh.Served.Where(kv => kv.Value == server).OrderBy(kv => _ctx.StepNumber(kv.Key))
                .Select(kv => (Step: kv.Key, By: _ctx.Notebook.Latest(kv.Key) is { } run ? AnsweredBy(sh, run) : null))
                .Where(x => x.By?.StepId == server).ToList();
            var starts = answered.Select(x => x.By!).Distinct().ToList();
            if (starts.Count == 1) { pins[server] = starts[0]; _answered[server] = answered.Select(x => x.Step).ToList(); }
            else if (starts.Count > 1)
                split ??= $"{StepList(answered.Select(x => x.Step).ToList())} ran against different starts of {Titled(server)}, each with its own model, settings and KV cache (sized from the memory free at that start): run them again after one start";
        }
        return pins.Count > 0 ? pins : null;
    }

    /// <summary>The server run that answered a measured step's run: the last of the share block's servers (or rivals)
    /// ready before it.</summary>
    RunRecord? AnsweredBy(ReportShare sh, RunRecord run)
    {
        var servers = sh.Rivals.Concat(sh.Served.Values).ToHashSet();
        return _ctx.Notebook.Runs.Where(r => servers.Contains(r.StepId) && r.ExitCode == 0 && r.StartedUtc <= run.StartedUtc)
            .MaxBy(r => r.StartedUtc);
    }

    /// <summary>The steps a named value reads, through the values it's computed from.</summary>
    IEnumerable<string> StepsOf(string name, int depth = 0)
    {
        if (depth > 8 || !_ctx.Lab.Values.TryGetValue(name, out var d)) yield break;
        if (d.Op is { Length: > 0 })
        {
            foreach (var s in StepsOf(d.A ?? "", depth + 1)) yield return s;
            foreach (var s in StepsOf(d.B ?? "", depth + 1)) yield return s;
        }
        else if (d.Step is { Length: > 0 } st && d.Param is not { Length: > 0 }) yield return st;
    }

    /// <summary>A measured step whose latest run another server answered (the last server ready before it wasn't the
    /// one the share block names for it), or that no server answered, as the reason the result isn't offered.</summary>
    string? WrongServer(ReportShare sh)
    {
        foreach (var (step, server) in sh.Served.OrderBy(kv => _ctx.StepNumber(kv.Key)))
        {
            if (_ctx.Notebook.Latest(step) is not RunRecord run) continue;
            var by = AnsweredBy(sh, run);
            int n = _ctx.StepNumber(step), v = _ctx.StepNumber(server);
            if (by is null) return $"step {n} ran with no server of this lab ready before it: start {Titled(server)}, then run step {n} again";
            if (by.StepId != server) return $"step {n} ran against {Titled(by.StepId)}, not {Titled(server)}: start step {v}, then run step {n} again";
        }
        return null;
    }

    /// <summary>
    /// A step the result reads, or a server it maps, whose latest run used another model or another value of a shared
    /// setting than the result says (its command uses that parameter): Lab 3's step 6 left from an earlier model, or
    /// station 1's floor from one. Runs recorded before parameters were kept aren't checked.
    /// </summary>
    string? MixedRuns(ReportShare sh, string model, IEnumerable<string> steps)
    {
        // Each expected value with where it comes from, so the message can say which run sets the standard.
        string From(string? step)
        {
            if (step is not { Length: > 0 } s || _ctx.RunOf(s)?.Params is null) return "the current value";
            // A pinned server: the start that answered these steps, which may not be its latest.
            if (_ctx.Pinned?.ContainsKey(s) == true)
                return $"as step {_ctx.StepNumber(s)} ran for {Numbers(_answered.GetValueOrDefault(s) ?? [])}";
            return $"as step {_ctx.StepNumber(s)} ran";
        }
        var expected = new List<(string Param, string Label, string Value, string From)> { (sh.Model, "the model", model, From(sh.Server ?? steps.FirstOrDefault())) };
        foreach (var f in sh.Settings)
            if (_ctx.Lab.Values.TryGetValue(f.Value, out var d) && d.Param is { Length: > 0 } p && d.Op is not { Length: > 0 })
                expected.Add((p, $"\"{f.Label}\"", _ctx.ParamAtRun(p, d.Step).Trim(), From(d.Step)));
        var stale = new List<string>();
        string? why = null;
        (string Param, string Label, string Value)? first = null;
        foreach (var step in steps.Concat(sh.Served.Values).Distinct().OrderBy(_ctx.StepNumber))
        {
            if (_ctx.RunOf(step)?.Params is not { } ps) continue;
            string cmd = _ctx.Lab.Step(step) is { } sd ? _ctx.CommandFor(sd) : "";
            foreach (var (p, label, value, from) in expected)
                if (Regex.IsMatch(cmd, @"\{\{" + Regex.Escape(p) + @"(\.\w+)?\}\}") && ps.TryGetValue(p, out var at) && at.Trim() != value)
                {
                    stale.Add(step);
                    why ??= $"{label} {at.Trim()}, not {value} ({from})";
                    first ??= (p, label, value);
                    break;
                }
        }
        if (stale.Count == 0) return null;
        // When the box has moved on from the expected value, running again as it stands would repeat the mismatch.
        var (fp, fl, fv) = first!.Value;
        string again(string which) => _ctx.Param(fp).Trim() != fv
            ? $"set {fl} back to {fv} and run {which} again"
            : $"run {which} again with the same values";
        if (stale.Count == 1) return $"{Titled(stale[0])} ran with {why}: {again("it")}";
        var rest = stale.Skip(1).ToList();
        return $"{Titled(stale[0])} ran with {why}; {Numbers(rest)} {(rest.Count == 1 ? "differs" : "differ")} in it or another setting: {again(Numbers(stale))}";
    }

    /// <summary>"step 6", or "steps 5 and 6", for a message.</summary>
    string Numbers(List<string> ids) => ids.Count == 0 ? "its steps" : ids.Count == 1 ? $"step {_ctx.StepNumber(ids[0])}"
        : "steps " + string.Join(", ", ids.Take(ids.Count - 1).Select(id => _ctx.StepNumber(id).ToString(Inv))) + " and " + _ctx.StepNumber(ids[^1]).ToString(Inv);

    /// <summary>"step 3 (Agents sharing one prefix)", or "steps 3 and 6", for a message.</summary>
    string StepList(List<string> ids) => ids.Count == 1 ? Titled(ids[0])
        : "steps " + string.Join(", ", ids.Take(ids.Count - 1).Select(id => _ctx.StepNumber(id).ToString(Inv))) + " and " + _ctx.StepNumber(ids[^1]).ToString(Inv);

    /// <summary>"step 11 (Serve the model with vLLM)": a step as the share messages name it.</summary>
    string Titled(string id) => $"step {_ctx.StepNumber(id)} ({_ctx.Lab.Step(id)?.Title})";

    // ---------------------------------------------------------- values

    readonly HashSet<string> _filling = new();

    /// <summary>One named value from your runs, outside a report build (the explain-it-back panel, pointers).</summary>
    public (double? n, string? s) ValueOf(string name)
    {
        _vals.Clear();
        var v = Val(name);
        _vals.Clear();
        return v;
    }

    (double? n, string? s) Val(string name, int depth = 0)
    {
        if (_vals.TryGetValue(name, out var hit)) return hit;
        // {=gpu}: the card the labs use, for sentences such as "on my RTX 3070" (a lab may define its own "gpu").
        if (name == "gpu" && !_ctx.Lab.Values.ContainsKey("gpu"))
            return (null, InferenceSizer.Core.GpuProfile.ShortName(_ctx.App.Gpu?.Name ?? "") is { Length: > 0 } g ? g : "GPU");
        if (depth > 8 || !_ctx.Lab.Values.TryGetValue(name, out var d)) return (null, null);
        (double? n, string? s) v = (null, null);
        if (d.Op is "lt" or "ge")
        {
            if (!_filling.Add(name)) return (null, null); // a template that refers to itself
            var a = Val(d.A ?? "", depth + 1).n;
            var b = Val(d.B ?? "", depth + 1).n;
            if (a is double x && b is double y)
                v.s = Fill((d.Op == "lt" ? x < y : x >= y) ? d.Then ?? "" : d.Else ?? "");
            _filling.Remove(name);
        }
        else if (d.Op is { Length: > 0 } op)
        {
            var a = Val(d.A ?? "", depth + 1).n;
            var b = Val(d.B ?? "", depth + 1).n;
            if (a is double x && b is double y)
                v.n = op switch
                {
                    "ratio" => y != 0 ? x / y : null,
                    "pct" => y != 0 ? (x - y) / y * 100 : null,
                    "diff" => x - y,
                    "sum" => x + y,
                    "mul" => x * y,
                    _ => null,
                };
        }
        else if (d.Param is { Length: > 0 } p)
            v.n = double.TryParse(_ctx.ParamAtRun(p, d.Step), NumberStyles.Float, Inv, out var pv) ? pv : null;
        else if (d.Const is double c) v.n = c;
        else if (d.Text is { Length: > 0 } t) v.s = _ctx.MeasureText(t, d.Step ?? "");
        else if (d.Metric is { Length: > 0 } m) v.n = _ctx.Measure(m, d.Step ?? "");
        _vals[name] = v;
        return v;
    }

    /// <summary>A value as this lab's report prints it (its tile, or the format in a sentence that uses it), or null
    /// when the report never prints it.</summary>
    public string? Formatted(string name, double v, string? unit)
    {
        var lab = _ctx.Lab;
        foreach (var b in lab.Report)
            foreach (var t in b.Tiles)
                if (t.Value == name) return FmtNum(v, t.Fmt, t.Unit);
        var rx = new System.Text.RegularExpressions.Regex(@"\{=" + System.Text.RegularExpressions.Regex.Escape(name) + @":([^}]*)\}");
        var texts = lab.Report.SelectMany(b => new[] { b.Text, b.Sub }.Concat(b.Tiles.Select(t => t.Sub)))
            .Append(lab.Say).Concat(lab.CannotConclude);
        foreach (var s in texts)
            if (!string.IsNullOrEmpty(s) && rx.Match(s) is { Success: true } m)
            {
                var f = m.Groups[1].Value;
                var txt = FmtNum(v, f);
                return unit switch
                {
                    "%" => txt + "%",
                    "×" or "x" => f.StartsWith('x') ? txt : "×" + txt,
                    null or "" => txt,
                    _ => txt + " " + unit,
                };
            }
        return null;
    }

    /// <summary>"0.0", "#,0", "x0.00" (a × in front), "%0" (a % after); empty: digits by size.</summary>
    static string FmtNum(double v, string fmt, string unit = "")
    {
        string pre = "", post = "";
        bool times = false, plus = false;
        // Markers in front of the .NET format, in any order: x (a ratio: ×), % (append %, no scaling), + (sign on gains).
        while (fmt.Length > 0 && fmt[0] is 'x' or '%' or '+')
        {
            if (fmt[0] == 'x') times = true; else if (fmt[0] == '%') post = "%"; else plus = true;
            fmt = fmt[1..];
        }
        if (times) pre = "×";
        if (plus && v > 0) pre += "+";
        if (fmt.Length == 0) fmt = Math.Abs(v) >= 100 ? "#,0" : Math.Abs(v) >= 10 ? "0.0" : "0.00";
        var num = v.ToString(fmt, Inv);
        if (num.StartsWith('-') && !num.Any(ch => ch is >= '1' and <= '9')) num = num[1..];   // -0.4 at "0" is "-0": show "0"
        var s = pre + num + post;
        return unit.Length > 0 ? $"{s} {unit}" : s;
    }

    string Show((double? n, string? s) v, string fmt, string unit) =>
        v.s is { Length: > 0 } s ? s : v.n is double n ? FmtNum(n, fmt, unit) : "–";

    /// <summary>Fills a report text: {{param}} with the parameter's value, {=name} and {=name:format} with a computed value;
    /// a missing value becomes X, as in Labs 1 and 2.</summary>
    /// <summary>A compare row's key with its parameters as the step ran with them and as the script printed them:
    /// 15000, not the 15,000 prose shows.</summary>
    string RawKey(string key, string step) =>
        Regex.Replace(key, @"\{\{(\w+)\}\}", m => _ctx.Lab.Params.Any(p => p.Id == m.Groups[1].Value) ? _ctx.ParamAtRun(m.Groups[1].Value, step) : m.Value);

    string Fill(string template) =>
        Regex.Replace(_ctx.Prose(template ?? ""), @"\{=([\w-]+)(?::([^}]+))?\}", m =>
        {
            var v = Val(m.Groups[1].Value);
            if (v.s is { Length: > 0 } s) return s;
            return v.n is double n ? FmtNum(n, m.Groups[2].Success ? m.Groups[2].Value : "") : "X";
        });

    // ---------------------------------------------------------- blocks

    Control TilesBlock(ReportBlock b, string title)
    {
        var wrap = new WrapPanel();
        _md.AppendLine($"## {MdH(title)}").AppendLine();
        foreach (var t in b.Tiles)
        {
            var value = Show(Val(t.Value), t.Fmt, t.Unit);
            var sub = Fill(t.Sub);
            var card = Ui.Card(Ui.V(2, Ui.T(Fill(t.Label), 13, Skin.Soft), Ui.T(value, value.Length > 14 ? 17 : 26, Skin.Ink, FontWeight.SemiBold, wrap: value.Length > 14), Ui.T(sub, 12.5, Skin.Dim)), 16, Skin.Panel);
            card.Width = 262;
            card.Margin = new Thickness(0, 0, 12, 12);
            wrap.Children.Add(card);
            _md.AppendLine($"- {Fill(t.Label)}: {value}{(sub.Length > 0 ? $" ({sub})" : "")}");
        }
        _md.AppendLine();
        return wrap;
    }

    string Cell(ReportCol c, string step, string? key = null)
    {
        if (c.Text is { Length: > 0 } t) return _ctx.MeasureText(Keyed(t, key), step) ?? "–";
        return _ctx.Measure(Keyed(c.Metric ?? "", key), step) is double v ? FmtNum(v, c.Fmt, c.Unit) : "–";
    }

    /// <summary>A row's key in a column's metric: {key} becomes the row's key, regex-escaped.</summary>
    static string Keyed(string metric, string? key) =>
        key is null ? metric : metric.Replace("{key}", System.Text.RegularExpressions.Regex.Escape(key), StringComparison.Ordinal);

    Control CompareBlock(ReportBlock b, string title)
    {
        var head = new[] { "Run" }.Concat(b.Cols.Select(c => Fill(c.Label))).ToArray();
        var rows = new List<string[]>();
        foreach (var r in b.Rows)
        {
            var hasRun = _ctx.Notebook.Latest(r.Step) != null;
            string? key = r.Key is null ? null : RawKey(r.Key, r.Step);   // a key may name a parameter: "schema c{{users}}"
            rows.Add(new[] { $"{_ctx.StepNumber(r.Step)}. {Fill(r.Label)}" }
                .Concat(b.Cols.Select(c => hasRun ? Cell(c, r.Step, key) : "–")).ToArray());
        }
        var widths = "2.2*" + string.Concat(b.Cols.Select(_ => ",1*"));
        var parts = new List<Control> { Table(head, rows, widths) };
        if (b.Bar is ReportCol bar)
        {
            var chart = new BarChart { Title = Fill(bar.Label), Unit = bar.Unit, EmptyText = "Run the steps above first." };
            foreach (var r in b.Rows)
                if (_ctx.Notebook.Latest(r.Step) != null && _ctx.Measure(Keyed(bar.Metric ?? "", r.Key is null ? null : RawKey(r.Key, r.Step)), r.Step) is double v)
                    chart.Bars.Add(new BarItem($"{_ctx.StepNumber(r.Step)}. {Fill(r.Label)}", v, FmtNum(v, bar.Fmt, bar.Unit)));
            parts.Add(Ui.Card(chart, 14));
        }
        MdTable(MdH(title), head, rows);
        return Ui.V(14, parts.ToArray());
    }

    /// <summary>Each series: rows of a CSV file in its step's latest run, plotted X against Y and joined in X order.</summary>
    Control CsvBlock(ReportBlock b)
    {
        var brushes = new[] { Skin.S1, Skin.S2, Skin.S3 };
        var chart = new ScatterChart { Title = b.Text.Length > 0 ? Fill(b.Text) : $"{b.YTitle} against {b.XTitle}", XTitle = b.XTitle, YTitle = b.YTitle, EmptyText = "Run the steps above first.", Height = 320 };
        for (int i = 0; i < b.Series.Count; i++)
        {
            var se = b.Series[i];
            var cs = new ChartSeries { Name = se.Label, Brush = brushes[i % brushes.Length], Connect = true };
            foreach (var (x, y) in CsvPoints(se.Step, se.File ?? "", b.X, b.Y).OrderBy(p => p.x))
                cs.Points.Add(new ChartPoint(x, y, $"{se.Label}\n{FmtNum(y, "")} {b.YTitle} at {FmtNum(x, "")} {b.XTitle}"));
            chart.Series.Add(cs);
        }
        return Ui.Card(chart, 14);
    }

    List<(double x, double y)> CsvPoints(string step, string glob, string xCol, string yCol)
    {
        var pts = new List<(double, double)>();
        try
        {
            var rec = _ctx.Notebook.Latest(step);
            if (rec == null) return pts;
            var dir = Paths.ResolveRunDir(rec.RunDir);
            bool deep = glob.StartsWith("**/");
            var pattern = deep ? glob[3..] : glob;
            // "**/agg/pareto.csv": match the file name anywhere, then keep paths that end with the rest.
            var name = Path.GetFileName(pattern);
            var tail = pattern.Replace('\\', '/');
            var file = Directory.EnumerateFiles(dir, name, deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .FirstOrDefault(f => f.Replace('\\', '/').EndsWith("/" + tail) || Path.GetFileName(f) == tail);
            if (file == null) return pts;
            var lines = File.ReadAllLines(file);
            if (lines.Length < 2) return pts;
            var head = lines[0].Split(',');
            int xi = Array.IndexOf(head, xCol), yi = Array.IndexOf(head, yCol);
            if (xi < 0 || yi < 0) return pts;
            foreach (var l in lines.Skip(1))
            {
                var c = l.Split(',');
                if (c.Length > Math.Max(xi, yi) &&
                    double.TryParse(c[xi], NumberStyles.Float, Inv, out var x) && double.TryParse(c[yi], NumberStyles.Float, Inv, out var y))
                    pts.Add((x, y));
            }
        }
        catch (Exception) { }
        return pts;
    }

    Control SweepsBlock(ReportBlock b, string title)
    {
        var brushes = new[] { Skin.S1, Skin.S2, Skin.S3 };
        var series = b.Series.Select(s => (s.Label, s.Step, Pts: _ctx.LatestSweep(s.Step))).ToList();
        var levels = series.SelectMany(s => s.Pts).Select(p => p.Concurrency ?? 1).Distinct().OrderBy(c => c).ToList();

        var charts = new List<Control>();
        foreach (var ch in b.Charts)
        {
            var chart = new ScatterChart { Title = Fill(ch.Title), XTitle = "users (concurrency)", YTitle = ch.Y, EmptyText = "Run the sweeps first.", Height = 280 };
            for (int i = 0; i < series.Count; i++)
            {
                var cs = new ChartSeries { Name = series[i].Label, Brush = brushes[i % brushes.Length], Connect = true };
                foreach (var p in series[i].Pts)
                    if (p.GetPath(ch.Metric) is double v)
                        cs.Points.Add(new ChartPoint(p.Concurrency ?? 1, v, $"{series[i].Label} · {p.Concurrency} users\n{FmtNum(v, "")} {ch.Y}"));
                chart.Series.Add(cs);
            }
            if (ch.Target is { Length: > 0 } tgt &&
                // A parameter target as the first series' sweep ran with it, so the line agrees with the knee.
                (double.TryParse(tgt, NumberStyles.Float, Inv, out var tv) || double.TryParse(_ctx.ParamAtRun(tgt, series.FirstOrDefault().Step), NumberStyles.Float, Inv, out tv)))
                chart.HLines.Add(($"{Fill(ch.TargetLabel)} {tv:0.##}", tv));
            charts.Add(chart);
        }

        var head = new List<string> { "Users" };
        foreach (var c in b.Cols)
            foreach (var s in series) head.Add($"{c.Label} · {s.Label}");
        if (b.Ratio != null && series.Count >= 2) head.Add(b.Ratio.Label);
        var rows = new List<string[]>();
        foreach (var lv in levels)
        {
            var row = new List<string> { lv.ToString(Inv) };
            foreach (var c in b.Cols)
                foreach (var s in series)
                    row.Add(s.Pts.FirstOrDefault(p => (p.Concurrency ?? 1) == lv)?.GetPath(c.Metric ?? "") is double v ? FmtNum(v, c.Fmt, c.Unit) : "–");
            if (b.Ratio != null && series.Count >= 2)
            {
                var a = series[0].Pts.FirstOrDefault(p => (p.Concurrency ?? 1) == lv)?.GetPath(b.Ratio.Metric ?? "");
                var d = series[1].Pts.FirstOrDefault(p => (p.Concurrency ?? 1) == lv)?.GetPath(b.Ratio.Metric ?? "");
                row.Add(a is double x && d is double y && y != 0 ? FmtNum(x / y, b.Ratio.Fmt.Length > 0 ? b.Ratio.Fmt : "x0.00") : "–");
            }
            rows.Add(row.ToArray());
        }

        var parts = new List<Control>();
        for (int i = 0; i < charts.Count; i += 2)
            parts.Add(i + 1 < charts.Count ? TwoUp(charts[i], charts[i + 1]) : Ui.Card(charts[i], 14));
        var widths = "0.7*" + string.Concat(Enumerable.Repeat(",1*", head.Count - 1));
        parts.Add(Table(head.ToArray(), rows, widths));
        MdTable(MdH(title), head.ToArray(), rows);
        return Ui.V(14, parts.ToArray());
    }
}
