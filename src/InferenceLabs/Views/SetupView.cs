using System.Globalization;
using Avalonia;
using InferenceSizer.Core;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;

namespace InferenceLabs;

/// <summary>"Are we ready?" Every prerequisite, checked for real, with a fix next to anything that isn't.</summary>
public sealed class SetupView : ScrollViewer
{
    // Without this a class derived from ScrollViewer gets no theme, so no template: nothing scrolls.
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    readonly AppState _app;
    readonly StackPanel _root = new() { Spacing = 18, Margin = new Thickness(28, 20, 28, 60), MaxWidth = 1200, HorizontalAlignment = HorizontalAlignment.Left };
    readonly TextBlock _fixMsg = Ui.T("", 13.5, Skin.CriticalText);

    public SetupView(AppState app)
    {
        _app = app;
        Content = _root;
        HorizontalScrollBarVisibility = Avalonia.Controls.Primitives.ScrollBarVisibility.Disabled;
        app.ReadyChanged += Build;
        // Picking a card rebuilds the page, which replaces the picker: after the pick has finished, not inside it.
        app.GpuChanged += () => Avalonia.Threading.Dispatcher.UIThread.Post(Build);
        Build();
    }

    static string Ago(DateTime? utc)
    {
        if (utc is not DateTime t) return "never";
        var local = t.ToLocalTime();
        var mins = (DateTime.UtcNow - t).TotalMinutes;
        var when = local.Date == DateTime.Today ? local.ToString("HH:mm", CultureInfo.InvariantCulture) : local.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
        return mins < 1 ? $"{when} (just now)" : mins < 90 ? $"{when} ({mins:0} min ago)" : when;
    }

    void Build()
    {
        _root.Children.Clear();
        var r = _app.Ready;

        _root.Children.Add(Ui.V(4,
            Ui.T("Setup", 28, Skin.Ink, FontWeight.SemiBold),
            Ui.T((ShellHost.Current.IsWsl ? "Everything Lab 1 needs, checked for real: in Windows, inside your Ubuntu, and online. "
                                          : "Everything Lab 1 needs, checked for real: on this machine and online. ") + "Fix what's red, then start Lab 1. " +
                 "Key values never appear: the checks print only lengths, prefixes and HTTP status codes.", 15, Skin.Soft)));

        _root.Children.Add(Ui.Tour(Banner(r), "TourSetupHead"));
        if (_fixMsg.Text?.Length > 0) _root.Children.Add(_fixMsg);

        int groupNo = 0;
        foreach (var g in ReadyReport.GroupOrder)
        {
            var rows = r.Rows.Where(x => x.Group == g).ToList();
            if (rows.Count == 0 && g is not ("Online services" or "Keys")) continue;
            var list = new StackPanel { Spacing = 0 };
            if (rows.Count == 0 && g == "Keys")
                list.Children.Add(Row(new ReadyCheck("keys", g, "NVIDIA and Hugging Face keys", Level.Info, "not checked yet",
                    ShellHost.Current.IsWsl ? "The checks look for them in Windows and in Ubuntu, by length and prefix only."
                                            : "The checks look for them in the environment and in ~/.inferencelabs.env, by length and prefix only.")));
            else if (rows.Count == 0)
                list.Children.Add(Row(new ReadyCheck("online", g, "Hugging Face, tokenizer and the NVIDIA endpoint", Level.Info, "not checked yet",
                    "Run all checks to test them. The NVIDIA check sends one tiny request (1 output token) with Lab 1's model.")));
            for (int i = 0; i < rows.Count; i++)
            {
                var row = Row(rows[i]);
                if (i > 0) row.BorderThickness = new Thickness(0, 1, 0, 0);
                list.Children.Add(row);
            }
            var sub = g switch
            {
                "Python tools" => "Lab 1's first steps install these. Missing is expected before you do them.",
                "Keys" => ShellHost.Current.IsWsl
                    ? "Windows user variables reach the app's runs automatically. Your own terminals need WSLENV and a line in ~/.bashrc."
                    : "Keys in the environment you start Tokenpath from, or in ~/.inferencelabs.env, reach the app's runs. Your own terminals read ~/.bashrc.",
                "Online services" => $"Last checked {Ago(r.OnlineAt)}.",
                "For later labs" => "Not needed for Lab 1. Good to know before Lab 5.",
                _ => "",
            };
            _root.Children.Add(Ui.Tour(Ui.V(8,
                Ui.H(10, Ui.T(g, 18, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(sub, 13, Skin.Dim)),
                Ui.Card(list, 6)), g == "Keys" ? "TourSetupKeys" : $"TourSetupGroup_{groupNo}"));
            if (g != "Keys") groupNo++;
        }
        _root.Children.Add(Ui.Tour(GpuCard(), "TourSetupGpu"));
    }

    /// <summary>The card the labs measure: where it came from, its numbers, and a picker for when Setup got it wrong.</summary>
    Control GpuCard()
    {
        var g = _app.Gpu;
        Control head = g == null
            ? (Control)Ui.T("No GPU found yet. Run the checks, or pick your card below.", 15, Skin.Soft)
            : Ui.V(2,
                Ui.H(10, Ui.T(g.Name, 15, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T(_app.GpuFrom?.Describe ?? "", 13.5, Skin.Dim, wrap: false)),
                Ui.T(GpuText.Specs(g), 14.5, Skin.Soft),
                g.Detected
                    ? Ui.T("Its bus width and bandwidth aren't known: pick your card below if it's in the list, or type the bus width into Labs 2 and 5 and the bandwidth into Labs 2, 11 and 12.", 13.5, Skin.Warn)
                    : Ui.T(g.Notes.Length > 0 ? g.Notes : $"Source: {g.Source}.", 13.5, Skin.Dim));

        const string auto = "The card Setup found";
        var picked = GpuPick.Load();
        // Data-center cards don't sit in a Windows PC: they're for Observe's simulator (one picked before stays listed).
        var choices = _app.Gpus.All.Where(c => c.Kind != "datacenter" || c.Id == picked).ToList();
        var items = new List<string> { auto };
        items.AddRange(choices.Select(c => $"{c.Name} · {GpuText.Specs(c)}"));
        var pick = new ComboBox { ItemsSource = items, MinWidth = 420, FontSize = 14, Name = "SetupGpuPick" };
        int at = picked == null ? 0 : choices.FindIndex(c => c.Id == picked) + 1;
        pick.SelectedIndex = Math.Max(0, at);
        pick.SelectionChanged += (_, _) =>
        {
            int i = pick.SelectedIndex;
            if (i < 0) return;
            string? id = i == 0 ? null : choices[i - 1].Id;
            if (id != GpuPick.Load()) _app.PickGpu(id);
        };
        var body = Ui.V(12, head);
        if (_app.GpuWarning is { } warn) body.Children.Add(Ui.T(warn, 13.5, Skin.Warn));
        body.Children.Add(Ui.V(4, Ui.T("The card in this PC", 13, Skin.Soft, FontWeight.SemiBold), pick,
            Ui.T("Labs 2, 11 and 12 take the memory bandwidth from it, and Labs 2 and 5 the bus width, unless you've typed your own. " +
                 "These labs measure the card in this PC, so pick another only when Setup got yours wrong or couldn't find it " +
                 "(nvidia-smi can't see it, say). A version the files don't describe, such as the GDDR6 RTX 4070, needs its values typed into the labs.", 12.5, Skin.Dim)));
        if (_app.Gpus.Problems.Count > 0)
            body.Children.Add(Ui.T("Card files that couldn't be read: " + string.Join("; ", _app.Gpus.Problems), 12.5, Skin.Warn));
        return Ui.V(8,
            Ui.H(10, Ui.T("Your GPU", 18, Skin.Ink, FontWeight.SemiBold, wrap: false), Ui.T("The card the labs measure.", 13, Skin.Dim)),
            Ui.Card(body, 16));
    }

    Border Banner(ReadyReport r)
    {
        var (level, headline, _) = r.Headline();
        if (_app.Checking) (level, headline) = (Level.Info, "Checking…");
        var (look, icon) = Checks.Look(level);
        var badge = new Border
        {
            Width = 52,
            Height = 52,
            CornerRadius = new CornerRadius(26),
            Background = look.Mark,
            VerticalAlignment = VerticalAlignment.Top,
            Child = new TextBlock
            {
                Text = _app.Checking ? "…" : icon,
                FontSize = 26,
                FontWeight = FontWeight.Bold,
                Foreground = Skin.OnNv,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            },
        };
        var counts = new WrapPanel();
        foreach (var lv in new[] { Level.Good, Level.Warn, Level.Bad, Level.Info })
        {
            int n = r.Rows.Count(x => x.Level == lv);
            if (n == 0) continue;
            var (lk, ic) = Checks.Look(lv);
            var p = Ui.Pill($"{ic} {n} {lv switch { Level.Good => "ok", Level.Warn => "to look at", Level.Bad => "to fix", _ => "for info" }}", lk.Text, lk.Mark);
            p.Margin = new Thickness(0, 0, 8, 0);
            counts.Children.Add(p);
        }
        var local = Ui.Btn("↻  Check again", () => _ = _app.RunChecksAsync(online: false));
        var all = Ui.Btn("Run all checks, online too", () => _ = _app.RunChecksAsync(online: true), "nv");
        ToolTip.SetTip(all, "Adds Hugging Face (token, Lab 1's tokenizer, Meta Llama access) and the NVIDIA endpoint. The endpoint check sends one request with 1 output token.");
        local.IsEnabled = all.IsEnabled = !_app.Checking;
        var buttons = Ui.H(10, local, all);
        if (level == Level.Good || (level == Level.Warn && !_app.Checking))
            buttons.Children.Add(Ui.Btn("Start Lab 1  →", () => _app.Navigate?.Invoke("lab1", null)));

        var text = Ui.V(6,
            Ui.T(headline, 22, look.Text == Skin.Info ? Skin.Ink : look.Text, FontWeight.SemiBold),
            Ui.T($"Local checks {Ago(r.LocalAt)} · online checks {Ago(r.OnlineAt)}", 13, Skin.Dim),
            counts,
            buttons);
        text.Margin = new Thickness(16, 0, 0, 0);
        var g = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        g.Children.Add(badge);
        Grid.SetColumn(text, 1);
        g.Children.Add(text);
        var card = Ui.Card(g, 22);
        card.BorderBrush = look.Mark;
        return card;
    }

    Border Row(ReadyCheck c)
    {
        var (look, icon) = Checks.Look(c.Level);
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("34,*,Auto") };
        var ic = Ui.T(icon, 17, look.Mark, FontWeight.Bold, wrap: false);
        ic.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(ic);
        // A wrap panel, not a row: in a narrow window a long summary moves under the title instead of being cut off.
        var title = Ui.T(c.Title, 15, Skin.Ink, FontWeight.SemiBold, wrap: false);
        title.Margin = new Thickness(0, 0, 10, 0);
        var head = new WrapPanel { Orientation = Orientation.Horizontal, Children = { title, Ui.T(c.Summary, 14.5, c.Level == Level.Info ? Skin.Soft : look.Text) } };
        var body = Ui.V(2, head);
        if (c.Detail.Length > 0) body.Children.Add(Ui.T(c.Detail, 13.5, Skin.Soft));
        Grid.SetColumn(body, 1);
        grid.Children.Add(body);
        if (c.FixLabel != null && c.FixAction != null)
        {
            var b = Ui.Btn(c.FixLabel, () => _ = Fix(c.FixAction), c.Level == Level.Bad ? "nv" : "ghost");
            b.VerticalAlignment = VerticalAlignment.Center;
            b.Margin = new Thickness(14, 0, 0, 0);
            b.IsEnabled = !_app.Checking;
            Grid.SetColumn(b, 2);
            grid.Children.Add(b);
        }
        return new Border { BorderBrush = Skin.Line, Padding = new Thickness(12, 12), Child = grid };
    }

    async Task Fix(string action)
    {
        _fixMsg.Text = "";
        var err = await _app.FixAsync(action);
        if (err != null) { _fixMsg.Text = err; Build(); }
    }
}
