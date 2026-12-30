using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using InferenceLabs.Observatory.Rendering;
using InferenceLabs.Observatory.Simulation;
using SkiaSharp;

namespace InferenceLabs.Observatory.Controls;

/// <summary>
/// Design an imaginary card: three sliders (bandwidth, memory, dense BF16 compute), what the simulator predicts for the
/// card as you drag, and a button that runs Simulated on it.
/// </summary>
public sealed class ImaginaryCardPanel : Border
{
    readonly Slider _bw, _mem, _tf;
    readonly TextBlock _bwText = Text("", Palette.Ink, 13), _memText = Text("", Palette.Ink, 13), _tfText = Text("", Palette.Ink, 13);
    readonly StackPanel _explain = new() { Spacing = 4 };
    readonly TextBlock _note = Text("", Palette.Amb, 12.5);
    readonly SimSpec _baseline;
    readonly double _powerW;

    /// <summary>Raised with the designed card when "Simulate this card" is pressed.</summary>
    public event Action<SimCard>? Chosen;
    public event Action? Cancelled;

    public ImaginaryCardPanel(SimSpec start, SimSpec baseline)
    {
        _baseline = baseline;
        _powerW = start.PowerLimitW;
        // The sliders run on a log scale: 100 GB/s to 20 TB/s is a range of 200×.
        _bw = LogSlider(ImaginaryCard.MinBandwidthGbs, ImaginaryCard.MaxBandwidthGbs, start.BandwidthBytesPerSecond / 1e9);
        _mem = LogSlider(ImaginaryCard.MinMemoryGb, ImaginaryCard.MaxMemoryGb, start.GpuMemoryBytes / (1024.0 * 1024 * 1024));
        double startTf = start.PrefillTokensPerSecond / baseline.PrefillTokensPerSecond * SimSpec.BaselineBf16Tflops;
        _tf = LogSlider(ImaginaryCard.MinTflops, ImaginaryCard.MaxTflops, startTf);
        _bw.Name = "ImaginaryBandwidth"; _mem.Name = "ImaginaryMemory"; _tf.Name = "ImaginaryCompute";
        foreach (var s in new[] { _bw, _mem, _tf }) s.PropertyChanged += (_, e) => { if (e.Property == RangeBase.ValueProperty) Update(); };

        var go = new Button { Content = "Simulate this card", Name = "ImaginarySimulate" };
        go.Classes.Add("nv");
        go.Click += (_, _) => Chosen?.Invoke(Card);
        var cancel = new Button { Content = "Cancel" };
        cancel.Classes.Add("ghost");
        cancel.Click += (_, _) => Cancelled?.Invoke();

        Child = new StackPanel
        {
            Spacing = 10, Width = 392,
            Children =
            {
                Text("Design an imaginary card", Palette.G, 15, FontWeight.SemiBold),
                Text("Only the card changes. The model (Qwen3-0.6B) and the fixed cost per step stay the RTX 3070's, so you see what the hardware alone buys; the scheduler takes vLLM's limits for the card's memory.", Palette.Soft, 12.5),
                Row("Memory bandwidth", _bw, _bwText, "How fast the weights and the KV cache are read: it sets the pace of each decode step."),
                Row("Memory", _mem, _memText, "Holds the weights and the KV cache: more of it, more users before vLLM queues or preempts."),
                Row("Dense BF16 compute", _tf, _tfText, "Tensor throughput: it sets how fast prompts are read (prefill), so TTFT."),
                new Border { Background = Brush(Palette.Card), CornerRadius = new CornerRadius(6), Padding = new Thickness(10, 8), Child = _explain },
                new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { go, cancel } },
                _note,
            },
        };
        Background = Brush(Palette.Panel);
        BorderBrush = Brush(Palette.Outline);
        BorderThickness = new Thickness(1);
        CornerRadius = new CornerRadius(8);
        Padding = new Thickness(12);
        KeyDown += (_, e) => { if (e.Key == Avalonia.Input.Key.Escape) { e.Handled = true; Cancelled?.Invoke(); } };
        Update();
    }

    /// <summary>A line under the buttons, e.g. why the card couldn't be picked.</summary>
    public void ShowNote(string text) => _note.Text = text;

    /// <summary>The card the sliders describe now.</summary>
    public SimCard Card => ImaginaryCard.Make(Value(_bw), Value(_mem), Value(_tf), _powerW);

    /// <summary>For tests: set the three numbers as the sliders would.</summary>
    public void Set(double bandwidthGbs, double memoryGb, double tflops)
    {
        _bw.Value = Math.Log(bandwidthGbs); _mem.Value = Math.Log(memoryGb); _tf.Value = Math.Log(tflops);
    }

    /// <summary>The prediction lines on show.</summary>
    public IReadOnlyList<string> Explanation => _explain.Children.OfType<TextBlock>().Select(t => t.Text ?? "").ToList();

    void Update()
    {
        _bwText.Text = Value(_bw).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) + " GB/s";
        _memText.Text = Value(_mem).ToString("0", System.Globalization.CultureInfo.InvariantCulture) + " GB";
        _tfText.Text = Value(_tf).ToString("#,0", System.Globalization.CultureInfo.InvariantCulture) + " TFLOPS";
        _explain.Children.Clear();
        foreach (var line in ImaginaryCard.Explain(Card.Spec, _baseline))
            _explain.Children.Add(Text(line, Palette.Ink, 13));
    }

    static double Value(Slider s) => Math.Exp(s.Value);

    // Log scale: an arrow key moves a fiftieth of the range (×1.11 for bandwidth), Page Up/Down a tenth.
    static Slider LogSlider(double min, double max, double value) => new()
    {
        Minimum = Math.Log(min), Maximum = Math.Log(max), Value = Math.Log(Math.Clamp(value, min, max)), Width = 150,
        SmallChange = (Math.Log(max) - Math.Log(min)) / 50, LargeChange = (Math.Log(max) - Math.Log(min)) / 10,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static Control Row(string label, Slider slider, TextBlock value, string tip)
    {
        var name = Text(label, Palette.Soft, 13);
        name.Width = 128;
        value.Width = 98;
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { name, slider, value } };
        ToolTip.SetTip(row, tip);
        return row;
    }

    static TextBlock Text(string text, SKColor color, double size, FontWeight weight = FontWeight.Normal) => new()
    {
        Text = text, Foreground = Brush(color), FontSize = size, FontWeight = weight, TextWrapping = TextWrapping.Wrap,
        VerticalAlignment = VerticalAlignment.Center,
    };

    static IBrush Brush(SKColor c) => new SolidColorBrush(Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue));
}
