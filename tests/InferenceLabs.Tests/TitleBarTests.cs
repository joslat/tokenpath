using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>
/// The header is the window's title bar on Windows, so a click on it drags the window. A button in it is only
/// clickable when its role says so: the Tour button lacked it and did nothing. (Headless windows have no title bar,
/// so a click test can't see this; the roles can be checked.)
/// </summary>
public class TitleBarTests
{
    [AvaloniaFact]
    public void Every_button_in_the_title_bar_is_marked_clickable()
    {
        using var tmp = new TempRuns();
        var w = new MainWindow(new CliOptions { Lab = "start", Width = 1500, Height = 1000 }) { Width = 1500, Height = 1000 };
        w.Show();
        var until = DateTime.UtcNow.AddMilliseconds(1500);
        while (DateTime.UtcNow < until) { Dispatcher.UIThread.RunJobs(); AvaloniaHeadlessPlatform.ForceRenderTimerTick(); Thread.Sleep(10); }

        var bars = w.GetVisualDescendants().OfType<Control>()
            .Where(c => WindowDecorationProperties.GetElementRole(c) == WindowDecorationsElementRole.TitleBar).ToList();
        Assert.NotEmpty(bars);
        var buttons = bars.SelectMany(b => b.GetVisualDescendants().OfType<Button>()).Distinct().ToList();
        Assert.Contains(buttons, b => b.GetValue(Ui.TourProperty) == "TourHelp");
        var notClickable = buttons.Where(b => WindowDecorationProperties.GetElementRole(b) != WindowDecorationsElementRole.User)
            .Select(b => b.GetValue(Ui.TourProperty) ?? b.Name ?? b.Content?.ToString()).ToList();
        Assert.Empty(notClickable);
        w.Close();
    }
}
