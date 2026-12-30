using System.Collections.ObjectModel;
using System.Text;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using InferenceLabs.Calculator.Guide;
using InferenceSizer.Core;

namespace InferenceLabs.Calculator.ViewModels;

/// <summary>A formula piece ready to draw, or (in recall mode) an empty slot waiting for one.</summary>
public record PartViewModel(Part Part, bool Slot = false, bool CurrentSlot = false)
{
    public string Value => Part.Value;
    public string Name => Part.Name;
    public string Help => Part.Help;
    public bool IsOperator => !Slot && Part.IsOperator;
    public bool IsChip => !Slot && !Part.IsOperator;
    public bool IsSlot => Slot;
    public bool IsCurrentSlot => CurrentSlot;
    public IBrush Brush => Colours.Of(Part.Unit);
}

/// <summary>An entry in the list of steps on the left.</summary>
public partial class StepItem(StepId? id, int number, string title) : ObservableObject
{
    /// <summary>Null for the last entry, the finished answer.</summary>
    public StepId? Id { get; } = id;
    public int Number { get; } = number;
    public string Title { get; } = title;
    [ObservableProperty] string _result = "";
}

/// <summary>One editable row of the TP benchmark table.</summary>
public partial class SplitRow(int tp, double copyLoad, double itl, Action changed) : ObservableObject
{
    [ObservableProperty] decimal? _copyLoad = (decimal)copyLoad;
    [ObservableProperty] decimal? _itl = (decimal)itl;
    [ObservableProperty] string _verdict = "";
    public string Name => $"TP{tp}";
    public TpMeasurement Measurement => new(tp, (double)(CopyLoad ?? 0), (double)(Itl ?? 0));
    public string Copies => $"{8 / tp}";
    public string ServerLoad => Measurement.CopyLoad > 0 ? Fmt.N(Measurement.ServerLoad) : "-";
    partial void OnCopyLoadChanged(decimal? value) { OnPropertyChanged(nameof(ServerLoad)); changed(); }
    partial void OnItlChanged(decimal? value) => changed();
}

/// <summary>A piece in the recall pool: part of the formula, or a distractor.</summary>
public partial class PoolPiece(string name) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Enabled))] bool _used;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(Enabled))] bool _wrong;
    public bool Enabled => !Used && !Wrong;
}

/// <summary>One sentence of the answer said on one hand.</summary>
public record FingerSentence(string Finger, string Text);

/// <summary>A finger segment as the hand draws it. Progress: 0 not yet, 1 rebuilt, 2 remembered.</summary>
public record HandSegment(StepId Id, string Label, string Value, int Progress);
public record HandFinger(string Name, string Digit, HandSegment[] Segments);
/// <summary>Everything the hand shows, recomputed whenever a number or the progress changes.</summary>
public record HandState(HandFinger[] Fingers, string PalmBig, string PalmSmall, string Remembered);

public partial class CalculatorViewModel : ObservableObject
{
    readonly Catalog _catalog;
    readonly Dictionary<string, Func<InputViewModel>> _inputs;
    readonly Dictionary<StepId, int> _progress;

    public CalculatorViewModel(Catalog catalog, Workload? last = null, IReadOnlyDictionary<StepId, int>? progress = null)
    {
        _catalog = catalog;
        _workload = last ?? Presets.Default(catalog);
        _sizing = new Sizing(_workload);
        _progress = progress?.ToDictionary() ?? [];
        Splits = [new(1, 0, 0, Recalculate), new(2, 3.5, 38, Recalculate), new(4, 5, 22, Recalculate), new(8, 6, 14, Recalculate)];

        InputViewModel Num(string label, string unit, double min, double max, double step, bool log, Func<Workload, double> get, Func<Workload, double, Workload> set) =>
            new NumberInput(label, unit, min, max, step, log, () => get(Workload), v => Change(set(Workload, v)));
        InputViewModel Choice<T>(string label, IEnumerable<T> items, Func<Workload, T> get, Func<Workload, T, Workload> set) where T : notnull =>
            new ChoiceInput(label, [.. items.Cast<object>()], () => get(Workload), v => Change(set(Workload, (T)v)));

        _inputs = new()
        {
            ["model"] = () => Choice("Model", catalog.Models.Select(m => m.Name), w => w.Model.Name, (w, v) => w with { Model = catalog.Models.First(m => m.Name == v) }),
            ["gpu"] = () => Choice("GPU", catalog.Gpus.Select(g => g.Name), w => w.Gpu.Name, (w, v) => w with { Gpu = catalog.Gpus.First(g => g.Name == v) }),
            ["weights"] = () => Choice("Weight precision", Precision.Weights, w => w.Weights, (w, v) => w with { Weights = v }),
            ["kv"] = () => Choice("KV cache precision", Precision.Kv, w => w.Kv, (w, v) => w with { Kv = v }),
            ["tp"] = () => Choice("GPUs per copy (TP)", [1, 2, 4, 8], w => w.Tp, (w, v) => w with { Tp = v }),
            ["input"] = () => Num("Input tokens", "tokens", 10, 200_000, 1, true, w => w.InputTokens, (w, v) => w with { InputTokens = v }),
            ["output"] = () => Num("Output tokens", "tokens", 10, 20_000, 1, true, w => w.OutputTokens, (w, v) => w with { OutputTokens = v }),
            ["load"] = () => Num("Average load", "req/s", 1, 1000, 1, true, w => w.AverageLoad, (w, v) => w with { AverageLoad = v }),
            ["ttft"] = () => Num("TTFT target", "s", .1, 10, .1, false, w => w.TtftTarget, (w, v) => w with { TtftTarget = v }),
            ["itl"] = () => Num("ITL target", "ms", 2, 100, 1, false, w => w.ItlTargetMs, (w, v) => w with { ItlTargetMs = v }),
            ["copyload"] = () => Num("One copy holds", "req/s", CopyLoadMin, CopyLoadMax, .1, true, w => w.CopyLoad, (w, v) => w with { CopyLoad = v }),
            ["price"] = () => Num("Price per GPU-hour", "$", .1, 20, .1, false, w => w.PricePerGpuHour, (w, v) => w with { PricePerGpuHour = v }),
            ["busy"] = () => Num("Busy share", "%", 5, 100, 5, false, w => w.BusyPercent, (w, v) => w with { BusyPercent = v }),
            ["kept"] = () => Num("Tokens kept per step", "tokens", 1, 9, .1, false, w => w.TokensKept, (w, v) => w with { TokensKept = v, TokensDrafted = Math.Max(w.TokensDrafted, Math.Ceiling(v - 1)) }),
            ["drafted"] = () => Num("Tokens drafted", "tokens", 1, 8, 1, false, w => w.TokensDrafted, (w, v) => w with { TokensDrafted = v, TokensKept = Math.Min(w.TokensKept, v + 1) }),
            ["guess"] = () => Num("Cost of one guess", "% of a step", 1, 30, 1, false, w => w.GuessCostPercent, (w, v) => w with { GuessCostPercent = v }),
        };
        Recalculate();
    }

    const double CopyLoadMin = .1, CopyLoadMax = 50;

    // ---------- state ----------
    Workload _workload;
    public Workload Workload => _workload;
    [ObservableProperty] Sizing _sizing;
    [ObservableProperty] string? _warning;
    [ObservableProperty] Preset? _selectedPreset;
    [ObservableProperty] string _scenario = "";

    [ObservableProperty, NotifyPropertyChangedFor(nameof(IsHome), nameof(IsTask))] GuideTask? _task;
    public bool IsHome => Task is null;
    public bool IsTask => Task is not null;
    public GuideTask[] Tasks => Steps.Tasks;
    public Preset[] PresetList => Presets.All;
    public Finger[] Fingers => Hand.Fingers;

    public ObservableCollection<StepItem> StepItems { get; } = [];
    [ObservableProperty] StepItem? _current;
    public ObservableCollection<InputViewModel> Inputs { get; } = [];
    public SplitRow[] Splits { get; }

    // ---------- the current step, as shown ----------
    [ObservableProperty] Step? _step;
    public bool IsStep => Step is not null;
    public bool IsAnswer => IsTask && Step is null;
    public bool IsTpChoice => Step?.Id == StepId.TpChoice;
    public bool HasPicture => IsStep && !IsTpChoice;
    [ObservableProperty] PartViewModel[] _top = [];
    [ObservableProperty] PartViewModel[] _bottom = [];
    [ObservableProperty] PartViewModel[] _pieces = [];
    [ObservableProperty] bool _hasBottom;
    [ObservableProperty] string _result = "";
    [ObservableProperty] IBrush? _resultBrush;
    [ObservableProperty] string _inYourHead = "";
    [ObservableProperty] string _verdict = "";
    [ObservableProperty] bool _verdictBad;
    [ObservableProperty] string _say = "";
    [ObservableProperty] string[] _answer = [];
    [ObservableProperty] string _facts = "";
    [ObservableProperty] string _nextLabel = "Next";
    [ObservableProperty] string _fingerLabel = "";
    [ObservableProperty] string _fingerMnemonic = "";

    // ---------- the hand ----------
    [ObservableProperty] HandState _handState = new([], "", "", "");
    [ObservableProperty] FingerSentence[] _handSay = [];
    public IReadOnlyDictionary<StepId, int> Progress => _progress;
    /// <summary>Raised when a step is rebuilt or remembered, or the progress is cleared, so the host can save at once.</summary>
    public event Action? ProgressChanged;
    public int RememberedCount => Hand.Task.Steps.Count(id => _progress.GetValueOrDefault(id) == 2);

    [RelayCommand]
    void OpenStep(StepId id)
    {
        OpenTask(Hand.Task);
        Current = StepItems.FirstOrDefault(i => i.Id == id) ?? StepItems[0];
    }

    [RelayCommand]
    void ClearProgress()
    {
        _progress.Clear();
        if (RecallActive) NewRecall();
        Recalculate();
        ProgressChanged?.Invoke();
    }

    void Remember(StepId id, int level)
    {
        if (_progress.GetValueOrDefault(id) >= level) return;
        _progress[id] = level;
        ProgressChanged?.Invoke();
    }

    // ---------- guess first ----------
    [ObservableProperty] bool _guessFirst;
    [ObservableProperty] string _guess = "";
    [ObservableProperty] string _guessFeedback = "";
    [ObservableProperty] string _guessUnit = "";
    readonly HashSet<StepId> _solved = [];
    /// <summary>The open step's result label for the current scenario.</summary>
    public string ResultLabel => Step is { } st ? st.ResultNameFor?.Invoke(Sizing) ?? st.ResultName : "";
    public bool Hidden => Step is { } s && (RecallActive ? RecallStage < 2 : GuessFirst && !_solved.Contains(s.Id));
    /// <summary>The estimate box: guess first, or the second half of recall.</summary>
    public bool CanGuess => Hidden && (RecallActive ? RecallStage == 1 : GuessFirst);
    public bool GuessArea => IsStep && (GuessFirst || RecallActive);

    partial void OnGuessFirstChanged(bool value)
    {
        if (value) Recall = false;
        _solved.Clear(); ClearGuess(); Recalculate();
    }
    void ClearGuess() { Guess = ""; GuessFeedback = ""; }

    [RelayCommand]
    void CheckGuess()
    {
        if (Step is null || !CanGuess) return;
        // A comma may be a decimal comma (Spanish keyboard) or a thousands separator: three digits after it means thousands.
        var text = System.Text.RegularExpressions.Regex.Replace(Guess.Trim(), @",(?=\d{3}(\D|$))", "").Replace(',', '.');
        if (!double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var g))
        { GuessFeedback = "Type a number."; return; }
        var r = Step.Result(Sizing);
        if (Math.Abs(g - r.Raw) <= .15 * Math.Abs(r.Raw) + 1e-9)
        {
            if (!RecallActive) { Solve($"Yes. The app says {r.Text}."); return; }
            Remember(Step.Id, 2);
            RecallStage = 2;
            Recalculate();
            GuessFeedback = RememberedCount == Hand.Count ? $"Yes, {r.Text}. All eleven are in your hand: now say the whole answer out loud."
                : $"Yes, {r.Text}. {RememberedCount} of {Hand.Count} remembered. Shortcut: {InYourHead}";
            return;
        }
        GuessFeedback = (g > r.Raw ? "Too high. " : "Too low. ") + "Check the units: " + Step.UnitCheck + ".";
    }

    [RelayCommand]
    void Reveal()
    {
        if (Step is null) return;
        if (!RecallActive) { Solve(""); return; }
        RecallStage = 2;
        Recalculate();
        GuessFeedback = $"Shortcut: {InYourHead} Come back to this one later to turn it green.";
    }

    void Solve(string message) { if (Step is null) return; _solved.Add(Step.Id); Recalculate(); GuessFeedback = message; }

    // ---------- recall: rebuild the formula from a pool of pieces, then estimate ----------
    [ObservableProperty] bool _recall;
    /// <summary>0 rebuilding the formula, 1 estimating the result, 2 done.</summary>
    [ObservableProperty] int _recallStage;
    public ObservableCollection<PoolPiece> RecallPool { get; } = [];
    readonly List<string> _placed = [];
    /// <summary>The step can be recalled: every hand step can, the split comparison cannot.</summary>
    public bool HasRecall => Step is { } s && Hand.Recall.ContainsKey(s.Id);
    public bool RecallActive => Recall && HasRecall;
    public bool IsRebuilding => RecallActive && RecallStage == 0;
    /// <summary>While a formula is being recalled the inputs stay out of sight: they would name its pieces.</summary>
    public bool ShowInputs => !(RecallActive && RecallStage < 2);

    [RelayCommand] void Explore() => Recall = false;
    [RelayCommand] void StartRecall() => Recall = true;

    partial void OnRecallChanged(bool value)
    {
        if (value) GuessFirst = false;
        NewRecall();
        Recalculate();
    }

    void NewRecall()
    {
        RecallStage = 0;
        _placed.Clear();
        RecallPool.Clear();
        if (!RecallActive) return;
        var card = Hand.RecallFor(Step!.Id, Sizing);
        var names = Chips(Step, Sizing).Select(p => p.Name).Concat(card.Distractors.Select(d => d.Name)).ToArray();
        Random.Shared.Shuffle(names);
        foreach (var n in names) RecallPool.Add(new PoolPiece(n));
        Guess = "";
        GuessFeedback = "Tap the pieces in order, starting with the highlighted slot.";
    }

    static Part[] Chips(Step st, Sizing s) => [.. st.Top(s).Concat(st.Bottom(s)).Where(p => !p.IsOperator)];

    [RelayCommand]
    void PickPiece(PoolPiece? piece)
    {
        if (piece is null || !IsRebuilding || !piece.Enabled) return;
        var st = Step!;
        var card = Hand.RecallFor(st.Id, Sizing);
        var chips = Chips(st, Sizing);
        var at = Array.FindIndex(chips, p => p.Name == piece.Name);
        if (at < 0)
        {
            piece.Wrong = true;
            GuessFeedback = $"\"{piece.Name}\" does not belong here. " + card.Distractors.First(d => d.Name == piece.Name).Reason;
            return;
        }
        if (card.Groups[at] != card.Groups[_placed.Count])
        {
            GuessFeedback = $"\"{piece.Name}\" belongs in this formula, but not in the highlighted slot.";
            return;
        }
        _placed.Add(piece.Name);
        piece.Used = true;
        if (_placed.Count < chips.Length) { Recalculate(); GuessFeedback = $"{piece.Name}: {chips[at].Help}"; return; }
        Remember(st.Id, 1);
        RecallStage = 1;
        Recalculate();
        GuessFeedback = "That is the formula. Now estimate the result in your head: within 15% counts.";
    }

    // ---------- a measured "one copy holds", handed in by the host ----------
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MeasuredText))] double? _measured;
    [ObservableProperty, NotifyPropertyChangedFor(nameof(MeasuredText))] string _measuredSource = "";
    /// <summary>The whole measurement, with whatever lengths, GPUs and energy the host knew.</summary>
    public Measurement? MeasuredRun { get; private set; }
    public string MeasuredText => Measured is { } m
        ? $"Measured: {Fmt.N(m)} req/s ({MeasuredSource})"
          + (MeasuredRun?.OutputTokens is double o ? $" · {Fmt.N(o, 0)} output tokens" : "")
          + (MeasuredRun?.Gpus is int g ? $" · {Fmt.Count(g, "GPU", "GPUs")}{(MeasuredRun.Gpu is { Length: > 0 } n ? $" ({n})" : "")}" : "")
        : "";
    public bool ShowMeasured => Measured is not null && Step?.Id is (StepId.Copies or StepId.Cost) && ShowInputs;

    // What "Use the measurement" puts in: one copy holds, and the run's lengths and GPUs when the host gave them.
    Workload WithMeasured(Workload w)
    {
        if (Measured is not { } m) return w;
        w = w with { CopyLoad = Math.Clamp(m, CopyLoadMin, CopyLoadMax) };
        if (MeasuredRun?.OutputTokens is double o) w = w with { OutputTokens = Math.Clamp(Math.Round(o), 10, 20_000) };
        if (MeasuredRun?.InputTokens is double i) w = w with { InputTokens = Math.Clamp(Math.Round(i), 10, 200_000) };
        if (MeasuredRun?.Gpus is int g and (1 or 2 or 4 or 8)) w = w with { Tp = g };
        return w;
    }
    public bool MeasuredInUse => Measured is not null && WithMeasured(_workload) == _workload;

    /// <summary>Offers a benchmarked "one copy holds" (requests per second within the targets) on the Copies and Cost steps.</summary>
    public void SetMeasured(double requestsPerSecond, string source) => SetMeasured(new Measurement(requestsPerSecond, source));

    /// <summary>
    /// Offers a measurement on the Copies and Cost steps. With the run's lengths, GPUs and energy, the Cost step also
    /// shows what the measured run costs per million output tokens, on a rented GPU and in electricity.
    /// </summary>
    public void SetMeasured(Measurement run)
    {
        if (!double.IsFinite(run.RequestsPerSecond) || run.RequestsPerSecond <= 0) throw new ArgumentOutOfRangeException(nameof(run), "Requests per second must be above zero.");
        MeasuredRun = run with { Source = string.IsNullOrWhiteSpace(run.Source) ? "measured" : run.Source.Trim() };
        MeasuredSource = MeasuredRun.Source;
        Measured = run.RequestsPerSecond;
        Recalculate();
    }

    public void ClearMeasured() { Measured = null; MeasuredRun = null; Recalculate(); }

    [RelayCommand]
    void UseMeasured()
    {
        if (Measured is not null) Change(WithMeasured(_workload));
    }

    /// <summary>
    /// On the Cost step: the measured run's own cost per million output tokens, at the price and busy share set here,
    /// and its electricity when the host gave the energy. Empty without a measurement.
    /// </summary>
    public string MeasuredCostText
    {
        get
        {
            if (MeasuredRun is not { } r || Step?.Id != StepId.Cost) return "";
            var w = _workload;
            double output = r.OutputTokens ?? w.OutputTokens;
            int gpus = r.Gpus is int g and > 0 ? g : w.Tp;
            double perGpu = r.RequestsPerSecond * output / gpus;
            double cloud = w.PricePerGpuHour / (perGpu * 3600 * w.BusyPercent / 100 / 1e6);
            var sb = new StringBuilder();
            sb.Append($"Your run: {Fmt.N(perGpu, 0)} output tokens/s per GPU, so {Fmt.SmallMoney(cloud)} per million at {Fmt.Money(w.PricePerGpuHour)} per GPU-hour and {Fmt.N(w.BusyPercent, 0)}% busy.");
            if (r.MjPerOutputToken is double mj && mj > 0)
            {
                double kwh = r.KwhPrice ?? 0.30;
                // A million tokens at mj millijoules each is mj·1000 J, and a kWh is 3.6 MJ. Electricity pays only
                // for the busy hours' tokens, so the busy share doesn't change it.
                double power = mj / 3600 * kwh;
                sb.Append($" Its electricity: {Fmt.N(mj, mj >= 100 ? 0 : 1)} mJ per output token, {Fmt.SmallMoney(power)} per million at {Fmt.Money(kwh)} per kWh");
                sb.Append(cloud > 0 ? $", {Fmt.N(power / cloud * 100, power / cloud >= .1 ? 0 : 1)}% of the rented price: renting pays mostly for the GPU, not its power." : ".");
                sb.Append(" A GPU of your own also draws power in its idle hours, on top of this.");
            }
            if (r.Gpu is { Length: > 0 } card && !string.Equals(card, w.Gpu.Name, StringComparison.OrdinalIgnoreCase))
                sb.Append($" The price per GPU-hour is for the {w.Gpu.Name} picked here: set what an hour of your {card} costs to price your run.");
            if (!MeasuredInUse) sb.Append(" Use the measurement to see the formula with these numbers.");
            return sb.ToString();
        }
    }
    public bool ShowMeasuredCost => ShowMeasured && MeasuredCostText.Length > 0;

    // ---------- navigation ----------
    [RelayCommand]
    void OpenTask(GuideTask task)
    {
        Task = task;
        _solved.Clear();
        StepItems.Clear();
        var n = 1;
        foreach (var id in task.Steps) StepItems.Add(new(id, n++, Definition(id).Short));
        StepItems.Add(new(null, n, "Your answer"));
        Current = StepItems[0];
        Recalculate();
    }

    [RelayCommand] void Home() { Current = null; Task = null; Step = null; Recalculate(); }
    [RelayCommand] void Next() => Move(1);
    [RelayCommand] void Back() => Move(-1);
    void Move(int by)
    {
        if (Current is null) return;
        var i = StepItems.IndexOf(Current) + by;
        if (i >= StepItems.Count) Home();
        else if (i >= 0) Current = StepItems[i];
    }

    partial void OnCurrentChanged(StepItem? value)
    {
        if (value is null) return;
        Step = value.Id is { } id ? Definition(id) : null;
        ClearGuess();
        NewRecall();
        Inputs.Clear();
        foreach (var key in Step?.Inputs ?? []) Inputs.Add(_inputs[key]());
        var next = StepItems.IndexOf(value) + 1;
        NextLabel = next < StepItems.Count ? "Next: " + StepItems[next].Title : "Done, pick another task";
        var finger = Step is { } st ? Hand.FingerOf(st.Id) : null;
        FingerLabel = finger?.Title ?? "";
        FingerMnemonic = finger?.Mnemonic ?? "";
        Recalculate();
    }

    partial void OnStepChanged(Step? value)
    {
        foreach (var p in new[] { nameof(IsStep), nameof(IsAnswer), nameof(IsTpChoice), nameof(HasPicture), nameof(HasRecall) }) OnPropertyChanged(p);
    }

    partial void OnSelectedPresetChanged(Preset? value)
    {
        // A recall starts again on the new scenario: its formula can have other pieces (a desktop card has one more).
        // NewRecall resets the stage; Recalculate then refreshes what that stage shows (the pool, the slots, the guess box).
        if (value?.Create(_catalog) is { } w) { _solved.Clear(); ClearGuess(); _placed.Clear(); Change(w); if (RecallActive) { NewRecall(); Recalculate(); } }
        else if (value is not null) Warning = $"\"{value.Name}\" needs a model or GPU that is not in catalog.json.";
        // Clear the box so that the same preset (or another surprise) can be picked again.
        if (value is not null) Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectedPreset = null);
    }

    // ---------- calculation ----------
    Step Definition(StepId id) => id == StepId.TpChoice ? Steps.TpChoice([.. Splits.Select(r => r.Measurement)]) : Steps.Get(id);

    void Change(Workload w)
    {
        _workload = w;
        Recalculate();
        foreach (var i in Inputs) i.Refresh();
    }

    void Recalculate()
    {
        Sizing = new Sizing(_workload);
        var s = Sizing;
        if (Splits is null) return;
        Scenario = $"{s.W.Model.Name}, {s.W.Weights.Name}, TP{s.W.Tp} on {s.W.Gpu.Name}";
        HandState = BuildHand(s);
        HandSay = [.. Hand.Say(s).Select(x => new FingerSentence(x.Finger, x.Text))];
        foreach (var p in new[] { nameof(ResultLabel), nameof(RememberedCount), nameof(ShowMeasured), nameof(MeasuredInUse), nameof(MeasuredText), nameof(MeasuredCostText), nameof(ShowMeasuredCost), nameof(RecallActive), nameof(IsRebuilding), nameof(ShowInputs), nameof(GuessArea) })
            OnPropertyChanged(p);
        if (Task is null) { OnPropertyChanged(nameof(Hidden)); OnPropertyChanged(nameof(CanGuess)); return; }

        var best = TpMeasurement.Best(Splits.Select(r => r.Measurement), s.W.ItlTargetMs);
        foreach (var r in Splits)
            r.Verdict = !r.Measurement.Measured ? "not measured" : GuessFirst && !_solved.Contains(StepId.TpChoice) ? "?" : !r.Measurement.Meets(s.W.ItlTargetMs) ? "too slow" : r.Measurement == best ? "best" : "fast enough";

        foreach (var item in StepItems)
            item.Result = item.Id is not { } id ? "" : GuessFirst && !_solved.Contains(id) || item == Current && RecallActive && RecallStage < 2 ? "?" : Definition(id).Result(s).Text;

        if (Step is { } old)
        {
            if (old.Id == StepId.TpChoice) Step = Definition(old.Id);
            var st = Step!;
            var r = st.Result(s);
            Result = Hidden ? "?" : r.Text;
            GuessUnit = r.Unit;
            ResultBrush = Colours.Of(st.ResultUnit);
            if (IsRebuilding) (Top, Bottom) = Slots(st, s);
            else
            {
                // On the split comparison the formula itself names the winner.
                Top = IsTpChoice && Hidden ? [] : [.. st.Top(s).Select(p => new PartViewModel(p))];
                Bottom = [.. st.Bottom(s).Select(p => new PartViewModel(p))];
            }
            HasBottom = Bottom.Length > 0;
            Pieces = IsRebuilding ? [] : [.. Top.Concat(Bottom).Where(p => p.IsChip)];
            (Verdict, VerdictBad) = !Hidden ? st.Verdict(s)
                : IsRebuilding ? ("Rebuild the formula first. The picture is your clue.", false)
                : RecallActive ? ($"Shape of it: {st.UnitCheck}.", false)
                : ("Work it out first, then check.", false);
            InYourHead = Hidden ? "Hidden until you have answered." : st.InYourHead(s);
            Say = Hidden ? "Hidden until you have answered." : st.Say(s);
        }
        else
        {
            Answer = [.. Task.Steps.Select(id => Definition(id).Say(s))];
            Facts = string.Join("\n", [
                $"Model: {s.W.Model.Name}, weights {s.W.Weights.Name}, KV cache {s.W.Kv.Name}",
                $"Hardware: {s.W.Gpu.Name}, {s.W.Tp} GPU{(s.W.Tp > 1 ? "s" : "")} per copy",
                $"Lengths: {Fmt.N(s.W.InputTokens, 0)} input and {Fmt.N(s.W.OutputTokens, 0)} output tokens",
                $"Load and targets: {Fmt.N(s.W.AverageLoad)} req/s on average, TTFT {Fmt.N(s.W.TtftTarget)} s, ITL {Fmt.N(s.W.ItlTargetMs)} ms",
                MeasuredInUse ? $"Measured: one copy holds {Fmt.N(s.W.CopyLoad)} req/s within the targets ({MeasuredSource})"
                    : $"To be measured: one copy holds {Fmt.N(s.W.CopyLoad)} req/s within the targets"]);
        }
        OnPropertyChanged(nameof(Hidden));
        OnPropertyChanged(nameof(CanGuess));
    }

    /// <summary>The formula with the pieces placed so far, and empty slots for the rest.</summary>
    (PartViewModel[] Top, PartViewModel[] Bottom) Slots(Step st, Sizing s)
    {
        var chips = Chips(st, s);
        var k = 0;
        PartViewModel[] Row(IEnumerable<Part> parts) => [.. parts.Select(p =>
        {
            if (p.IsOperator) return new PartViewModel(p);
            var i = k++;
            return i < _placed.Count && chips.FirstOrDefault(c => c.Name == _placed[i]) is { } placed ? new PartViewModel(placed)
                : new PartViewModel(new Part("?", "slot"), Slot: true, CurrentSlot: i == _placed.Count);
        })];
        var top = Row(st.Top(s));
        return (top, Row(st.Bottom(s)));
    }

    HandState BuildHand(Sizing s)
    {
        var fingers = Hand.Fingers.Select(f => new HandFinger(f.Name, f.Digit,
            [.. f.Steps.Select(id => new HandSegment(id, Hand.Label(id), Hand.Value(id, s), _progress.GetValueOrDefault(id)))])).ToArray();
        var fits = s.RequestsThatFit > 0;
        return new HandState(fingers,
            fits ? (s.Desktop ? Fmt.Count(s.Servers, "PC", "PCs") : Fmt.Count(s.Servers, "server", "servers")) : "Does not fit",
            fits ? $"{Fmt.Count(s.Copies, "copy", "copies")} × TP{s.W.Tp} = {Fmt.Count(s.Gpus, "GPU", "GPUs")}" : "Not enough memory per copy",
            $"{RememberedCount} of {Hand.Count} remembered");
    }

    /// <summary>The five finger sentences, one per line, for the clipboard.</summary>
    public string HandText() => string.Join("\n", HandSay.Select(x => $"{x.Finger}: {x.Text}"));

    /// <summary>The finished answer as Markdown, for the clipboard or a file.</summary>
    public string Export()
    {
        var b = new StringBuilder($"# {Task?.Title}\n\n");
        foreach (var line in Answer) b.Append($"- {line}\n");
        b.Append("\n## On one hand\n\n");
        foreach (var x in HandSay) b.Append($"- **{x.Finger}.** {x.Text}\n");
        b.Append("\n## Assumptions\n\n");
        foreach (var line in Facts.Split('\n')) b.Append($"- {line}\n");
        return b.ToString();
    }
}

public static class Colours
{
    // Dark enough for white text, and the same in the light and dark theme.
    static readonly Dictionary<Unit, IBrush> Map = new()
    {
        [Unit.Memory] = Brush.Parse("#3F6E00"), [Unit.Speed] = Brush.Parse("#1F5F9E"), [Unit.Time] = Brush.Parse("#8A5D00"),
        [Unit.Count] = Brush.Parse("#6A35B8"), [Unit.Money] = Brush.Parse("#B8391A"), [Unit.Constant] = Brush.Parse("#566052"),
    };
    public static IBrush Of(Unit u) => Map[u];
}
