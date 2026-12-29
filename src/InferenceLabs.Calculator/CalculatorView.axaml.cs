using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using InferenceLabs.Calculator.Guide;
using InferenceLabs.Calculator.ViewModels;

namespace InferenceLabs.Calculator;

/// <summary>
/// The guided sizing calculator as one control: the hand and the tasks, one question per screen, formula chips,
/// a to-scale picture per step, guess first, recall, and a finished answer to copy or save.
/// <para>Create it with <see cref="CalculatorView(CalculatorOptions)"/>, put it anywhere, and call <see cref="Save"/> when the app exits.</para>
/// </summary>
public partial class CalculatorView : UserControl
{
    readonly Store? _store;

    /// <summary>Everything on screen. Tests and hosts may drive it directly.</summary>
    public CalculatorViewModel ViewModel { get; }
    public CalculatorOptions Options { get; }

    /// <summary>For the XAML designer: <see cref="CalculatorOptions.Default"/>.</summary>
    public CalculatorView() : this(CalculatorOptions.Default) { }

    public CalculatorView(CalculatorOptions options)
    {
        Options = options;
        _store = options.StorePath is { } path ? new Store(path) : null;
        var (catalog, warning) = Store.LoadCatalog(options.CatalogPath);
        catalog = catalog.WithGpus(options.MoreGpus);
        ViewModel = new CalculatorViewModel(catalog, _store?.Load(catalog), _store?.LoadProgress()) { Warning = warning };
        DataContext = ViewModel;
        InitializeComponent();

        StepList.SelectionChanged += (_, _) => { WorkScroll.Offset = default; ExportStatus.Text = ""; HandStatus.Text = ""; };
        // Progress is small and precious: keep it as soon as it changes, not only on exit.
        ViewModel.ProgressChanged += Save;
        // The Alt + arrow keys are bound on this control, so they need the keyboard focus inside it.
        // When the page changes under the focused element (a task card, say), take the focus back.
        ViewModel.PropertyChanged += OnViewModelChanged;
    }

    /// <summary>Remembers the last workload and the recall progress in <see cref="CalculatorOptions.StorePath"/>. Call it when the app exits.</summary>
    public void Save() => _store?.Save(ViewModel.Workload, ViewModel.Progress);

    /// <summary>
    /// Offers a measured "one copy holds" on the Copies and Cost steps, with a button that puts it in.
    /// For example Lab 5's sweep: the requests per second at the highest concurrency that met the SLO.
    /// </summary>
    public void SetMeasured(double requestsPerSecond, string source) => ViewModel.SetMeasured(requestsPerSecond, source);

    /// <summary>
    /// Offers a measurement with the run's lengths, GPUs and energy, and opens the Cost step (unless the Copies or Cost
    /// step is open), where its own cost per million shows beside the estimate.
    /// </summary>
    public void SetMeasured(Measurement run)
    {
        ViewModel.SetMeasured(run);
        if (ViewModel.Step?.Id is not (StepId.Copies or StepId.Cost)) ViewModel.OpenStepCommand.Execute(StepId.Cost);
    }

    /// <summary>Removes the measurement offered by <see cref="SetMeasured"/>. The value in use stays.</summary>
    public void ClearMeasured() => ViewModel.ClearMeasured();

    void OnViewModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(CalculatorViewModel.IsHome) or nameof(CalculatorViewModel.Current))) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (!IsEffectivelyVisible) return;
            var focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() as Avalonia.Visual;
            if (focused is not { IsEffectivelyVisible: true } || !IsKeyboardFocusWithin) Focus();
        });
    }

    async void OnCopy(object? sender, RoutedEventArgs e) => ExportStatus.Text = await Copy(ViewModel.Export());

    async void OnCopyHand(object? sender, RoutedEventArgs e) => HandStatus.Text = await Copy(ViewModel.HandText());

    async Task<string> Copy(string text)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is not { } clipboard) return "Could not copy: no clipboard";
        try { await clipboard.SetTextAsync(text); return "Copied"; }
        catch (Exception x) { return "Could not copy: " + x.Message; }
    }

    async void OnSave(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        try
        {
            var file = await storage.SaveFilePickerAsync(new()
            {
                SuggestedFileName = "sizing-answer.md", DefaultExtension = "md",
                FileTypeChoices = [new("Markdown") { Patterns = ["*.md"] }],
            });
            if (file is null) return;
            await using var stream = await file.OpenWriteAsync();
            await using var writer = new StreamWriter(stream);
            await writer.WriteAsync(ViewModel.Export());
            ExportStatus.Text = "Saved";
        }
        catch (Exception x) { ExportStatus.Text = "Could not save: " + x.Message; }
    }
}
