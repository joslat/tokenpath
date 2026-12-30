using Avalonia.Controls;
using Avalonia.Headless.XUnit;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>A step's links: buttons that open a web page, such as a model's page before you choose to download it.</summary>
public class StepLinkTests
{
    static LinkDef Link(string url) => new() { Label = "page", Url = url };
    static string Fill(string url) => url.Replace("{{model}}", "RedHatAI/Qwen3-1.7B-FP8-dynamic");

    [Fact]
    public void A_link_fills_its_parameters_and_opens_only_https_on_the_host_it_names()
    {
        Assert.Equal("https://huggingface.co/RedHatAI/Qwen3-1.7B-FP8-dynamic", Link("https://huggingface.co/{{model}}").Resolve(Fill));
        Assert.Null(Link("http://huggingface.co/{{model}}").Resolve(Fill));             // not https
        Assert.Null(Link("javascript:alert(1)").Resolve(Fill));
        Assert.Null(Link("file:///C:/Windows/System32/calc.exe").Resolve(Fill));
        Assert.Null(Link("huggingface.co/{{model}}").Resolve(Fill));                   // not a full address
        // A parameter can fill the path, never move the link to another site.
        Assert.Null(Link("https://{{model}}/").Resolve(_ => "https://evil.example/"));
        Assert.Null(Link("https://huggingface.co{{model}}").Resolve(_ => "https://huggingface.co.evil.example/x"));
        Assert.Null(Link("https://huggingface.co/{{model}}").Resolve(_ => "https://huggingface.co@evil.example/x"));
        // A parameter left unfilled would open a page that doesn't exist (the braces are escaped, so it still parses).
        Assert.Null(Link("https://huggingface.co/{{nope}}").Resolve(u => u));
    }

    [Fact]
    public void Every_link_in_every_lab_opens_an_https_page_with_the_labs_defaults()
    {
        int links = 0;
        foreach (var lab in ContentLoader.LoadLabs())
        {
            var defaults = lab.Params.ToDictionary(p => p.Id, p => p.Default);
            string Defaults(string url) => System.Text.RegularExpressions.Regex.Replace(url, @"\{\{(\w+)\}\}",
                m => defaults.TryGetValue(m.Groups[1].Value, out var v) ? v : m.Value);
            foreach (var step in lab.AllSteps)
                foreach (var link in step.Links)
                {
                    links++;
                    Assert.False(string.IsNullOrWhiteSpace(link.Label), $"{lab.Id}/{step.Id}: a link needs a label");
                    Assert.DoesNotContain("{{", Defaults(link.Url));   // every parameter it names is one of the lab's
                    var url = link.Resolve(Defaults);
                    Assert.True(url is not null, $"{lab.Id}/{step.Id}: {link.Url} doesn't resolve to an https page");
                }
        }
        Assert.True(links >= 5, "Lab 12's check and download steps link to the models' pages, and its remove step to WSL's disk page");
    }

    [AvaloniaFact]
    public void Lab_12s_download_step_opens_each_models_page_and_follows_the_parameter()
    {
        using var tmp = new TempRuns();
        var opened = new List<string>();
        var was = StepView.OpenLink;
        StepView.OpenLink = opened.Add;
        try
        {
            var app = new AppState(new Glossary());
            var lab = new LabView(ContentLoader.LoadLabs().Single(l => l.Id == "lab12"), app);
            var w = new Window { Width = 1400, Height = 900, Content = lab };
            w.Show();
            Dispatcher.UIThread.RunJobs();
            Button Named(string name) => lab.GetVisualDescendants().OfType<Button>().Single(b => b.Name == name);

            Named("Link_get_0").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Named("Link_get_1").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new[] { "https://huggingface.co/RedHatAI/Qwen3-1.7B-FP8-dynamic",
                                 "https://huggingface.co/RedHatAI/Qwen3-1.7B-quantized.w4a16" }, opened);
            Assert.Equal("https://huggingface.co/RedHatAI/Qwen3-1.7B-FP8-dynamic", ToolTip.GetTip(Named("Link_get_0")));

            // Another copy typed in the parameters: the button opens that one, and says so on hover.
            lab.Ctx.SetParam("model_fp8", "Qwen/Qwen3-1.7B-FP8");
            Dispatcher.UIThread.RunJobs();
            Assert.Equal("https://huggingface.co/Qwen/Qwen3-1.7B-FP8", ToolTip.GetTip(Named("Link_get_0")));
            Named("Link_get_0").RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("https://huggingface.co/Qwen/Qwen3-1.7B-FP8", opened[^1]);
            w.Close();
        }
        finally { StepView.OpenLink = was; }
    }
}
