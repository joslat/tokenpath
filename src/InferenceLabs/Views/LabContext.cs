using System.Text.RegularExpressions;
using InferenceSizer.Core;

namespace InferenceLabs;

/// <summary>State shared by the whole app: glossary, keys, WSL.</summary>
public sealed class AppState
{
    public AppState(Glossary glossary)
    {
        Glossary = glossary;
        GpuProbes = new IGpuProbe[] { new PickedGpuProbe(), new SetupGpuProbe(() => Ready) }.OrderByDescending(p => p.Priority).ToList();
        Planners = LoadPlanners(out var planError).OrderByDescending(p => p.Priority).ToList();
        PlanError = planError;
        (Gpu, GpuFrom) = FindGpu();
    }

    /// <summary>Every lab page opened so far: a server started in one keeps running when you leave it.</summary>
    public List<LabContext> OpenLabs { get; } = new();

    /// <summary>Writes what open pages keep in memory (the Calculator saves on close), before an export or import.</summary>
    public Action? SaveOpenPages { get; set; }

    /// <summary>After an import: the pages that read the old notebooks open again from the imported ones.</summary>
    public Action? ProgressImported { get; set; }

    bool _importing;
    /// <summary>An import is changing runs/: no other page opens until it ends, since a page opened now would read the
    /// files it is replacing.</summary>
    public bool Importing
    {
        get => _importing;
        set
        {
            if (_importing == value) return;
            _importing = value;
            ImportingChanged?.Invoke();
        }
    }
    public event Action? ImportingChanged;

    /// <summary>What the start-up found of an import cut off (and put back), for Start here to say once.</summary>
    public (string Text, bool Failed)? ImportRecovery { get; set; }

    /// <summary>The steps running now, in every open lab: an import waits until they've stopped.</summary>
    public IEnumerable<(LabContext Lab, StepView Step)> RunningSteps() =>
        OpenLabs.SelectMany(l => l.Steps.Where(s => s.IsRunning).Select(s => (l, s)));

    /// <summary>A GPU step running in a lab other than this one, if any.</summary>
    public (LabContext Lab, StepView Step)? RunningGpuStep(LabContext except)
    {
        foreach (var l in OpenLabs)
            if (l != except && l.Steps.FirstOrDefault(s => s.IsRunning && s.Group == "gpu") is StepView s) return (l, s);
        return null;
    }

    // ---- the GPU the labs measure

    /// <summary>The described cards, from content/gpus.</summary>
    public GpuRegistry Gpus { get; } = GpuRegistry.Load(Path.Combine(Paths.Content, "gpus"));
    /// <summary>Facts about the labs' models, for text such as {{model_big.weights_gb}}. A broken file shows "?" in the
    /// labs (the tests read it strictly).</summary>
    public ModelFacts Models { get; } = LoadModels();

    static ModelFacts LoadModels()
    {
        try { return ModelFacts.Load(Paths.Content); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException)
        { return ModelFacts.Empty; }
    }
    /// <summary>Where the card comes from, highest priority first: picked by hand, then found by Setup.</summary>
    public IReadOnlyList<IGpuProbe> GpuProbes { get; }
    /// <summary>The card in this PC, as the labs use it, or null when none is known yet.</summary>
    public GpuProfile? Gpu { get; private set; }
    /// <summary>The probe that found <see cref="Gpu"/>.</summary>
    public IGpuProbe? GpuFrom { get; private set; }
    public event Action? GpuChanged;

    /// <summary>
    /// What each lab runs on the card, highest priority first: today the memory tiers of content/plans/tiers.json.
    /// A planner for one card would go first. A broken tiers file plans nothing and says why in <see cref="PlanError"/>.
    /// </summary>
    public IReadOnlyList<ILabPlanner> Planners { get; }
    public string? PlanError { get; }

    static IReadOnlyList<ILabPlanner> LoadPlanners(out string? error)
    {
        error = null;
        try { return [TierPlanner.Load(Path.Combine(Paths.Content, "plans", "tiers.json"))]; }
        catch (FormatException e) { error = e.Message; return []; }
    }

    /// <summary>The plan for a lab on the card the labs use (empty when no card is known or nothing applies).</summary>
    public LabPlan PlanFor(string labId) => LabPlanners.PlanFor(Planners, Gpu, labId);

    (GpuProfile?, IGpuProbe?) FindGpu()
    {
        foreach (var p in GpuProbes)
            if (p.Find(Gpus) is { } g) return (g, p);
        return (null, null);
    }

    /// <summary>
    /// When the card picked by hand can't be the one Setup found (their memory differs), what to say; else null.
    /// Labs 2 and 5 measure the card in this PC, so a picked card must be that card.
    /// </summary>
    public string? GpuWarning =>
        GpuFrom is PickedGpuProbe && Gpu is { } g && GpuReading.Parse(Ready.Gpu) is { } r && Math.Abs(g.MemoryGb - r.MemoryMiB / 1024.0) > 1
            ? $"Setup found a card with {r.MemoryMiB / 1024.0:0.#} GB ({GpuProfile.ShortName(r.Name)}); the {g.Name} has {g.MemoryGb:0.#} GB. " +
              "Labs 2 and 5 measure the card in this PC, so their numbers would mix the two: pick the card that's in this PC."
            : null;

    /// <summary>Use a card picked by hand (its id), or null to use what Setup found.</summary>
    public void PickGpu(string? id)
    {
        GpuPick.Save(id);
        RefreshGpu();
    }

    void RefreshGpu()
    {
        var (g, from) = FindGpu();
        bool changed = g != Gpu || from != GpuFrom;
        (Gpu, GpuFrom) = (g, from);
        if (changed) GpuChanged?.Invoke();
    }

    public Glossary Glossary { get; }
    public string Distro => Paths.Distro;
    public bool NvKey { get; private set; }
    public bool HfKey { get; private set; }
    public bool WslOk { get; private set; } = true;
    public bool KeysChecked { get; private set; }
    public event Action? KeysChanged;
    public Func<Task>? OpenKeysDialog { get; set; }

    public async Task RefreshKeysAsync()
    {
        var (nv, hf, ok) = await KeyStore.CheckAsync(Distro);
        NvKey = nv; HfKey = hf; WslOk = ok; KeysChecked = true;
        Avalonia.Threading.Dispatcher.UIThread.Post(() =>
        {
            KeysChanged?.Invoke();
            // Ubuntu answered the key check, but Setup's last word is that it didn't (a slow cold start, say):
            // check again, so the chip, Setup and the labs agree.
            if (ok && AutoRecheck && !Checking && Ready.Rows.FirstOrDefault(r => r.Id == "wsl") is { Level: Level.Bad })
                _ = RunChecksAsync(online: false);
        });
    }

    /// <summary>Re-run Setup's local checks on its own when they contradict a later answer from Ubuntu (off in
    /// snapshot mode, which never runs anything it wasn't asked to).</summary>
    public bool AutoRecheck { get; set; }

    /// <summary>Setup's verdict, worded for where you are on the route.</summary>
    public (Level level, string headline, string chip) Headline() =>
        Ready.Headline(Labs.FirstOrDefault(l => l.Id == "lab1") is { } l1 && Route.Done(this, l1));

    // ---- readiness (the Setup page, the header chip and the card on top of Lab 1)

    public ReadyReport Ready { get; private set; } = ReadyReport.Load();
    public bool Checking { get; private set; }
    public event Action? ReadyChanged;

    /// <summary>The learning route: stages, per-lab needs, outcomes, pointers and questions (content/guide.json).</summary>
    public GuideDef Guide { get; } = GuideLoader.Load();

    /// <summary>Every lab, in catalog order (set by the main window).</summary>
    public IReadOnlyList<LabDef> Labs { get; set; } = Array.Empty<LabDef>();

    /// <summary>A lab's notebook: the open lab's own, so it is always current, else read from disk (set by the main window).</summary>
    public Func<string, Notebook> NotebookFor { get; set; } = Notebook.Load;

    /// <summary>A run finished in some lab: pages that show progress across labs repaint.</summary>
    public event Action? ProgressChanged;
    public void RaiseProgressChanged() => ProgressChanged?.Invoke();

    /// <summary>Opens a page: a lab id ("setup", "lab1"), optionally scrolled to a step ("params" = the parameters card).</summary>
    public Action<string, string?>? Navigate { get; set; }

    /// <summary>Set by the main window when the Calculator is there: puts a measured "one copy holds" (requests/s, and
    /// where it came from) into the Calculator and opens it.</summary>
    public Action<double, string>? UseInCalculator { get; set; }

    /// <summary>Set by the main window when the Calculator is there: hands it a measured run with its lengths, GPUs
    /// and energy, so the Calculator's Cost step can price it beside its estimate, and opens it.</summary>
    public Action<InferenceLabs.Calculator.Measurement>? PriceInCalculator { get; set; }

    /// <summary>Lab 1's current model, tokenizer and endpoint, for the online checks.</summary>
    public Func<(string model, string tokenizer, string url)>? Lab1Params { get; set; }

    public async Task RunChecksAsync(bool online)
    {
        if (Checking) return;
        Checking = true;
        ReadyChanged?.Invoke();
        try
        {
            var localTask = Readiness.LocalAsync(Distro, Gpus);
            Task<List<ReadyCheck>>? onlineTask = null;
            if (online && Lab1Params != null)
            {
                var (model, tokenizer, url) = Lab1Params();
                onlineTask = Readiness.OnlineAsync(Distro, model, tokenizer, url);
            }
            var (local, gpu) = await localTask;
            // When Ubuntu didn't run, the last reading of the card still stands.
            var next = new ReadyReport { LocalAt = DateTime.UtcNow, OnlineAt = Ready.OnlineAt, Rows = local, Gpu = gpu ?? Ready.Gpu };
            if (onlineTask != null)
            {
                next.Rows.AddRange(await onlineTask);
                next.OnlineAt = DateTime.UtcNow;
            }
            else
            {
                next.Rows.AddRange(Ready.Rows.Where(r => r.Group == "Online services"));
            }
            Ready = next;
            Ready.Save();
        }
        finally
        {
            Checking = false;
            RefreshGpu();
            ReadyChanged?.Invoke();
        }
        await RefreshKeysAsync();
    }

    public async Task<string?> FixAsync(string action)
    {
        switch (action)
        {
            case "keys":
                if (OpenKeysDialog != null) await OpenKeysDialog();
                await RunChecksAsync(online: false);
                return null;
            case "fix-terminal":
                var err = await Readiness.FixTerminalAsync(Distro);
                await RunChecksAsync(online: false);
                return err;
            default:
                if (action.StartsWith("lab1:")) Navigate?.Invoke("lab1", action[5..]);
                return null;
        }
    }
}

/// <summary>State of one lab page: its notebook, parameters, rate budget and steps.</summary>
public sealed class LabContext
{
    readonly Action _onGpu;

    /// <summary>The page is gone (an import dropped it): it stops following the card.</summary>
    public void Detach() => App.GpuChanged -= _onGpu;

    public LabContext(LabDef lab, AppState app)
    {
        Lab = lab;
        App = app;
        app.OpenLabs.Add(this);
        Notebook = Notebook.Load(lab.Id);
        Budget = new RateBudget(lab.RateLimitRpm);
        ParamDefs = lab.Params.ToDictionary(p => p.Id);
        // Values that come from the card, or from its plan, follow it, in the commands and the text, unless you've
        // typed your own.
        _onGpu = () => { Plan = app.PlanFor(lab.Id); ParamsChanged?.Invoke(); PlanChanged?.Invoke(); };
        app.GpuChanged += _onGpu;
        Plan = app.PlanFor(lab.Id);
        // Seed the budget with hosted runs from the last minute (e.g. after a restart).
        foreach (var r in Notebook.Runs.Where(r => r.Kind == "hosted" && (DateTime.UtcNow - r.StartedUtc).TotalSeconds < 60))
            Budget.Add(r.Requests, r.StartedUtc);
    }

    public LabDef Lab { get; }
    public AppState App { get; }
    public Glossary Glossary => App.Glossary;
    public Notebook Notebook { get; }
    public RateBudget Budget { get; }
    public Dictionary<string, ParamDef> ParamDefs { get; }
    public List<StepView> Steps { get; } = new();
    public StepView? Exclusive { get; set; }

    public event Action? ParamsChanged;
    /// <summary>The card changed, so the plan may have: its values and ideas.</summary>
    public event Action? PlanChanged;

    /// <summary>What this lab runs on the card: values that replace defaults, and ideas to choose.</summary>
    public LabPlan Plan { get; private set; } = LabPlan.None;
    public event Action<string>? RunCompleted;
    public event Action? PredictionsChanged;

    public string Param(string id) =>
        Notebook.Params.TryGetValue(id, out var v) && v.Length > 0 ? v : DefaultFor(id);

    /// <summary>A parameter's value when you haven't typed one: the card's (bus width, bandwidth) when the lab takes
    /// it from the card and the card knows it, else the card's plan (a longer sweep on a bigger card), else the lab's
    /// default.</summary>
    public string DefaultFor(string id) =>
        ParamDefs.TryGetValue(id, out var p)
            ? GpuText.Value(App.Gpu, p.Gpu) ?? (Plan.Values.TryGetValue(id, out var pv) ? pv.Value : p.Default)
            : "";

    /// <summary>Every parameter's current value, kept with a run.</summary>
    public Dictionary<string, string> ParamSnapshot() => Lab.Params.ToDictionary(p => p.Id, p => Param(p.Id));

    /// <summary>A parameter's value as the run of <paramref name="stepId"/> used it (its latest, or the run pinned for it
    /// while a report with a shared result is built: see <see cref="RunOf"/>), or the current value when that run didn't
    /// keep it (or there is none).</summary>
    public string ParamAtRun(string id, string? stepId) =>
        stepId is { Length: > 0 } && RunOf(stepId)?.Params is { } ps && ps.TryGetValue(id, out var v) ? v : Param(id);

    /// <summary>
    /// Runs to read instead of a step's latest one, while the report of a lab that shares a result is built: the server
    /// run that answered the measurements, which a later start of the same step (Observe's Start vLLM, say) doesn't
    /// replace. Null otherwise.
    /// </summary>
    public Dictionary<string, RunRecord>? Pinned { get; set; }

    /// <summary>The run a step's numbers are read from: the pinned one, else its latest successful run.</summary>
    public RunRecord? RunOf(string stepId) => Pinned is { } p && p.TryGetValue(stepId, out var r) ? r : Notebook.Latest(stepId);

    /// <summary>The lab's share block, when its report shares a result (Labs 3 and 5).</summary>
    public ReportShare? Share => Lab.Report.FirstOrDefault(b => b.Type == "share")?.Share;

    /// <summary>The server run that answered a measured step's run: the last of the share block's servers (or rivals)
    /// started before it and not stopped by then. A server recorded without a stop (one from before stops were
    /// recorded, or from an app that was killed) ended at the latest when the next of them started: they share the
    /// GPU and the port, so two never serve at once.</summary>
    public RunRecord? AnsweredBy(ReportShare sh, RunRecord run)
    {
        var servers = sh.Rivals.Concat(sh.Served.Values).ToHashSet();
        var starts = Notebook.Runs.Where(r => servers.Contains(r.StepId) && r.ExitCode == 0).OrderBy(r => r.StartedUtc).ToList();
        RunRecord? by = null;
        for (int i = 0; i < starts.Count && starts[i].StartedUtc <= run.StartedUtc; i++)
        {
            DateTime? end = starts[i].EndedUtc ?? (i + 1 < starts.Count ? starts[i + 1].StartedUtc : null);
            if (end is not DateTime e || e > run.StartedUtc) by = starts[i];
        }
        return by;
    }

    /// <summary>
    /// For each server a share block maps: its measured steps whose latest run it answered, in order, and the starts
    /// of it that answered them (one, normally; more when the server was started again between them). The report reads
    /// each server at that one start (see <see cref="Pinned"/>), and the Run tab says so on a server started since.
    /// </summary>
    public Dictionary<string, (List<string> Steps, List<RunRecord> Starts)> AnsweringStarts(ReportShare sh)
    {
        var d = new Dictionary<string, (List<string>, List<RunRecord>)>();
        foreach (var server in sh.Served.Values.Distinct())
        {
            var answered = sh.Served.Where(kv => kv.Value == server).OrderBy(kv => StepNumber(kv.Key))
                .Select(kv => (Step: kv.Key, By: Notebook.Latest(kv.Key) is { } run ? AnsweredBy(sh, run) : null))
                .Where(x => x.By?.StepId == server).ToList();
            if (answered.Count > 0) d[server] = (answered.Select(x => x.Step).ToList(), answered.Select(x => x.By!).Distinct().ToList());
        }
        return d;
    }

    /// <summary>The plan's value for a parameter and why, when the current value is the plan's; else null.</summary>
    public PlanValue? FromPlan(string id) =>
        Plan.Values.TryGetValue(id, out var pv) && ParamDefs.TryGetValue(id, out var p) && GpuText.Value(App.Gpu, p.Gpu) is null && Param(id) == pv.Value
            ? pv : null;

    /// <summary>Apply an idea of the plan: its values become yours, as if typed (clear a box to go back).</summary>
    public void ApplyIdea(PlanIdea idea)
    {
        foreach (var (k, v) in idea.Values)
            if (ParamDefs.ContainsKey(k)) { if (v == DefaultFor(k)) Notebook.Params.Remove(k); else Notebook.Params[k] = v; }
        Notebook.Save();
        ValuesApplied?.Invoke();
        ParamsChanged?.Invoke();
        PlanChanged?.Invoke();
    }

    /// <summary>Values were set for you (an idea applied): the boxes show them.</summary>
    public event Action? ValuesApplied;

    /// <summary>
    /// When your own value for a parameter is an idea for cards with more memory than this one (a bigger model kept
    /// after switching to a smaller card), that tier; else null.
    /// </summary>
    public MemoryTier? IdeaFromBiggerCard(string id)
    {
        if (!Notebook.Params.TryGetValue(id, out var own) || own.Length == 0 || App.Gpu is not { MemoryGb: > 0 } g) return null;
        var offering = App.Planners.OfType<TierPlanner>().SelectMany(tp => tp.Tiers)
            .Where(t => t.Labs.TryGetValue(Lab.Id, out var lp) && lp.Ideas.Any(i => i.Values.TryGetValue(id, out var v) && v == own))
            .ToList();
        // A tier this card belongs to (or a smaller one) offers it too: it's meant for this card.
        if (offering.Any(t => t.MinMemoryGb <= g.MemoryGb)) return null;
        return offering.OrderBy(t => t.MinMemoryGb).FirstOrDefault();
    }

    /// <summary>True when every value of the idea is in use.</summary>
    public bool IdeaInUse(PlanIdea idea) => idea.Values.All(kv => ParamDefs.ContainsKey(kv.Key) && Param(kv.Key) == kv.Value);

    /// <summary>True when a parameter's current value is the card's.</summary>
    public bool FromCard(string id) =>
        ParamDefs.TryGetValue(id, out var p) && GpuText.Value(App.Gpu, p.Gpu) is { } v && Param(id) == v;

    public void SetParam(string id, string value)
    {
        if (ParamDefs.ContainsKey(id) && value == DefaultFor(id)) Notebook.Params.Remove(id);
        else Notebook.Params[id] = value;
        Notebook.Save();
        ParamsChanged?.Invoke();
    }

    public string CommandFor(StepDef s) => Notebook.Commands.TryGetValue(s.Id, out var c) && c.Length > 0 ? c : s.Command;

    public void SetCommand(StepDef s, string? command)
    {
        if (string.IsNullOrWhiteSpace(command) || command.Trim() == s.Command.Trim()) Notebook.Commands.Remove(s.Id);
        else Notebook.Commands[s.Id] = command;
        Notebook.Save();
    }

    public string Expand(string text, string runDir) =>
        Regex.Replace(Facts(text), @"\{\{(\w+)\}\}", m =>
        {
            var id = m.Groups[1].Value;
            if (id == "run_dir") return runDir;
            return ParamDefs.ContainsKey(id) ? Param(id) : m.Value;
        });

    /// <summary>Lab text with glossary chips, filled with the current parameter values. Text that names a parameter
    /// ({{k}}) is rebuilt when a value changes, so an intro never disagrees with the steps below it.</summary>
    public Avalonia.Controls.Control Rich(string? text, double size, Avalonia.Media.IBrush? fg = null)
    {
        var box = new Avalonia.Controls.Border { Child = RichText.Build(Prose(text ?? ""), Glossary, size, fg) };
        if (text != null && text.Contains("{{")) ParamsChanged += () => box.Child = RichText.Build(Prose(text), Glossary, size, fg);
        return box;
    }

    /// <summary>Explanations may name parameters ({{prefix}}); they show the current values, with thousands separators.</summary>
    public string Prose(string text) =>
        Regex.Replace(Facts(text ?? ""), @"\{\{(\w+)\}\}", m =>
        {
            var id = m.Groups[1].Value;
            if (!ParamDefs.ContainsKey(id)) return m.Value;
            var v = Param(id);
            if (id.Contains("port", StringComparison.OrdinalIgnoreCase)) return v; // 8000 is a port, not "8,000"
            return long.TryParse(v, out var n) && n >= 10000 ? n.ToString("N0", System.Globalization.CultureInfo.InvariantCulture)
                 : long.TryParse(v, out var n4) && n4 >= 1000 ? n4.ToString("N0", System.Globalization.CultureInfo.InvariantCulture) : v;
        });

    static readonly Regex FactRef = new(@"\{\{(\w+)\.(\w+)\}\}", RegexOptions.Compiled);

    /// <summary>{{model_big.weights_gb}}: a fact about the model a parameter names (see <see cref="ModelFacts"/>).
    /// floor_ms divides by the lab's bandwidth parameter, or the card's when the lab has none.</summary>
    public string Facts(string text) =>
        !text.Contains("{{", StringComparison.Ordinal) ? text : FactRef.Replace(text, m =>
            ParamDefs.ContainsKey(m.Groups[1].Value) && ModelFacts.Names.Contains(m.Groups[2].Value)
                ? App.Models.Fact(Param(m.Groups[1].Value).Trim(), m.Groups[2].Value, Bandwidth())
                : m.Value);

    double? Bandwidth() =>
        ParamDefs.ContainsKey("bandwidth")
            ? double.TryParse(Param("bandwidth"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var b) && b > 0 ? b : null
            : App.Gpu is { BandwidthGbs: > 0 } g ? g.BandwidthGbs : null;

    public string PlaceholderRunDir(string stepId) => $"runs/{Lab.Id}/{stepId}/<time>";

    /// <summary>"Lab 2" for lab2; the id itself for anything else.</summary>
    public static string Name(string labId) => labId.StartsWith("lab", StringComparison.Ordinal) && labId.Length > 3 ? "Lab " + labId[3..] : labId;

    public int StepNumber(string id)
    {
        int i = 1;
        foreach (var s in Lab.AllSteps) { if (s.Id == id) return i; i++; }
        return 0;
    }

    public bool ServiceReady(string stepId) => Steps.FirstOrDefault(s => s.Id == stepId)?.ServiceReady == true;

    public void RaiseRunCompleted(string stepId)
    {
        RunCompleted?.Invoke(stepId);
        App.RaiseProgressChanged();
    }
    public void RaisePredictionsChanged() => PredictionsChanged?.Invoke();

    public AiperfResult? LatestResult(string stepId)
    {
        var rec = RunOf(stepId);
        return rec == null ? null : AiperfResult.Load(Paths.ResolveRunDir(rec.RunDir));
    }

    /// <summary>The points of a step's latest concurrency sweep (or its pinned run's), in order (empty if it hasn't run).</summary>
    public List<AiperfResult> LatestSweep(string stepId)
    {
        var rec = RunOf(stepId);
        return rec == null ? new() : AiperfResult.LoadSweep(Paths.ResolveRunDir(rec.RunDir));
    }

    /// <summary>
    /// The measured value behind a prediction. Metric syntax:
    /// Steps are read at <see cref="RunOf"/>: their latest run, or the pinned one.
    /// "time_to_first_token.p50" (the step's AIPerf run) ·
    /// "log:kv_tokens[@step][/divisor[@step]]" (a vLLM server log, see ServerLog; a parameter divisor is read at its own
    /// step's run when it names one, else at this step's) ·
    /// "sweep:max:metric.stat" · "sweep:at:16:metric.stat" ·
    /// "sweep:last_under:metric.stat:limit" (highest concurrency whose value is still ≤ limit; limit is a number or a parameter id) ·
    /// "sweep:top" (the highest concurrency measured) · "sweep:peak_at:metric.stat" (the concurrency where the metric is largest).
    /// </summary>
    public double? Measure(string metric, string stepId)
    {
        try
        {
            if (metric.StartsWith("log:"))
            {
                var body = metric[4..];
                double div = 1;
                // A parameter divisor as it was at the step's run, like the report's step-bound values.
                if (body.IndexOf('/') is int sl and > 0)
                {
                    var d = body[(sl + 1)..];
                    string dStep = stepId;
                    if (d.IndexOf('@') is int da and > 0) { dStep = d[(da + 1)..]; d = d[..da]; }
                    div = Num(d) ?? Num(ParamAtRun(d, dStep)) ?? 1;
                    body = body[..sl];
                }
                var step = stepId;
                if (body.IndexOf('@') is int at and > 0) { step = body[(at + 1)..]; body = body[..at]; }
                return ServerLog.ForStep(this, step)?.Get(body) / div;
            }
            if (metric.StartsWith("sweep:"))
            {
                var parts = metric.Split(':');
                var pts = LatestSweep(stepId);
                if (pts.Count == 0) return null;
                switch (parts[1])
                {
                    case "max":
                        var vals = pts.Select(p => p.GetPath(parts[2])).OfType<double>().ToList();
                        return vals.Count > 0 ? vals.Max() : null;
                    case "at":
                        var c = int.Parse(parts[2], System.Globalization.CultureInfo.InvariantCulture);
                        return pts.FirstOrDefault(p => p.Concurrency == c)?.GetPath(parts[3]);
                    case "top":
                        return pts.Max(p => p.Concurrency);
                    case "peak_at":
                        var peak = pts.Where(p => p.GetPath(parts[2]) is double).OrderByDescending(p => p.GetPath(parts[2])!.Value).FirstOrDefault();
                        return peak?.Concurrency;
                    case "last_under":
                        // The target as it was when the sweep ran (goodput used that one), not as it is now.
                        var limit = Num(parts[3]) ?? Num(ParamAtRun(parts[3], stepId));
                        if (limit == null) return null;
                        double? best = null;
                        foreach (var p in pts)
                            if (p.GetPath(parts[2]) is double v && v <= limit && p.ErrorCount == 0) best = p.Concurrency;
                        return best;
                }
                return null;
            }
            if (metric.StartsWith("out:") || metric.StartsWith("file:")) return FirstNumber(MeasureText(metric, stepId));
            return LatestResult(stepId)?.GetPath(metric);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>
    /// A string captured from a step's run (latest, or pinned: <see cref="RunOf"/>): "out:regex" searches the step's saved output (console.log),
    /// "file:glob:regex" the files matching glob in its run folder ("**/name" searches subfolders). The last match
    /// wins; its first group if it has one.
    /// </summary>
    public string? MeasureText(string metric, string stepId)
    {
        try
        {
            string glob, rx;
            if (metric.StartsWith("out:")) { glob = "console.log"; rx = metric[4..]; }
            else if (metric.StartsWith("file:") && metric.IndexOf(':', 5) is int i and > 5) { glob = metric[5..i]; rx = metric[(i + 1)..]; }
            else return null;
            var rec = RunOf(stepId);
            if (rec == null) return null;
            var dir = Paths.ResolveRunDir(rec.RunDir);
            if (!Directory.Exists(dir)) return null;
            bool deep = glob.StartsWith("**/");
            var pattern = deep ? glob[3..] : glob;
            var files = Directory.EnumerateFiles(dir, pattern, deep ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly).OrderBy(f => f).ToList();
            string? last = null;
            var re = new Regex(rx, RegexOptions.Multiline | RegexOptions.CultureInvariant);
            foreach (var f in files)
                foreach (Match m in re.Matches(File.ReadAllText(f)))
                    last = m.Groups.Count > 1 ? m.Groups[1].Value : m.Value;
            return last?.Trim();
        }
        catch (Exception)
        {
            return null;
        }
    }

    static double? FirstNumber(string? s)
    {
        if (s == null) return null;
        var m = Regex.Match(s, @"-?\d[\d,]*(?:\.\d+)?(?:[eE][-+]?\d+)?|-?\.\d+");
        return m.Success ? Num(m.Value.Replace(",", "")) : null;
    }

    static double? Num(string s) =>
        double.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : null;
}
