using CommunityToolkit.Mvvm.ComponentModel;

namespace InferenceLabs.Calculator.ViewModels;

/// <summary>One thing the user can change on a step.</summary>
public abstract class InputViewModel(string label) : ObservableObject
{
    public string Label { get; } = label;
    /// <summary>Re-reads the workload after something else changed it.</summary>
    public abstract void Refresh();
}

public class ChoiceInput(string label, object[] items, Func<object> get, Action<object> set) : InputViewModel(label)
{
    public object[] Items { get; } = items;
    public object? Selected
    {
        get => get();
        set { if (value is not null && !value.Equals(get())) { set(value); OnPropertyChanged(); } }
    }
    public override void Refresh() => OnPropertyChanged(nameof(Selected));
}

/// <summary>A number with a slider and a box. The slider is logarithmic when the range is wide.</summary>
public class NumberInput(string label, string unit, double min, double max, double step, bool log, Func<double> get, Action<double> set) : InputViewModel(label)
{
    public string Unit { get; } = unit;
    public decimal Minimum => (decimal)min;
    public decimal Maximum => (decimal)max;
    public decimal Increment => (decimal)step;

    public decimal? Number
    {
        get => (decimal)get();
        set { if (value is { } v) Set((double)v); }
    }

    /// <summary>Slider position from 0 to 1.</summary>
    public double Position
    {
        get => log ? Math.Log(get() / min) / Math.Log(max / min) : (get() - min) / (max - min);
        set
        {
            // The slider writes its position back when a refresh moves it. Ignore that, or typed values would be rounded.
            if (Math.Abs(value - Position) < 1e-6) return;
            var v = log ? min * Math.Pow(max / min, value) : min + (max - min) * value;
            var grid = log ? Math.Max(step, Math.Pow(10, Math.Floor(Math.Log10(v)) - 1)) : step;
            Set(Math.Round(Math.Round(v / grid) * grid, 4));
        }
    }

    void Set(double v)
    {
        v = Math.Clamp(v, min, max);
        if (v == get()) return;
        set(v);
        Refresh();
    }

    public override void Refresh() { OnPropertyChanged(nameof(Number)); OnPropertyChanged(nameof(Position)); }
}
