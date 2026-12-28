using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.Styling;
using InferenceLabs.Observatory.Controls;

namespace InferenceLabs.Observatory.Tests;

/// <summary>Observe's "Road to Live" panel: which step it shows, and how each situation looks.</summary>
public class SetupStripTests
{
    sealed class FakeServer : ILocalServer
    {
        public List<SetupStep> List { get; set; } = new();
        public List<string> Lines { get; set; } = new();
        public List<string> Acts { get; } = new();
        public LocalServerState Is { get; set; } = LocalServerState.Stopped;
        public string Name => "vLLM 0.19.1 · Qwen/Qwen3-0.6B · port 8000";
        public string Endpoint => "http://127.0.0.1:8000";
        public LocalServerState State => Is;
        public string Detail => "";
        public Task CheckAsync() => Task.CompletedTask;
        public void Install() { }
        public void Download() { }
        public void Start() { }
        public Task StopAsync() => Task.CompletedTask;
        public void ShowOutput() { }
        public IReadOnlyList<SetupStep> Steps => List;
        public IReadOnlyList<string> RecentLines => Lines;
        public void Act(string stepId) => Acts.Add(stepId);
    }

    static SetupStep S(string id, SetupState st, string detail = "", string? action = null) => new(id, id switch
    {
        "wsl" => "WSL", "boot" => "Start-up", "gpu" => "GPU", "uv" => "uv", "vllm" => "vLLM", "model" => "Model", "server" => "Server", _ => "Live",
    }, st, detail) { Action = action };

    static readonly string[] Ids = { "wsl", "boot", "gpu", "uv", "vllm", "model", "server" };

    static List<SetupStep> Road(params (string id, SetupState st)[] set)
    {
        var d = set.ToDictionary(x => x.id, x => x.st);
        return Ids.Select(i => S(i, d.GetValueOrDefault(i, SetupState.Waiting), $"{i} detail")).ToList();
    }

    [Fact]
    public void TheCardShowsTheStepThatNeedsAttention()
    {
        var live = S("live", SetupState.Waiting);
        var steps = Road(("wsl", SetupState.Done), ("boot", SetupState.Warning), ("gpu", SetupState.Done), ("uv", SetupState.Done), ("vllm", SetupState.ToDo)).Append(live).ToList();
        Assert.Equal("vllm", SetupStrip.Focus(steps, null).Id);                 // a warning doesn't block: the next step does
        steps[3] = S("uv", SetupState.Problem);
        Assert.Equal("uv", SetupStrip.Focus(steps, null).Id);                   // a problem comes first
        Assert.Equal("boot", SetupStrip.Focus(steps, "boot").Id);               // a clicked step wins
        var done = Ids.Select(i => S(i, SetupState.Done)).Append(S("live", SetupState.Done)).ToList();
        Assert.Equal("live", SetupStrip.Focus(done, null).Id);
    }

    [Fact]
    public async Task EachSituationRendersAndFoldsAwayOnceLive()
    {
        var shots = new List<string>();
        await ViewTests.Session.Value.Dispatch(async () =>
        {
            var fake = new FakeServer();
            var liveStep = S("live", SetupState.Waiting, "after the server");
            var strip = new SetupStrip(fake, () => liveStep);
            var acted = new List<string>();
            strip.Acted += acted.Add;
            var w = new Window { Width = 840, Height = 330, Content = new Border { Background = new SolidColorBrush(Color.Parse("#0f140c")), Padding = new Avalonia.Thickness(12), Child = strip } };
            foreach (var (cls, bg) in new[] { ("nv", "#76b900"), ("ghost", "#1b2414"), ("stop", "#7a1f1f") })
                w.Styles.Add(new Style(x => x.OfType<Button>().Class(cls)) { Setters = { new Setter(Button.BackgroundProperty, new SolidColorBrush(Color.Parse(bg))) } });
            w.Show();

            async Task Shot(string name)
            {
                strip.Refresh();
                await ViewTests.Pump(w, 0.3);
                var frame = w.CaptureRenderedFrame();
                Assert.NotNull(frame);
                string png = Path.Combine(ShotRig.ShotFolder, $"setup-{name}.png");
                frame!.Save(png, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
                shots.Add(png);
            }

            // 1. WSL's service crashed: everything after it waits, the card says what to run.
            fake.List = Road(("wsl", SetupState.Problem));
            fake.List[0] = new SetupStep("wsl", "WSL", SetupState.Problem,
                "WSL's service has failed (Wsl/Service/E_UNEXPECTED). Run wsl --shutdown in a Windows terminal (it closes open Ubuntu windows), then try again.")
            { Action = "Check again", Fix = "wsl --shutdown", FixWhere = "a Windows terminal (it closes open Ubuntu windows)" };
            await Shot("1-wsl-crashed");

            // 2. Ubuntu is slow to start (a warning) and vLLM isn't installed: the card shows vLLM.
            fake.List = Road(("wsl", SetupState.Done), ("boot", SetupState.Warning), ("gpu", SetupState.Done), ("uv", SetupState.Done), ("vllm", SetupState.ToDo));
            fake.List[1] = new SetupStep("boot", "Start-up", SetupState.Warning,
                "Ubuntu's start-up never finishes: it waits on snapd.service, landscape-client.service. So the first command after a pause takes 20 s or more. Everything still works.")
            { Fix = "sudo systemctl disable --now landscape-client.service snapd.service snapd.socket snapd.seeded.service", FixWhere = "an Ubuntu terminal, then wsl --shutdown in a Windows terminal" };
            fake.List[4] = new SetupStep("vllm", "vLLM", SetupState.ToDo,
                "Not installed. Install vLLM puts 0.19.1 in ~/.venvs/vllm, as Lab 2 does: a few minutes, about 6 GB.") { Action = "Install vLLM" };
            await Shot("2-vllm-to-install");
            var install = FindButton(strip, "Install vLLM");
            Assert.NotNull(install);
            install!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { "vllm" }, acted);

            // 2b. Clicking the warning step shows its fix command.
            strip.Select("boot");
            await Shot("2b-vllm-to-install");

            strip.Select(null);
            // 3. Installing: the running step's last output lines show under the card.
            fake.List[4] = new SetupStep("vllm", "vLLM", SetupState.Running, "Installed 182 packages in 41.3s");
            fake.Lines = new() { "Resolved 182 packages in 2.1s", "Downloading torch (846.9MiB)", "Downloading nvidia-cudnn-cu12 (634.0MiB)", " Downloaded torch", "Installed 182 packages in 41.3s" };
            await Shot("3-installing");

            // 4. Live: everything done, the card folds away to one line.
            fake.List = Ids.Select(i => S(i, i == "boot" ? SetupState.Warning : SetupState.Done, $"{i} ok")).ToList();
            fake.Lines = new();
            fake.Is = LocalServerState.Ready;
            liveStep = S("live", SetupState.Done, "watching http://127.0.0.1:8000");
            await Shot("4-live");
            Assert.False(CardVisible(strip));

            w.Close();
            return true;
        }, TestContext.Current.CancellationToken);
        Assert.All(shots, p => Assert.True(new FileInfo(p).Length > 2000));
    }

    static Button? FindButton(Control root, string text)
    {
        if (root is Button b && b.Content as string == text) return b;
        foreach (var c in root.GetLogicalChildrenSafe())
            if (FindButton(c, text) is { } f) return f;
        return null;
    }

    static bool CardVisible(SetupStrip strip) => ((StackPanel)strip.Child!).Children[1].IsVisible;
}

static class LogicalExtensions
{
    public static IEnumerable<Control> GetLogicalChildrenSafe(this Control c) => c switch
    {
        Panel p => p.Children,
        Decorator d when d.Child is { } ch => new[] { ch },
        ContentControl cc when cc.Content is Control ch => new[] { ch },
        _ => Array.Empty<Control>(),
    };
}
