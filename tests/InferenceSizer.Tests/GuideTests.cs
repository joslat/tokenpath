using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Styling;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceLabs.Calculator;
using InferenceLabs.Calculator.Guide;
using InferenceLabs.Calculator.ViewModels;
using InferenceSizer.Core;
using Xunit;
using static InferenceSizer.Tests.Host;

namespace InferenceSizer.Tests;

/// <summary>Drives the real control in a window without a screen. Set SIZER_SHOTS to a folder to keep a picture of every screen.</summary>
public class GuideTests
{
    static readonly Catalog C = Catalog.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "catalog.json")));

    static (Window, CalculatorViewModel) OpenVm()
    {
        var (w, view) = Open();
        return (w, view.ViewModel);
    }

    [AvaloniaFact]
    public void EveryScreenOfEveryTaskRenders()
    {
        var (w, vm) = OpenVm();
        Shoot(w, "home");
        var tasks = vm.Tasks.Append(Hand.Task).ToArray();
        for (var t = 0; t < tasks.Length; t++)
        {
            vm.OpenTaskCommand.Execute(tasks[t]);
            for (var i = 0; i < vm.StepItems.Count; i++)
            {
                Assert.Same(vm.StepItems[i], vm.Current);
                Shoot(w, $"t{t + 1}-{i + 1}");
                vm.NextCommand.Execute(null);
            }
            Assert.True(vm.IsHome);
        }
    }

    [AvaloniaFact]
    public void EveryScreenRendersForEveryModelGpuAndSplit()
    {
        var (w, vm) = OpenVm();
        // The calculator is dark only: in a light host it must still draw itself dark.
        foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
        {
            Application.Current!.RequestedThemeVariant = theme;
            foreach (var preset in Presets.All)
            {
                vm.SelectedPreset = preset;
                Dispatcher.UIThread.RunJobs();
                Assert.Null(vm.Warning);
                vm.OpenTaskCommand.Execute(vm.Tasks[0]);
                foreach (var item in vm.StepItems.ToArray()) { vm.Current = item; Shoot(w, $"{theme}-{preset.Name[..5].Trim(',', ' ')}-{item.Number}"); }
            }
        }
        Application.Current!.RequestedThemeVariant = ThemeVariant.Dark;
        // Extremes: the picture and the texts must survive setups that make no sense.
        vm.OpenTaskCommand.Execute(vm.Tasks[2]);
        foreach (var task in vm.Tasks)
        {
            vm.OpenTaskCommand.Execute(task);
            foreach (var item in vm.StepItems.ToArray())
            {
                vm.Current = item;
                foreach (var input in vm.Inputs)
                    foreach (var end in new[] { 0.0, 1.0 })
                    {
                        if (input is NumberInput n) n.Position = end;
                        else if (input is ChoiceInput c) c.Selected = c.Items[end == 0 ? 0 : ^1];
                        Dispatcher.UIThread.RunJobs();
                        Assert.NotNull(w.CaptureRenderedFrame());
                    }
            }
        }
        // And the hand, after all that.
        vm.HomeCommand.Execute(null);
        Assert.NotNull(w.CaptureRenderedFrame());
    }

    [AvaloniaFact]
    public void ClicksWalkTheChatbotToItsAnswer()
    {
        var (w, vm) = OpenVm();
        w.KeyPressQwerty(PhysicalKey.Tab, RawInputModifiers.None);
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        Dispatcher.UIThread.RunJobs();
        var next = w.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "NextButton");
        for (var i = 0; i < 10; i++)
        {
            var p = next.TranslatePoint(new Point(next.Bounds.Width / 2, next.Bounds.Height / 2), w)!.Value;
            w.MouseDown(p, MouseButton.Left);
            w.MouseUp(p, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        Assert.True(vm.IsAnswer);
        Assert.Contains("12 copies", vm.Export());
        Assert.Contains("3 servers", vm.Export());
        Assert.Contains("$1.54", vm.Export());
    }

    [AvaloniaFact]
    public void ClickingATaskCardOpensIt()
    {
        var (w, vm) = OpenVm();
        var card = w.GetVisualDescendants().OfType<Button>().First(b => ReferenceEquals(b.DataContext, vm.Tasks[1]));
        var p = card.TranslatePoint(new Point(card.Bounds.Width / 2, card.Bounds.Height / 2), w)!.Value;
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(vm.Tasks[1], vm.Task);
    }

    [AvaloniaFact]
    public void AltKeysMoveBetweenSteps()
    {
        var (w, vm) = OpenVm();
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        Dispatcher.UIThread.RunJobs();
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(vm.StepItems[1], vm.Current);
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.Alt);
        w.KeyPressQwerty(PhysicalKey.ArrowLeft, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.Same(vm.StepItems[1], vm.Current);
        w.KeyPressQwerty(PhysicalKey.Home, RawInputModifiers.Alt);
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsHome);
    }

    [AvaloniaFact]
    public void ChangingAnInputUpdatesEveryLaterStep()
    {
        var (_, vm) = OpenVm();
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        vm.Current = vm.StepItems[5];
        var load = Assert.IsType<NumberInput>(vm.Inputs[0]);
        load.Number = 80;
        Assert.Equal(80, vm.Workload.AverageLoad);
        Assert.Equal("95 req/s", vm.Result);
        Assert.Equal("22", vm.StepItems[7].Result);
    }

    [AvaloniaFact]
    public void TypedNumbersAreKeptExactly()
    {
        var (w, vm) = OpenVm();
        vm.OpenTaskCommand.Execute(vm.Tasks[1]);
        vm.Current = vm.StepItems[2];
        Shoot(w, "typed");
        foreach (var n in vm.Inputs.OfType<NumberInput>()) { n.Number = 3697; Dispatcher.UIThread.RunJobs(); Assert.Equal(3697, n.Number); }
        Assert.Equal((3697, 3697), (vm.Workload.InputTokens, vm.Workload.OutputTokens));
    }

    /// <summary>The host may run in any culture; the calculator still writes 1,000.5 and never changes the culture.</summary>
    [AvaloniaFact]
    public void NumbersLookTheSameInEveryCulture()
    {
        var (culture, ui) = (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture);
        try
        {
            CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("de-DE");
            var (w, vm) = OpenVm();
            vm.OpenTaskCommand.Execute(vm.Tasks[1]);
            vm.Current = vm.StepItems[2];
            Dispatcher.UIThread.RunJobs();
            Shoot(w, "culture-de");
            Assert.Equal("de-DE", CultureInfo.CurrentCulture.Name);
            var boxes = w.GetVisualDescendants().OfType<NumericUpDown>().Where(b => b.IsEffectivelyVisible).ToArray();
            Assert.Contains(boxes, b => b.Text == "1,000");
            Assert.Contains(boxes, b => b.Text == "400");
            Assert.Contains(vm.Bottom, p => p is { Name: "tokens per request", Value: "1,400" });

            // Typing into a box reads en-US too: "1,500" is fifteen hundred, not one and a half.
            var input = boxes.First(b => b.Text == "1,000");
            input.Text = "1,500";
            input.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(1500, vm.Workload.InputTokens);
            Assert.Contains(vm.Bottom, p => p is { Name: "tokens per request", Value: "1,900" });
            Assert.Equal("de-DE", CultureInfo.CurrentCulture.Name);
        }
        finally { (CultureInfo.CurrentCulture, CultureInfo.CurrentUICulture) = (culture, ui); }
    }

    [AvaloniaTheory]
    [InlineData("500", true)]
    [InlineData("1,000", false)]
    [InlineData("534,2", true)]
    [InlineData("abc", false)]
    public void GuessFirstHidesTheResultUntilItIsRight(string guess, bool right)
    {
        var (w, vm) = OpenVm();
        vm.GuessFirst = true;
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        vm.Current = vm.StepItems[6];
        Assert.Equal("?", vm.Result);
        Assert.Equal("?", vm.StepItems[6].Result);
        Shoot(w, "guess");
        vm.Guess = guess;
        vm.CheckGuessCommand.Execute(null);
        Assert.Equal(right ? "534" : "?", vm.Result);
        Assert.NotEqual("", vm.GuessFeedback);
    }

    [AvaloniaFact]
    public void SplitTableFollowsDrill8()
    {
        var (w, vm) = OpenVm();
        vm.OpenTaskCommand.Execute(vm.Tasks[4]);
        vm.Current = vm.StepItems[1];
        Assert.Equal("TP4", vm.Result);
        Assert.IsType<NumberInput>(vm.Inputs[0]).Number = 40;
        Assert.Equal("TP2", vm.Result);
        vm.Splits[1].Itl = 45;
        Assert.Equal("TP4", vm.Result);
        Shoot(w, "splits");
    }

    [AvaloniaFact]
    public void TheAnswerCanBeSaidOnOneHand()
    {
        var (w, vm) = OpenVm();
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        vm.Current = vm.StepItems[^1];
        Shoot(w, "answer");
        Assert.Equal(["Fit", "Fast", "Flow", "Fleet", "Fee"], vm.HandSay.Select(x => x.Finger));
        Assert.StartsWith("Fit: Llama 3.1 70B in FP8 is 70 GB. With TP2 on H100, that leaves 74 GB for KV cache", vm.HandText());
        Assert.Contains("Fleet: A benchmark says one copy holds 4.5 req/s at the target. That is 12 copies, 24 GPUs, 3 servers, plus one for N+1.", vm.HandText());
        Assert.Contains("## On one hand", vm.Export());
        Assert.Contains("**Fee.** At $3.00 per GPU-hour", vm.Export());   // money in dollars and cents, as $0.10 for the 3070
    }

    [Fact]
    public void WorkloadAndProgressSurviveARestart()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var store = new Store(file);
            Assert.Null(store.Load(C));
            Assert.Empty(store.LoadProgress());
            var w = Presets.All[2].Create(C)!;
            store.Save(w, new Dictionary<StepId, int> { [StepId.Kv] = 2, [StepId.Peak] = 1 });
            Assert.Equal(w, store.Load(C));
            Assert.Equal(2, store.LoadProgress()[StepId.Kv]);
            Assert.Equal(1, store.LoadProgress()[StepId.Peak]);
            File.WriteAllText(file, "not json");
            Assert.Null(store.Load(C));
            Assert.Empty(store.LoadProgress());
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public void BrokenCatalogFallsBackWithAWarning()
    {
        var (catalog, warning) = Store.LoadCatalog("/no/such/file.json");
        Assert.Single(catalog.Models);
        Assert.NotNull(warning);
        var view = new CalculatorView(new CalculatorOptions("/no/such/file.json", null));
        Assert.NotNull(view.ViewModel.Warning);
        Assert.Equal("Llama 3.1 70B", view.ViewModel.Workload.Model.Name);
    }

    [AvaloniaFact]
    public void TheViewRemembersTheLastWorkloadThroughItsStore()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var (_, view) = Open(file);
            view.ViewModel.SelectedPreset = Presets.All.First(p => p.Name == Presets.Rtx3070);
            view.Save();
            var (_, again) = Open(file);
            Assert.Equal("Qwen3 0.6B", again.ViewModel.Workload.Model.Name);
            Assert.Equal("RTX 3070", again.ViewModel.Workload.Gpu.Name);
        }
        finally { File.Delete(file); }
    }
}
