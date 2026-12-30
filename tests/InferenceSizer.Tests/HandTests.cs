using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Input;
using Avalonia.Threading;
using Avalonia.VisualTree;
using InferenceLabs.Calculator;
using InferenceLabs.Calculator.Guide;
using InferenceLabs.Calculator.ViewModels;
using InferenceLabs.Calculator.Views;
using Xunit;
using static InferenceSizer.Tests.Host;

namespace InferenceSizer.Tests;

/// <summary>The hand home, recall mode, and a measured "one copy holds" from the host.</summary>
public class HandTests
{
    static HandView HandOf(Window w) => w.GetVisualDescendants().OfType<HandView>().Single();

    static void Click(Window w, Visual target, Point at)
    {
        var p = target.TranslatePoint(at, w)!.Value;
        w.MouseMove(p);
        w.MouseDown(p, MouseButton.Left);
        w.MouseUp(p, MouseButton.Left);
        Dispatcher.UIThread.RunJobs();
    }

    static void Pick(CalculatorViewModel vm, string name) => vm.PickPieceCommand.Execute(vm.RecallPool.Single(p => p.Name == name));

    [AvaloniaFact]
    public void TheHandShowsEveryStepAndTheAnswerInThePalm()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        Shoot(w, "hand-explore");
        var hand = vm.HandState;
        Assert.Equal(["Fit", "Fast", "Flow", "Fleet", "Fee"], hand.Fingers.Select(f => f.Name));
        Assert.Equal([3, 3, 2, 2, 1], hand.Fingers.Select(f => f.Segments.Length));
        Assert.Equal(11, hand.Fingers.Sum(f => f.Segments.Length));
        var seg = hand.Fingers.SelectMany(f => f.Segments).ToDictionary(s => s.Id);
        Assert.Equal(("Weights", "70 GB"), (seg[StepId.Weights].Label, seg[StepId.Weights].Value));
        Assert.Equal(("KV / token", "320 KiB"), (seg[StepId.Kv].Label, seg[StepId.Kv].Value));
        Assert.Equal("51/s", seg[StepId.Peak].Value);
        Assert.Equal("$1.54", seg[StepId.Cost].Value);
        Assert.Equal("3 servers", hand.PalmBig);
        Assert.Equal("12 copies × TP2 = 24 GPUs", hand.PalmSmall);
        Assert.Equal("0 of 11 remembered", hand.Remembered);

        // Every segment can be found where it is drawn.
        var picture = HandOf(w);
        foreach (var id in Hand.Task.Steps) Assert.Equal(id, picture.SegmentAt(picture.CentreOf(id)!.Value));
    }

    [AvaloniaFact]
    public void ClickingASegmentOpensThatStep()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        var picture = HandOf(w);
        Click(w, picture, picture.CentreOf(StepId.InFlight)!.Value);
        Assert.Same(Hand.Task, vm.Task);
        Assert.Equal(StepId.InFlight, vm.Step!.Id);
        Assert.Equal("Middle finger: Flow", vm.FingerLabel);
        Assert.Equal(12, vm.StepItems.Count);
        Shoot(w, "hand-opened-inflight");

        vm.HomeCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        // The keyboard reaches every segment too.
        picture.Focus();
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        w.KeyPressQwerty(PhysicalKey.ArrowRight, RawInputModifiers.None);
        w.KeyPressQwerty(PhysicalKey.Enter, RawInputModifiers.None);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StepId.Kv, vm.Step!.Id);
    }

    [AvaloniaFact]
    public void ChangingANumberChangesTheHand()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.SelectedPreset = Presets.All.First(p => p.Name == Presets.Rtx3070);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("1 PC", vm.HandState.PalmBig);                 // a desktop card: PCs, not 8-GPU servers
        Assert.Equal("1 copy × TP1 = 1 GPU", vm.HandState.PalmSmall);
        Shoot(w, "hand-rtx3070");
        vm.OpenStepCommand.Execute(StepId.Fit);
        Shoot(w, "rtx3070-fit");
        vm.OpenStepCommand.Execute(StepId.Decode);
        Shoot(w, "rtx3070-decode");

        vm.OpenStepCommand.Execute(StepId.Weights);
        var model = Assert.IsType<ChoiceInput>(vm.Inputs[0]);
        model.Selected = "Llama 3.1 405B";
        Assert.Equal("Does not fit", vm.HandState.PalmBig);
        vm.HomeCommand.Execute(null);
        Shoot(w, "hand-does-not-fit");
    }

    [AvaloniaFact]
    public void Every_formula_can_be_recalled_in_order_for_every_preset()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        foreach (var preset in Presets.All)
        {
            vm.SelectedPreset = preset;
            Dispatcher.UIThread.RunJobs();
            if (vm.HandState.PalmBig == "Does not fit") continue;
            foreach (var id in Hand.Recall.Keys)
            {
                vm.Recall = false;
                vm.OpenStepCommand.Execute(id);
                vm.StartRecallCommand.Execute(null);
                Dispatcher.UIThread.RunJobs();
                var st = Steps.Get(id);
                var chips = st.Top(vm.Sizing).Concat(st.Bottom(vm.Sizing)).Where(p => !p.IsOperator).Select(p => p.Name).ToList();
                // One group letter per piece: a desktop card's fit formula has a piece more (the desktop's share).
                Assert.True(Hand.RecallFor(id, vm.Sizing).Groups.Length == chips.Count, $"{preset.Name}, {id}: {chips.Count} pieces");
                foreach (var name in chips) Pick(vm, name);   // the formula's own order is always right
                Assert.True(vm.RecallStage == 1, $"{preset.Name}, {id}: {vm.GuessFeedback}");
            }
        }
        vm.Recall = false;
        w.Close();
    }

    [AvaloniaFact]
    public void The_servers_result_is_labelled_PCs_on_a_desktop_card()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.OpenStepCommand.Execute(StepId.Servers);
        vm.SelectedPreset = Presets.All.First(p => p.Name == Presets.Rtx3070);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("PCs (one per copy)", vm.ResultLabel);
        vm.SelectedPreset = Presets.All.First(p => p.Name.StartsWith("Chatbot, 70B", StringComparison.Ordinal));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal("Servers (nodes)", vm.ResultLabel);
        vm.OpenStepCommand.Execute(StepId.Weights);
        Assert.Equal("Weights", vm.ResultLabel);
        w.Close();
    }

    [AvaloniaFact]
    public void Changing_the_scenario_mid_recall_starts_the_recall_again()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.SelectedPreset = Presets.All.First(p => p.Name == Presets.Rtx3070);
        Dispatcher.UIThread.RunJobs();
        vm.OpenStepCommand.Execute(StepId.Fit);
        vm.StartRecallCommand.Execute(null);
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(8, vm.RecallPool.Count);            // six pieces on a desktop card, and two that don't belong
        Pick(vm, "memory per copy");
        Pick(vm, "usable share");
        Pick(vm, "the desktop's share");
        // A data-center card: the formula loses the desktop's share, and the recall starts again.
        vm.SelectedPreset = Presets.All.First(p => p.Name.StartsWith("Chatbot, 70B", StringComparison.Ordinal));   // an H100
        Dispatcher.UIThread.RunJobs();
        Assert.True(vm.IsRebuilding);
        Assert.Equal(7, vm.RecallPool.Count);
        Assert.DoesNotContain(vm.RecallPool, p => p.Name == "the desktop's share");
        Assert.Equal(5, vm.Top.Concat(vm.Bottom).Count(p => p.IsSlot));

        // Once the formula is placed (estimating), and once the step is done, a new scenario also starts from the pieces.
        foreach (var finish in new[] { false, true })
        {
            var st = Steps.Get(StepId.Fit);
            foreach (var name in st.Top(vm.Sizing).Concat(st.Bottom(vm.Sizing)).Where(p => !p.IsOperator).Select(p => p.Name).ToList()) Pick(vm, name);
            Assert.Equal(1, vm.RecallStage);
            if (finish) { vm.RevealCommand.Execute(null); Assert.Equal(2, vm.RecallStage); }
            vm.SelectedPreset = Presets.All.First(p => p.Name.StartsWith(finish ? "Chatbot, 70B" : "Small helpdesk", StringComparison.Ordinal));
            Dispatcher.UIThread.RunJobs();
            Assert.Equal(0, vm.RecallStage);
            Assert.True(vm.IsRebuilding);
            Assert.False(vm.CanGuess);
            Assert.False(vm.ShowInputs);
            Assert.Equal("?", vm.Result);
            Assert.Equal(7, vm.RecallPool.Count);
            Assert.Equal(5, vm.Top.Concat(vm.Bottom).Count(p => p.IsSlot));
        }
        vm.Recall = false;
        w.Close();
    }

    [AvaloniaFact]
    public void RecallRebuildsTheFormulaThenTheEstimate()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.StartRecallCommand.Execute(null);
        Shoot(w, "hand-recall");
        vm.OpenStepCommand.Execute(StepId.Fit);
        Dispatcher.UIThread.RunJobs();

        // Five real pieces and two that do not belong; everything is hidden.
        Assert.True(vm.IsRebuilding);
        Assert.Equal(7, vm.RecallPool.Count);
        Assert.Equal("?", vm.Result);
        Assert.Equal("?", vm.StepItems.Single(i => i.Id == StepId.Fit).Result);
        Assert.Equal(5, vm.Top.Concat(vm.Bottom).Count(p => p.IsSlot));
        Assert.Empty(vm.Pieces);
        Shoot(w, "recall-fit-empty");

        // A distractor says why it does not belong.
        Pick(vm, "TFLOPS");
        Assert.True(vm.RecallPool.Single(p => p.Name == "TFLOPS").Wrong);
        Assert.Contains("Compute does not decide what fits.", vm.GuessFeedback);
        // A real piece in the wrong slot says so, and is not placed.
        Pick(vm, "weights");
        Assert.Contains("belongs in this formula, but not in the highlighted slot", vm.GuessFeedback);
        Assert.False(vm.RecallPool.Single(p => p.Name == "weights").Used);
        // Pieces of one group go in any order.
        Pick(vm, "usable share");
        Pick(vm, "memory per copy");
        Assert.Equal(["usable share", "memory per copy"], vm.Top.Where(p => p.IsChip).Select(p => p.Name));
        Assert.Equal(3, vm.Top.Concat(vm.Bottom).Count(p => p.IsSlot));
        Assert.True(vm.Top.Single(p => p.IsCurrentSlot) is { });
        Shoot(w, "recall-fit-midway");

        Pick(vm, "weights");
        Pick(vm, "tokens per request");
        Pick(vm, "KV per token");
        Assert.Equal(1, vm.RecallStage);
        Assert.Equal(1, vm.Progress[StepId.Fit]);
        Assert.Equal("?", vm.Result);
        Assert.True(vm.CanGuess);
        Shoot(w, "recall-fit-estimate");

        vm.Guess = "20";
        vm.CheckGuessCommand.Execute(null);
        Assert.StartsWith("Too low.", vm.GuessFeedback);
        Assert.Equal(1, vm.RecallStage);
        vm.Guess = "150";   // 161 fit: within 15%
        vm.CheckGuessCommand.Execute(null);
        Assert.Equal(2, vm.RecallStage);
        Assert.Equal("161", vm.Result);
        Assert.Equal(2, vm.Progress[StepId.Fit]);
        Assert.Contains("1 of 11 remembered", vm.GuessFeedback);
        Shoot(w, "recall-fit-remembered");

        // Show me reveals the answer but leaves the step dark.
        vm.Current = vm.StepItems.Single(i => i.Id == StepId.Weights);
        Pick(vm, "parameters");
        Assert.Equal(0, vm.RecallStage);
        vm.RevealCommand.Execute(null);
        Assert.Equal(2, vm.RecallStage);
        Assert.Equal("70 GB", vm.Result);
        Assert.Equal(0, vm.Progress.GetValueOrDefault(StepId.Weights));
        Assert.StartsWith("Shortcut:", vm.GuessFeedback);

        vm.Current = vm.StepItems.Single(i => i.Id == StepId.Kv);
        foreach (var name in new[] { "K and V", "layers", "KV heads", "head size", "bytes per number" }) Pick(vm, name);
        vm.HomeCommand.Execute(null);
        var seg = vm.HandState.Fingers.SelectMany(f => f.Segments).ToDictionary(s => s.Id);
        Assert.Equal((2, 1, 0), (seg[StepId.Fit].Progress, seg[StepId.Kv].Progress, seg[StepId.Weights].Progress));
        Assert.Equal("1 of 11 remembered", vm.HandState.Remembered);
        Shoot(w, "hand-recall-progress");

        vm.ClearProgressCommand.Execute(null);
        Assert.Equal("0 of 11 remembered", vm.HandState.Remembered);
        Assert.All(vm.HandState.Fingers.SelectMany(f => f.Segments), s => Assert.Equal(0, s.Progress));
    }

    [AvaloniaFact]
    public void ClickingPiecesInTheWindowWorks()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.StartRecallCommand.Execute(null);
        vm.OpenStepCommand.Execute(StepId.Weights);
        Dispatcher.UIThread.RunJobs();
        foreach (var name in new[] { "bytes per number", "parameters" })
        {
            var button = w.GetVisualDescendants().OfType<Button>().First(b => b.DataContext is PoolPiece p && p.Name == name);
            Click(w, button, new Point(button.Bounds.Width / 2, button.Bounds.Height / 2));
        }
        Assert.Equal(1, vm.RecallStage);
        var box = w.GetVisualDescendants().OfType<TextBox>().Single(t => t.Name == "GuessBox");
        Assert.True(box.IsEffectivelyVisible);
    }

    [AvaloniaFact]
    public void RecallAndGuessFirstTakeTurns()
    {
        var (_, view) = Open();
        var vm = view.ViewModel;
        vm.OpenTaskCommand.Execute(vm.Tasks[0]);
        vm.GuessFirst = true;
        vm.StartRecallCommand.Execute(null);
        Assert.False(vm.GuessFirst);
        Assert.True(vm.IsRebuilding);
        vm.GuessFirst = true;
        Assert.False(vm.Recall);
        Assert.False(vm.IsRebuilding);
        // The TP split comparison has no recall card: it stays as it is.
        vm.GuessFirst = false;
        vm.StartRecallCommand.Execute(null);
        vm.OpenTaskCommand.Execute(vm.Tasks[4]);
        vm.Current = vm.StepItems[1];
        Assert.False(vm.RecallActive);
        Assert.Equal("TP4", vm.Result);
    }

    [AvaloniaFact]
    public void ProgressIsSavedAsSoonAsItChanges()
    {
        var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".json");
        try
        {
            var (_, view) = Open(file);
            var vm = view.ViewModel;
            vm.StartRecallCommand.Execute(null);
            vm.OpenStepCommand.Execute(StepId.Copies);
            Pick(vm, "peak load");
            Pick(vm, "one copy holds");
            vm.Guess = "12";
            vm.CheckGuessCommand.Execute(null);
            // No Save() call: the view stored the progress itself.
            var (_, again) = Open(file);
            Assert.Equal(2, again.ViewModel.Progress[StepId.Copies]);
            Assert.Equal("1 of 11 remembered", again.ViewModel.HandState.Remembered);
        }
        finally { File.Delete(file); }
    }

    [AvaloniaFact]
    public void AMeasurementFromTheHostCanBeUsed()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        vm.OpenStepCommand.Execute(StepId.Copies);
        Assert.False(vm.ShowMeasured);

        view.SetMeasured(3.2, "Lab 5 sweep");
        Assert.True(vm.ShowMeasured);
        Assert.Equal("Measured: 3.2 req/s (Lab 5 sweep)", vm.MeasuredText);
        Assert.False(vm.MeasuredInUse);
        Shoot(w, "measured-offered");

        var use = w.GetVisualDescendants().OfType<Button>().Single(b => b.Name == "UseMeasuredButton");
        Dispatcher.UIThread.RunJobs();
        Click(w, use, new Point(use.Bounds.Width / 2, use.Bounds.Height / 2));
        Assert.Equal(3.2, vm.Workload.CopyLoad);
        Assert.True(vm.MeasuredInUse);
        Assert.Equal("16", vm.Result);   // 51 ÷ 3.2 = 15.9, round up
        Assert.Equal(3.2m, Assert.IsType<NumberInput>(vm.Inputs[0]).Number);
        Shoot(w, "measured-in-use");

        vm.Current = vm.StepItems.Single(i => i.Id == StepId.Cost);
        Assert.True(vm.ShowMeasured);
        vm.Current = vm.StepItems.Single(i => i.Id == StepId.Servers);
        Assert.False(vm.ShowMeasured);
        vm.Current = vm.StepItems[^1];
        Assert.Contains("Measured: one copy holds 3.2 req/s within the targets (Lab 5 sweep)", vm.Facts);

        view.ClearMeasured();
        vm.Current = vm.StepItems.Single(i => i.Id == StepId.Copies);
        Assert.False(vm.ShowMeasured);
        Assert.Equal(3.2, vm.Workload.CopyLoad);
        Assert.Throws<ArgumentOutOfRangeException>(() => view.SetMeasured(0, "nothing"));
    }

    [AvaloniaFact]
    public void A_measured_run_with_its_lengths_and_energy_is_priced_on_the_Cost_step()
    {
        var (w, view) = Open();
        var vm = view.ViewModel;
        // Lab 2's sweep at 8 users on an RTX 3070: 2.47 req/s of 256 output tokens, 246 mJ per output token.
        view.SetMeasured(new Measurement(2.47, "Lab 2, concurrency 8")
        {
            OutputTokens = 256, InputTokens = 128, Gpus = 1, Gpu = "RTX 3070", MjPerOutputToken = 246, KwhPrice = 0.30,
        });
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(StepId.Cost, vm.Step?.Id);                    // the hand-off opens the Cost step
        Assert.Equal("Measured: 2.47 req/s (Lab 2, concurrency 8) · 256 output tokens · 1 GPU (RTX 3070)", vm.MeasuredText);
        Assert.True(vm.ShowMeasuredCost);
        Assert.False(vm.MeasuredInUse);
        // 2.47 × 256 = 632 tokens/s on one GPU. At the default $3 per GPU-hour and 60% busy:
        // 3 ÷ (632.32 × 3600 × 0.6 ÷ 1e6) = $2.20 per million. Electricity: 246 ÷ 3600 × 0.30 = $0.0205 per million (just under, as a double).
        Assert.Contains("632 output tokens/s per GPU, so $2.20 per million at $3.00 per GPU-hour and 60% busy", vm.MeasuredCostText);
        Assert.Contains("246 mJ per output token, $0.020 per million at $0.30 per kWh, 0.9% of the rented price", vm.MeasuredCostText);
        Assert.Contains("The price per GPU-hour is for the H100 picked here: set what an hour of your RTX 3070 costs", vm.MeasuredCostText);
        Assert.Contains("Use the measurement", vm.MeasuredCostText);
        Shoot(w, "measured-cost");

        vm.UseMeasuredCommand.Execute(null);
        Assert.Equal(2.47, vm.Workload.CopyLoad);
        Assert.Equal(256, vm.Workload.OutputTokens);
        Assert.Equal(128, vm.Workload.InputTokens);
        Assert.Equal(1, vm.Workload.Tp);
        Assert.True(vm.MeasuredInUse);
        Assert.Equal("$2.20", vm.Result);                           // the formula now agrees with the run
        Assert.DoesNotContain("Use the measurement", vm.MeasuredCostText);

        // Changing a length the run fixed takes the measurement out of use again.
        vm.Inputs.OfType<NumberInput>().First(i => i.Label == "Output tokens").Number = 400;
        Assert.False(vm.MeasuredInUse);
    }
}
