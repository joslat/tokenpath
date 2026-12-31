using System.IO.Compression;
using System.Text.Json;
using Avalonia.Headless;
using Avalonia.Headless.XUnit;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Xunit;

namespace InferenceLabs.Tests;

/// <summary>Progress export and import (roadmap item 12): what travels, what stays, keys never, and an import that
/// changes nothing until it can do all of it.</summary>
public class ProgressArchiveTests
{
    const string Ts = "20260101-120000";

    static void Put(string root, string rel, string text = "x")
    {
        var f = Path.Combine(root, rel.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
    }

    /// <summary>A lab's notebook with one prediction and one run, and that run's folder.</summary>
    static void Lab(string runs, string lab, string prediction)
    {
        var dir = Path.Combine(runs, lab, "floor", Ts);
        Put(runs, $"{lab}/floor/{Ts}/profile_export_aiperf.json", "{\"ok\": true}");
        var nb = new Notebook();
        nb.Predictions["ttft"] = prediction;
        nb.Runs.Add(new RunRecord { StepId = "floor", RunDir = Paths.RunDirArg(dir), StartedUtc = new DateTime(2026, 1, 1, 12, 0, 0, DateTimeKind.Utc), Seconds = 3 });
        Put(runs, $"{lab}/notebook.json", JsonSerializer.Serialize(nb));
    }

    static string TempFile(string name) => Path.Combine(Path.GetTempPath(), $"tokenpath-test-{Guid.NewGuid().ToString("N")[..8]}-{name}");

    [Fact]
    public void An_export_takes_the_labs_the_Calculator_and_Observe_and_leaves_this_machine_s_files()
    {
        using var tmp = new TempRuns();
        Lab(tmp.Dir, "lab1", "300");
        Put(tmp.Dir, "calculator/last-workload.json", "{}");
        Put(tmp.Dir, "observe/sessions/s1.json", "{}");
        Put(tmp.Dir, "observe/observe-1.json", "{}");
        Put(tmp.Dir, "lab1/floor/" + Ts + "/.aiperf_results_ready.json", "{}"); // a dot-file inside a run travels
        // This machine's: Setup's results, the card picked, logs, backups, and the app's working copies.
        Put(tmp.Dir, "setup.json", "{}");
        Put(tmp.Dir, "gpu.json", "{}");
        Put(tmp.Dir, "app-errors.log");
        Put(tmp.Dir, "tokenpath.log");
        Put(tmp.Dir, "backups/before-import-1.zip");
        Put(tmp.Dir, ".import-1234abcd/lab1/notebook.json");
        Put(tmp.Dir, "lab1/notebook.json.tmp");
        Put(tmp.Dir, "lab1/notebook.json.broken");
        Put(tmp.Dir, "somethingelse/file.txt");

        var names = ProgressArchive.Collect(tmp.Dir).Select(i => i.Name).ToList();
        Assert.Equal(new[]
        {
            "calculator/last-workload.json",
            "lab1/floor/" + Ts + "/.aiperf_results_ready.json",
            "lab1/floor/" + Ts + "/profile_export_aiperf.json",
            "lab1/notebook.json",
            "observe/observe-1.json",
            "observe/sessions/s1.json",
        }, names.OrderBy(n => n, StringComparer.Ordinal));

        var zip = TempFile("export.zip");
        try
        {
            Assert.Equal(6, ProgressArchive.Export(tmp.Dir, zip, secrets: []));
            using var z = ZipFile.OpenRead(zip);
            Assert.Contains(z.Entries, e => e.FullName == ProgressArchive.ManifestName);
            using var m = JsonDocument.Parse(z.GetEntry(ProgressArchive.ManifestName)!.Open());
            Assert.Equal(ProgressArchive.Format, m.RootElement.GetProperty("format").GetInt32());
            Assert.Equal("lab1", m.RootElement.GetProperty("labs")[0].GetString());
            Assert.Equal(7, z.Entries.Count);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_export_refuses_a_file_that_holds_a_key_and_writes_nothing()
    {
        using var tmp = new TempRuns();
        Lab(tmp.Dir, "lab1", "300");
        var zip = TempFile("export.zip");

        // Shaped like an NVIDIA key, far into a file larger than one read, so it sits across a chunk's edge.
        var standIn = "nvapi-" + new string('t', 40);
        Put(tmp.Dir, "lab1/floor/" + Ts + "/inputs.json", new string('a', (1 << 20) - 10) + standIn);
        var ex = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Export(tmp.Dir, zip, secrets: []));
        Assert.Contains("lab1/floor/" + Ts + "/inputs.json", ex.Message);
        Assert.Contains("NVIDIA API key", ex.Message);
        Assert.DoesNotContain(standIn, ex.Message);
        Assert.False(File.Exists(zip));
        Assert.False(File.Exists(zip + ".tmp"));

        // Not shaped like any key, but the value of one set in the environment.
        Put(tmp.Dir, "lab1/floor/" + Ts + "/inputs.json", "{\"header\": \"Bearer tokenpath-stand-in-value\"}");
        ex = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Export(tmp.Dir, zip, secrets: ["tokenpath-stand-in-value"]));
        Assert.Contains("a key set in your environment", ex.Message);
        Assert.DoesNotContain("tokenpath-stand-in-value", ex.Message);
        Assert.False(File.Exists(zip));

        // AIPerf's own placeholder is not a key.
        Put(tmp.Dir, "lab1/floor/" + Ts + "/inputs.json", "{\"api_key\": \"<redacted>\"}");
        try { Assert.Equal(3, ProgressArchive.Export(tmp.Dir, zip, secrets: [])); }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_round_trip_brings_the_notebook_and_its_runs_and_finds_them_on_the_new_machine()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "300");
            Put(a.Dir, "observe/sessions/s1.json", "{}");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            var preview = ProgressArchive.Inspect(zip);
            Assert.Equal(new[] { "lab1" }, preview.Labs);
            Assert.Equal("300", preview.Notebooks["lab1"].Predictions["ttft"]);
            Assert.Equal(1, preview.Recordings);
            Assert.False(preview.Calculator);

            var r = ProgressArchive.Import(zip, b.Dir);
            Assert.Null(r.Backup); // nothing was here to back up
            Assert.Equal(3, r.Files);
            var nb = Notebook.Load("lab1");
            Assert.Equal("300", nb.Predictions["ttft"]);
            // The run folder was named for the other machine's runs folder: it now points at this one's.
            var dir = Paths.ResolveRunDir(nb.Runs.Single().RunDir);
            Assert.True(File.Exists(Path.Combine(dir, "profile_export_aiperf.json")), dir);
            Assert.StartsWith(Path.GetFullPath(b.Dir), Path.GetFullPath(dir));
            Assert.True(File.Exists(Path.Combine(b.Dir, "observe", "sessions", "s1.json")));
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_import_replaces_the_labs_it_holds_keeps_the_others_and_backs_up_first()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "from the file");
            Put(a.Dir, "calculator/last-workload.json", "{\"from\": \"file\"}");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            Lab(b.Dir, "lab2", "lab 2 here");
            Put(b.Dir, "lab1/other/" + Ts + "/kept.txt");
            Put(b.Dir, "calculator/last-workload.json", "{\"from\": \"here\"}");
            Put(b.Dir, "setup.json", "{\"this\": \"machine\"}");

            var r = ProgressArchive.Import(zip, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc));
            Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.Equal("lab 2 here", Notebook.Load("lab2").Predictions["ttft"]);
            Assert.True(File.Exists(Path.Combine(b.Dir, "lab1", "other", Ts, "kept.txt")), "a run folder already here stays");
            Assert.Contains("file", File.ReadAllText(Path.Combine(b.Dir, "calculator", "last-workload.json")));
            Assert.Contains("machine", File.ReadAllText(Path.Combine(b.Dir, "setup.json")));

            // The backup holds what was here, and is never exported again.
            Assert.NotNull(r.Backup);
            Assert.StartsWith(Path.Combine(b.Dir, "backups", "before-import-"), r.Backup);
            using (var bz = ZipFile.OpenRead(r.Backup!))
            {
                using var s = new StreamReader(bz.GetEntry("lab1/notebook.json")!.Open());
                Assert.Contains("here", s.ReadToEnd());
                Assert.NotNull(bz.GetEntry("lab2/notebook.json"));
                Assert.Null(bz.GetEntry("setup.json"));
            }
            Assert.DoesNotContain(ProgressArchive.Collect(b.Dir), i => i.Name.StartsWith("backups/", StringComparison.Ordinal));
        }
        finally { File.Delete(zip); }
    }

    /// <summary>A zip with the manifest and the given entries.</summary>
    static string Zip(params (string Name, string Text)[] entries) => ZipWith("{\"format\": 1}", entries);

    static string ZipWith(string? manifest, params (string Name, string Text)[] entries)
    {
        var zip = TempFile("crafted.zip");
        using var z = ZipFile.Open(zip, ZipArchiveMode.Create);
        if (manifest != null)
            using (var w = new StreamWriter(z.CreateEntry(ProgressArchive.ManifestName).Open())) w.Write(manifest);
        foreach (var (name, text) in entries)
            using (var w = new StreamWriter(z.CreateEntry(name).Open())) w.Write(text);
        return zip;
    }

    [Theory]
    [InlineData("lab1/../../evil.txt")]
    [InlineData("../evil.txt")]
    [InlineData("/etc/evil.txt")]
    [InlineData("C:/evil.txt")]
    [InlineData("lab1\\..\\..\\evil.txt")]
    [InlineData("lab1/.. /.. /evil.txt")]
    [InlineData("lab1/x./evil.txt")]
    [InlineData("somethingelse/evil.txt")]
    [InlineData("setup.json")]
    [InlineData("backups/evil.zip")]
    public void An_import_refuses_a_file_it_shouldn_t_unpack_and_changes_nothing(string name)
    {
        using var tmp = new TempRuns();
        Lab(tmp.Dir, "lab1", "here");
        var before = Directory.GetFiles(tmp.Dir, "*", SearchOption.AllDirectories).Order().ToList();
        var zip = Zip(("lab1/notebook.json", "{\"Predictions\": {\"ttft\": \"from the file\"}}"), (name, "evil"));
        try
        {
            var ex = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, tmp.Dir));
            Assert.Contains("nothing was imported", ex.Message);
            Assert.Equal(before, Directory.GetFiles(tmp.Dir, "*", SearchOption.AllDirectories).Order().ToList());
            Assert.DoesNotContain(Directory.GetDirectories(tmp.Dir, "*", SearchOption.AllDirectories), d => Path.GetFileName(d).StartsWith(".import-", StringComparison.Ordinal));
            Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(tmp.Dir)!, "evil.txt")));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Inspect_says_why_a_file_isn_t_a_progress_file()
    {
        var notZip = TempFile("not.zip");
        File.WriteAllText(notZip, "hello");
        var noManifest = ZipWith(null, ("lab1/notebook.json", "{}"));
        var newer = ZipWith("{\"format\": 99}");
        var noFormat = ZipWith("{\"app\": \"x\"}");
        var array = ZipWith("[1, 2]");
        var badNotebook = Zip(("lab1/notebook.json", "{ not json"));
        try
        {
            Assert.Contains("can't be read as a zip", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(notZip)).Message);
            Assert.Contains("no " + ProgressArchive.ManifestName, Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(noManifest)).Message);
            Assert.Contains("newer Tokenpath", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(newer)).Message);
            Assert.Contains("doesn't say its format", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(noFormat)).Message);
            Assert.Contains("can't be read", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(array)).Message);
            Assert.Contains("lab1/notebook.json", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(badNotebook)).Message);
        }
        finally { foreach (var f in new[] { notZip, noManifest, newer, noFormat, array, badNotebook }) File.Delete(f); }
    }

    static void Pump(int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until)
        {
            Dispatcher.UIThread.RunJobs();
            AvaloniaHeadlessPlatform.ForceRenderTimerTick();
            Thread.Sleep(10);
        }
    }

    static bool PumpUntil(Func<bool> cond, int ms)
    {
        var until = DateTime.UtcNow.AddMilliseconds(ms);
        while (DateTime.UtcNow < until) { if (cond()) return true; Pump(20); }
        return cond();
    }

    static IEnumerable<string> Texts(Avalonia.Visual v) =>
        v.GetVisualDescendants().OfType<Avalonia.Controls.TextBlock>().Select(t => t.Text ?? "");

    [AvaloniaFact]
    public void Start_here_shows_what_an_import_would_change_then_imports_with_its_button()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "from the file");
            Put(a.Dir, "observe/sessions/s1.json", "{}");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = "start", Width = 1400, Height = 900 }) { Width = 1400, Height = 900 };
            w.Show();
            Pump(400);
            var start = w.GetVisualDescendants().OfType<StartView>().Single();
            Assert.Contains("Export progress…", start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Select(x => x.Content as string));

            _ = start.PreviewImport(zip, "export.zip");
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Import export.zip, made ", StringComparison.Ordinal)), 5000), "no preview");
            var lines = Texts(start).ToList();
            Assert.Contains(lines, t => t.StartsWith("• Lab 1: ", StringComparison.Ordinal) && t.Contains("steps in the file") && t.Contains("replaces this one"));
            Assert.Contains("• 1 Observe recording: added.", lines);
            Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]); // nothing changed yet

            var go = start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(x => x.Content as string == "Import");
            go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Imported 1 lab, ", StringComparison.Ordinal)), 5000), "no 'Imported' note");
            var note = Texts(start).First(t => t.StartsWith("Imported", StringComparison.Ordinal));
            Assert.Contains("saved as runs/backups/before-import-", note);
            Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.Single(Directory.GetFiles(Path.Combine(b.Dir, "backups"), "before-import-*.zip"));
            Assert.Contains("Export progress…", start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Select(x => x.Content as string));

            // A file that isn't a progress file says so where the card was, and changes nothing.
            var bad = TempFile("bad.zip");
            File.WriteAllText(bad, "hello");
            try
            {
                _ = start.PreviewImport(bad, "bad.zip");
                Assert.True(PumpUntil(() => Texts(start).Any(t => t.Contains("can't be read as a zip")), 5000), "no error note");
                Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);
            }
            finally { File.Delete(bad); }
            w.Close();
        }
        finally { File.Delete(zip); }
    }

    [AvaloniaFact]
    public void After_an_import_an_open_lab_shows_the_file_s_notebook_and_its_old_copy_can_t_write_over_it()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "from the file");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = "lab1", Width = 1400, Height = 900 }) { Width = 1400, Height = 900 };
            w.Show();
            Pump(400);
            var old = w.GetVisualDescendants().OfType<LabView>().Single();
            Assert.Equal("here", old.Ctx.Notebook.Predictions["ttft"]);

            ProgressArchive.Import(zip, b.Dir);
            old.Ctx.App.ProgressImported!.Invoke();
            Assert.DoesNotContain(old.Ctx, old.Ctx.App.OpenLabs);

            // Anything the old page still does writes nothing.
            old.Ctx.Notebook.Predictions["ttft"] = "stale";
            old.Ctx.Notebook.Save();
            Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);

            // Opened again, the lab reads the file's notebook.
            old.Ctx.App.Navigate!.Invoke("start", null);
            Pump(200);
            old.Ctx.App.Navigate!.Invoke("lab1", null);
            Pump(400);
            var again = w.GetVisualDescendants().OfType<LabView>().Single();
            Assert.NotSame(old, again);
            Assert.Equal("from the file", again.Ctx.Notebook.Predictions["ttft"]);
            w.Close();
        }
        finally { File.Delete(zip); }
    }
}
