using System.Diagnostics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Avalonia.Markup.Xaml;
using Avalonia.Media;
using Avalonia.Threading;

namespace InferenceLabs;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        // A stray exception on the UI thread (an async void handler, say) is logged and shown, not fatal.
        Dispatcher.UIThread.UnhandledException += OnUnhandledException;
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            desktop.MainWindow = new MainWindow(Program.Options);
            if (!OperatingSystem.IsWindows()) CloseOnSignals(desktop.MainWindow);
        }
        base.OnFrameworkInitializationCompleted();
    }

    static readonly List<PosixSignalRegistration> Signals = new();
    static long _firstSignal;      // Environment.TickCount64 + 1 at the first signal; 0 before it

    /// <summary>
    /// On Linux: a kill, a logout, Ctrl-C in the terminal it was started from, or that terminal closing closes the
    /// window the normal way, so the lab servers (each in a session of its own) are stopped and their stop recorded
    /// instead of keeping the GPU. Signals often come in bursts (a closing terminal sends SIGHUP twice; a logout sends
    /// SIGTERM, then SIGHUP), so those within 5 s of the first wait for its close; one sent again later ends the app at
    /// once, and so does a close still unfinished after 20 s.
    /// </summary>
    static void CloseOnSignals(Window w)
    {
        foreach (var s in new[] { PosixSignal.SIGTERM, PosixSignal.SIGINT, PosixSignal.SIGHUP })
            Signals.Add(PosixSignalRegistration.Create(s, ctx =>
            {
                long now = Environment.TickCount64 + 1;
                long first = Interlocked.CompareExchange(ref _firstSignal, now, 0);
                if (first == 0)
                {
                    ctx.Cancel = true;
                    Dispatcher.UIThread.Post(() => { if (w.IsVisible) w.Close(); });   // already closing: nothing to do
                    _ = Task.Delay(TimeSpan.FromSeconds(20)).ContinueWith(_ => Environment.Exit(1), TaskScheduler.Default);
                }
                else if (now - first < 5000) ctx.Cancel = true;                       // part of the same burst
                // else: the default action, which ends the app now
            }));
    }

    bool _showing;

    void OnUnhandledException(object? sender, DispatcherUnhandledExceptionEventArgs e)
    {
        var ex = e.Exception;
        if (ex is OutOfMemoryException) return;   // nothing sensible left to do
        e.Handled = true;
        Trace.WriteLine("Unhandled UI exception: " + ex);
        string? log = null;
        if (!Notebook.ReadOnly)
        {
            try
            {
                Directory.CreateDirectory(Paths.Runs);
                log = Path.Combine(Paths.Runs, "app-errors.log");
                File.AppendAllText(log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {ex}{Environment.NewLine}{Environment.NewLine}");
            }
            catch (Exception io) when (io is IOException or UnauthorizedAccessException) { log = null; }
        }
        // One message at a time: a handler that keeps failing must not stack up windows.
        if (_showing || ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime { MainWindow: { IsVisible: true } owner }) return;
        _showing = true;
        var dialog = new Window
        {
            Title = "Something went wrong",
            Width = 560,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            Background = Skin.Card,
            FontFamily = Skin.Sans,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
        };
        dialog.Content = new StackPanel
        {
            Margin = new Thickness(24),
            Spacing = 12,
            Children =
            {
                Ui.T("Something went wrong, but the app is still running", 18, Skin.Ink, FontWeight.SemiBold),
                Ui.T(ex.GetType().Name + ": " + ex.Message, 14, Skin.Soft),
                Ui.T(log is null ? "The details went to the debug trace." : "The details are in " + log + ".", 13, Skin.Soft),
                new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Children = { Ui.Btn("OK", dialog.Close, "nv") } },
            },
        };
        dialog.Closed += (_, _) => _showing = false;
        try { dialog.Show(owner); }
        catch (InvalidOperationException) { _showing = false; }
    }
}
