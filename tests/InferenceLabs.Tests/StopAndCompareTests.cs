using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Stopping what runs in Ubuntu when the window closes, and how a prediction is compared with a measurement.</summary>
public class StopAndCompareTests
{
    [Theory]
    [InlineData("-2", -1.5, "%", "+0.5 points vs your -2%")]      // a negative change, compared in points, not as -175%
    [InlineData("−2", -1.5, "%", "+0.5 points vs your -2%")]      // the Unicode minus too
    [InlineData("80", 88, "%", "+8 points vs your 80%")]
    [InlineData("10", 12, "ms", "+20% vs your 10")]
    [InlineData("2-4", 3, "ms", "inside your range")]             // a range, not 2 and -4
    [InlineData("2-4", 5, "ms", "+25% outside your range")]
    [InlineData("-2 to 3", -4, "%", "-2 points outside your range")]   // below the range: a minus, in points
    [InlineData("0-5", -1.5, "%", "-1.5 points outside your range")]   // a bound of 0: no division by it
    [InlineData("0-5", -1.5, "ms", "-1.5 ms outside your range")]
    [InlineData("-5 to -1", -3, "%", "inside your range")]             // a range of two negative numbers
    [InlineData("80-90", 95, "%", "+5 points outside your range")]
    [InlineData("10 -20", 15, "ms", "inside your range")]              // read as 10 to 20
    [InlineData("-10", -12, "ms", "-20% vs your")]                     // further below a negative prediction: a minus
    [InlineData("\uFF13", 3, "ms", "measured: 3")]                   // a full-width digit: no comparison, no exception
    [InlineData("\u0663", 3, "ms", "measured: 3")]                   // an Arabic-Indic digit, likewise
    [InlineData("80", 79.96, "%", "· 0 points vs your 80%")]             // no "-0"
    [InlineData("0-5", -1.5, "", "-1.5 outside your range")]           // no unit, no double space
    [InlineData("-3 -5", -4, "ms", "inside your range")]               // two negative numbers
    [InlineData("80%-90%", 85, "%", "inside your range")]              // a unit between the numbers
    [InlineData("2 ms - 4 ms", 3, "ms", "inside your range")]
    [InlineData("3,5", 3.5, "ms", "· 0% vs your")]                      // a decimal comma
    [InlineData("1,000-2,000", 1500, "tok/s", "inside your range")]    // commas that group thousands
    [InlineData("–3", -3, "ms", "· 0% vs your")]                        // an en dash used as a minus
    [InlineData(".5", 0.5, "s", "· 0% vs your")]
    [InlineData("3 to -5", -1, "ms", "inside your range")]             // "to" is the separator, not a unit
    [InlineData("0 to -5", -3, "%", "inside your range")]
    [InlineData("-5 to-1", 0, "ms", "+100% outside your range")]     // -5 to -1, not -5 to +1
    [InlineData("3 into 5", 4, "ms", "+33% vs your")]
    [InlineData("2to4", 3, "ms", "inside your range")]                 // "to" touching the numbers still separates
    [InlineData("2 to4", 3, "ms", "inside your range")]
    [InlineData("80%to90%", 85, "%", "inside your range")]
    [InlineData("3 onto 5", 4, "ms", "+33% vs your")]
    [InlineData("0,500", 0.5, "s", "· 0% vs your")]                  // "into" is a word, not "to": no range, 3 is read
    [InlineData("0,001", 0.001, "s", "· 0% vs your")]                  // a lone 0 before the comma: a decimal
    [InlineData("12,345", 12345, "tok/s", "· 0% vs your")]             // thousands
    [InlineData("1,000,000", 1000000, "tok/s", "· 0% vs your")]
    public void A_prediction_keeps_its_sign_and_a_percentage_is_compared_in_points(string predicted, double measured, string unit, string expected) =>
        Assert.Contains(expected, StepView.Compare(predicted, measured, unit).text);

    [AvaloniaFact]
    public void Reset_drops_an_open_edit_and_Run_uses_an_edit_not_yet_saved()
    {
        using var tmp = new TempRuns();
        var lab = new LabView(ContentLoader.LoadLabs().Single(l => l.Id == "lab1"), new AppState(new Glossary()));
        var w = new Window { Width = 1400, Height = 900, Content = lab };
        w.Show();
        Dispatcher.UIThread.RunJobs();
        var step = lab.Ctx.Steps.First(s => s.Command is not null);
        var def = lab.Ctx.Lab.AllSteps.Single(s => s.Id == step.Id);
        var cmd = step.Command!;
        Button Btn(string text) => cmd.GetVisualDescendants().OfType<Button>().First(b => b.Content as string == text);
        TextBox Editor() => cmd.GetVisualDescendants().OfType<TextBox>().Single(t => t.IsVisible);

        Btn("Edit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Editor().Text = "echo my edit";
        Btn("Reset").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Assert.Equal(def.Command, lab.Ctx.CommandFor(def));        // Reset means the lab's command, not the edit saved again

        Btn("Edit").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Dispatcher.UIThread.RunJobs();
        Editor().Text = "echo my edit";
        cmd.CommitEdit();                                          // what Run does first
        Assert.Equal("echo my edit", lab.Ctx.CommandFor(def));
        w.Close();
    }

    [Fact]
    public void A_huge_pasted_prediction_is_read_quickly()
    {
        var huge = "1" + string.Concat(Enumerable.Repeat(",000", 20000));   // 80,001 characters
        var sw = System.Diagnostics.Stopwatch.StartNew();
        StepView.Compare(huge, 3, "ms");
        Assert.True(sw.ElapsedMilliseconds < 500, $"{sw.ElapsedMilliseconds} ms");
    }

    [Fact]
    public void A_lab_is_named_by_its_number() =>
        Assert.Equal(("Lab 2", "Lab 12", "setup"), (LabContext.Name("lab2"), LabContext.Name("lab12"), LabContext.Name("setup")));

    [Fact]
    public async Task Closing_the_app_stops_every_process_group_in_Ubuntu_not_only_the_first()
    {
        if (Environment.GetEnvironmentVariable("TOKENPATH_WSL_TESTS") != "1") { Assert.Skip("set TOKENPATH_WSL_TESTS=1 to start two runners in WSL"); return; }
        var a = new WslRunner(Paths.Distro);
        var b = new WslRunner(Paths.Distro);
        // Each prints its process group and sleeps, the way a step's script does; the sleeps are told apart by length.
        string Script(int secs) => ScriptBuilder.Build($"sleep {secs}", "/");
        var ra = a.RunAsync(Script(571));
        var rb = b.RunAsync(Script(572));
        for (int i = 0; i < 300 && (a.Pgid is null || b.Pgid is null); i++) await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.NotNull(a.Pgid);
        Assert.NotNull(b.Pgid);

        var sw = Stopwatch.StartNew();
        WslRunner.StopAllBlocking([a, b, null]);   // synchronous, as the window's close handler calls it
        sw.Stop();
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(10), $"took {sw.Elapsed.TotalSeconds:0.0} s");
        await Task.WhenAll(ra, rb).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.False(a.IsRunning);
        Assert.False(b.IsRunning);
        // Neither sleep survives in Ubuntu: killing wsl.exe alone would have left them running.
        var (_, left) = await WslRunner.Capture(Paths.Distro, "pgrep -fc '^sleep 57[12]$' || true");
        Assert.Equal("0", left.Trim());
    }
}
