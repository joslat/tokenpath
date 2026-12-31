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
            Assert.Equal(3, r.Files);
            // Nothing was here to replace, but the backup still says what the import added, so that it can be undone.
            var undo = ProgressArchive.Inspect(r.Backup!).Undo!;
            Assert.Equal(0, ProgressArchive.Inspect(r.Backup!).Files);
            Assert.Contains("lab1/notebook.json", undo.Remove);
            Assert.Contains("lab1", undo.Folders);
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

            // The backup holds what the import replaced (only that), and is never exported again.
            Assert.NotNull(r.Backup);
            Assert.StartsWith(Path.Combine(b.Dir, "backups", "before-import-"), r.Backup);
            using (var bz = ZipFile.OpenRead(r.Backup!))
            {
                using var s = new StreamReader(bz.GetEntry("lab1/notebook.json")!.Open());
                Assert.Contains("here", s.ReadToEnd());
                Assert.NotNull(bz.GetEntry("calculator/last-workload.json"));
                Assert.Null(bz.GetEntry("lab2/notebook.json"));
                Assert.Null(bz.GetEntry("setup.json"));
            }
            Assert.DoesNotContain(ProgressArchive.Collect(b.Dir), i => i.Name.StartsWith("backups/", StringComparison.Ordinal));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_notebook_in_use_stops_the_import_and_everything_is_put_back()
    {
        // Windows refuses to move a file another program holds open without delete sharing (an editor, a sync tool).
        if (!OperatingSystem.IsWindows()) Assert.Skip("Linux moves a file that is open");
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "file 1");
            Lab(a.Dir, "lab2", "file 2");
            Lab(a.Dir, "lab3", "file 3");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here 1");
            Lab(b.Dir, "lab2", "here 2");
            ProgressArchive.ArchiveException e;
            using (new FileStream(Path.Combine(b.Dir, "lab2", "notebook.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            Assert.StartsWith("Nothing was imported: runs/lab2/notebook.json couldn't be moved", e.Message);
            Assert.Contains("put back as it was", e.Message);
            Assert.False(e.Changed);
            // Lab 1 had been moved aside already: it is back, and Lab 3, which the file would have added, isn't there.
            Assert.Equal("here 1", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.Equal("here 2", Notebook.Load("lab2").Predictions["ttft"]);
            Assert.False(Directory.Exists(Path.Combine(b.Dir, "lab3")));
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
            Assert.Empty(Directory.Exists(Path.Combine(b.Dir, "backups")) ? Directory.GetFiles(Path.Combine(b.Dir, "backups")) : []);

            // Held with no sharing at all, it can't even be read to compare: the message still names it and says what to do.
            using (new FileStream(Path.Combine(b.Dir, "lab2", "notebook.json"), FileMode.Open, FileAccess.Read, FileShare.None))
                e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            Assert.StartsWith("Nothing was imported: runs/lab2/notebook.json couldn't be moved", e.Message);
            Assert.Contains("Close what has it open", e.Message);
            Assert.Equal("here 2", Notebook.Load("lab2").Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Importing_the_backup_undoes_the_import_and_its_own_backup_redoes_it()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "from the file");
            Lab(a.Dir, "lab3", "new lab");
            Put(a.Dir, "calculator/last-workload.json", "{\"from\": \"file\"}");
            Put(a.Dir, "observe/sessions/s1.jsonl", "{}");
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            Put(b.Dir, "lab1/other/" + Ts + "/kept.txt");
            Put(b.Dir, "calculator/last-workload.json", "{\"from\": \"here\"}");
            string Snapshot() => string.Join("\n", Directory.GetFiles(b.Dir, "*", SearchOption.AllDirectories)
                .Where(f => !Path.GetRelativePath(b.Dir, f).StartsWith("backups", StringComparison.Ordinal))
                .Select(f => Path.GetRelativePath(b.Dir, f) + "=" + File.ReadAllText(f)).Order(StringComparer.Ordinal))
                + "\n" + string.Join("\n", Directory.GetDirectories(b.Dir, "*", SearchOption.AllDirectories)
                .Where(d => !Path.GetRelativePath(b.Dir, d).StartsWith("backups", StringComparison.Ordinal))
                .Select(d => Path.GetRelativePath(b.Dir, d)).Order(StringComparer.Ordinal));
            var before = Snapshot();

            var r = ProgressArchive.Import(zip, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc));
            var after = Snapshot();
            Assert.NotEqual(before, after);
            var preview = ProgressArchive.Inspect(r.Backup!);
            Assert.NotNull(preview.Undo);

            var undo = ProgressArchive.Import(r.Backup!, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 1, 0, DateTimeKind.Utc));
            Assert.True(undo.Restored);
            Assert.True(undo.Removed > 0);
            Assert.Equal(before, Snapshot());                        // exactly as it was: lab3 and the recording gone too
            Assert.StartsWith(Path.Combine(b.Dir, "backups", "before-undo-"), undo.Backup);

            ProgressArchive.Import(undo.Backup!, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 2, 0, DateTimeKind.Utc));
            Assert.Equal(after, Snapshot());                         // and the undo undone
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_damaged_entry_is_refused_before_anything_changes()
    {
        var zip = TempFile("export.zip");
        using (var a = new TempRuns())
        {
            Lab(a.Dir, "lab1", "from the file");
            Put(a.Dir, "lab1/floor/" + Ts + "/console.log", string.Concat(Enumerable.Repeat("a line of output\n", 2000)));
            ProgressArchive.Export(a.Dir, zip, secrets: []);
        }
        // Break the console log's local header: the zip's directory still lists it, so only unpacking finds out.
        var bytes = File.ReadAllBytes(zip);
        var name = System.Text.Encoding.UTF8.GetBytes("lab1/floor/" + Ts + "/console.log");
        int at = bytes.AsSpan().IndexOf(name) - 30;
        Assert.True(at >= 0 && bytes[at] == (byte)'P' && bytes[at + 1] == (byte)'K');
        bytes[at] = bytes[at + 1] = 0;
        File.WriteAllBytes(zip, bytes);
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            ProgressArchive.Inspect(zip);                            // the preview can't tell
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            Assert.Contains("is damaged", e.Message);
            Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_file_dated_before_1980_still_exports()
    {
        var zip = TempFile("export.zip");
        using var a = new TempRuns();
        try
        {
            Lab(a.Dir, "lab1", "300");
            File.SetLastWriteTime(Path.Combine(a.Dir, "lab1", "notebook.json"), new DateTime(1975, 6, 1));
            ProgressArchive.Export(a.Dir, zip, secrets: []);
            Assert.Equal("300", ProgressArchive.Inspect(zip).Notebooks["lab1"].Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Theory]
    [InlineData("lab1/NUL")]
    [InlineData("lab1/x/nul.json")]
    [InlineData("lab1/COM1.txt")]
    [InlineData("lab1/aux/file")]
    public void A_name_Windows_keeps_for_a_device_is_refused_by_the_preview_too(string name)
    {
        var zip = Zip((name, "x"));
        try
        {
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(zip));
            Assert.Contains("holds a file it shouldn't", e.Message);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Two_names_that_differ_only_in_case_are_refused()
    {
        var zip = Zip(("lab1/notebook.json", "{}"), ("lab1/NOTEBOOK.json", "{}"));
        try { Assert.Contains("twice", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(zip)).Message); }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_key_in_a_file_s_name_in_a_url_or_written_after_the_check_is_never_exported()
    {
        string hf = "hf_" + new string('k', 34);
        using var a = new TempRuns();
        Lab(a.Dir, "lab1", "300");
        // In a name: only the name is reported, never the key.
        Put(a.Dir, $"lab1/floor/{Ts}/nvapi-{new string('n', 40)}.txt");
        var hit = ProgressArchive.FindKey(ProgressArchive.Collect(a.Dir), []);
        Assert.NotNull(hit);
        Assert.Contains("NVIDIA", hit.Value.What);
        Assert.DoesNotContain(new string('n', 40), ProgressArchive.KeyMessage(hit.Value));   // the name, cut before the key
        Assert.Contains("nvapi-…", hit.Value.File);
        File.Delete(Path.Combine(a.Dir, "lab1", "floor", Ts, $"nvapi-{new string('n', 40)}.txt"));

        // Right after a letter, as in a URL's query.
        Put(a.Dir, $"lab1/floor/{Ts}/console.log", "GET /resolve?token%3D" + hf);
        Assert.Contains("Hugging Face", ProgressArchive.FindKey(ProgressArchive.Collect(a.Dir), [])!.Value.What);

        // Written after the check: the write checks again, and leaves no file.
        Put(a.Dir, $"lab1/floor/{Ts}/console.log", "clean");
        var items = ProgressArchive.Collect(a.Dir);
        Assert.Null(ProgressArchive.FindKey(items, []));
        Put(a.Dir, $"lab1/floor/{Ts}/console.log", "later: " + hf);
        var zip = TempFile("export.zip");
        var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.WriteTo(items, zip, []));
        Assert.DoesNotContain(hf, e.Message);
        Assert.False(File.Exists(zip));
        Assert.False(File.Exists(zip + ".tmp"));

        // Written to a stream, the archive the refusal leaves behind holds nothing of the file with the key.
        var output = new MemoryStream();
        Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Write(items, output, secrets: []));
        using var left = new ZipArchive(new MemoryStream(output.ToArray()), ZipArchiveMode.Read);
        foreach (var entry in left.Entries)
        {
            using var r = new StreamReader(entry.Open());
            Assert.DoesNotContain(hf, r.ReadToEnd());
        }
    }

    /// <summary>runs/ as text, leaving out backups and import stages: what an import or an undo promises to keep.</summary>
    static string Snapshot(string dir) =>
        string.Join("\n", Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/'))
            .Where(f => !f.StartsWith("backups/", StringComparison.Ordinal) && !f.StartsWith(".import-", StringComparison.Ordinal))
            .Select(f => f + "=" + File.ReadAllText(Path.Combine(dir, f))).Order(StringComparer.Ordinal));

    /// <summary>A progress file written without the export's checks, as another program (or an older Tokenpath) could.</summary>
    static string RawExportOf(Action<string> fill)
    {
        var zip = TempFile("raw.zip");
        using var a = new TempRuns();
        fill(a.Dir);
        ProgressArchive.WriteTo(ProgressArchive.Collect(a.Dir), zip, []);
        return zip;
    }

    static string ExportOf(Action<string> fill)
    {
        var zip = TempFile("export.zip");
        using var a = new TempRuns();
        fill(a.Dir);
        ProgressArchive.Export(a.Dir, zip, secrets: []);
        return zip;
    }

    [Fact]
    public void A_backup_is_restored_only_from_this_machine_s_backups_folder()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        var outside = TempFile("friend.zip");
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            var r = ProgressArchive.Import(zip, b.Dir);
            Assert.NotNull(ProgressArchive.Inspect(r.Backup!, b.Dir).Undo);       // from its own folder: a backup
            // The same file anywhere else (a friend's "backup" with a list of files to remove): refused, changing nothing.
            File.Copy(r.Backup!, outside);
            var after = Snapshot(b.Dir);
            Assert.Contains("runs/backups/", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(outside, b.Dir)).Message);
            Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(outside, b.Dir));
            Assert.Equal(after, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); File.Delete(outside); }
    }

    [Fact]
    public void Importing_the_same_file_twice_changes_nothing_and_the_first_backup_still_undoes_it()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "observe/sessions/s1.jsonl", "{}"); });
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            var before = Snapshot(b.Dir);
            var first = ProgressArchive.Import(zip, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc));
            var after = Snapshot(b.Dir);
            var second = ProgressArchive.Import(zip, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 1, 0, DateTimeKind.Utc));
            Assert.Equal((0, 0), (second.Files, second.Removed));
            Assert.Null(second.Backup);
            Assert.Equal(after, Snapshot(b.Dir));
            Assert.Equal(first.Backup!, Assert.Single(Directory.GetFiles(Path.Combine(b.Dir, "backups"))));
            ProgressArchive.Import(first.Backup!, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 2, 0, DateTimeKind.Utc));
            Assert.Equal(before, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_import_cut_off_half_way_is_put_back_at_the_next_start()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "lab1/new/" + Ts + "/added.txt", "from the file"); });
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            Put(b.Dir, "lab1/other/" + Ts + "/mine.txt", "mine");
            var before = Snapshot(b.Dir);
            var r = ProgressArchive.Import(zip, b.Dir);
            Assert.NotEqual(before, Snapshot(b.Dir));

            // As the app being closed half-way leaves it: this notebook set aside, the file's run already in place.
            var nb = Path.Combine(b.Dir, "lab1", "notebook.json");
            var stage = Path.Combine(b.Dir, ".import-cut00001");
            Put(stage, "old/lab1/notebook.json", File.ReadAllText(nb));
            File.Delete(nb);
            File.WriteAllText(Path.Combine(stage, "import.json"),
                JsonSerializer.Serialize(new { backup = Path.GetRelativePath(b.Dir, r.Backup!).Replace('\\', '/') }));

            var said = ProgressArchive.Recover(b.Dir);
            Assert.NotNull(said);
            Assert.False(said.Value.Failed, said.Value.Text);
            Assert.Contains("What was there before it is back", said.Value.Text);
            Assert.Equal(before, Snapshot(b.Dir));
            Assert.False(Directory.Exists(stage));
            // The recovery backs up what it replaced, as every import does, but writes no mark of its own: cut off in
            // turn, the import's own mark does it again.
            var backups = Directory.GetFiles(Path.Combine(b.Dir, "backups")).Select(Path.GetFileName).Order(StringComparer.Ordinal).ToList();
            Assert.Equal(2, backups.Count);
            Assert.StartsWith("before-import-", backups[0]);
            Assert.StartsWith("before-recovery-", backups[1]);
            Assert.Contains("What it had brought so far is in runs/backups/before-recovery-", said.Value.Text);
            Assert.Equal("recovery", ProgressArchive.Inspect(Path.Combine(b.Dir, "backups", backups[1]!), b.Dir).Undo!.Before);

            // A stage with no mark had moved nothing yet: it is only removed.
            Put(b.Dir, ".import-early001/new/lab1/notebook.json", "{}");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal(before, Snapshot(b.Dir));
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Undo_on_a_new_machine_removes_what_the_import_added_and_redo_brings_it_back()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "calculator/last-workload.json", "{}"); Put(d, "observe/sessions/s1.jsonl", "{}"); });
        using var b = new TempRuns();
        try
        {
            var r = ProgressArchive.Import(zip, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc));
            var after = Snapshot(b.Dir);
            // Everything was added: the backup holds no file, only what to remove.
            var undo = ProgressArchive.Import(r.Backup!, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 1, 0, DateTimeKind.Utc));
            Assert.True(undo.Restored);
            Assert.Equal("", Snapshot(b.Dir));
            Assert.Equal(["backups"], Directory.GetDirectories(b.Dir).Select(Path.GetFileName));   // the folders it made are gone too
            ProgressArchive.Import(undo.Backup!, b.Dir, nowUtc: new DateTime(2026, 12, 31, 10, 2, 0, DateTimeKind.Utc));
            Assert.Equal(after, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); }
    }

    /// <summary>runs/ cut off half-way through importing <paramref name="zip"/>: returns the state before and the backup.</summary>
    static (string Before, string Backup) CutOff(string runs, string zip, string stageName)
    {
        Lab(runs, "lab1", "here");
        Put(runs, "lab1/other/" + Ts + "/mine.txt", "mine");
        var before = Snapshot(runs);
        var r = ProgressArchive.Import(zip, runs);
        var nb = Path.Combine(runs, "lab1", "notebook.json");
        var stage = Path.Combine(runs, stageName);
        Put(stage, "old/lab1/notebook.json", File.ReadAllText(nb));
        File.Delete(nb);
        File.WriteAllText(Path.Combine(stage, "import.json"),
            JsonSerializer.Serialize(new { backup = Path.GetRelativePath(runs, r.Backup!).Replace('\\', '/') }));
        return (before, r.Backup!);
    }

    [Fact]
    public void A_recovery_cut_off_itself_is_done_again_and_what_it_had_moved_is_kept()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "lab1/new/" + Ts + "/added.txt", "from the file"); });
        using var b = new TempRuns();
        try
        {
            var (before, _) = CutOff(b.Dir, zip, ".import-zzzz0001");
            // The recovery's own stage, cut off after it moved the file's run aside: no mark of its own.
            var own = Path.Combine(b.Dir, ".import-aaaa0001");
            Put(own, "old/lab1/new/" + Ts + "/added.txt", "from the file");
            File.Delete(Path.Combine(b.Dir, "lab1", "new", Ts, "added.txt"));

            var said = ProgressArchive.Recover(b.Dir);
            Assert.False(said!.Value.Failed, said.Value.Text);
            Assert.Equal(before, Snapshot(b.Dir));
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
            Assert.Single(Directory.GetDirectories(Path.Combine(b.Dir, "backups"), "stopped-import-*"));   // kept, not deleted
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovery_that_fails_is_tried_once_and_never_undoes_work_done_since()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00001");
            File.Delete(backup);                                     // gone: deleted by hand, or lost to a power cut
            var said = ProgressArchive.Recover(b.Dir);
            Assert.True(said!.Value.Failed);
            Assert.Contains("its backup is missing", said.Value.Text);
            Assert.DoesNotContain("puts it back", said.Value.Text);  // no backup to point to
            Assert.Matches(@"runs/backups/stopped-import-[0-9-]+/old", said.Value.Text);
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));

            // Work goes on; the next start leaves it alone.
            Lab(b.Dir, "lab1", "my work since");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal("my work since", Notebook.Load("lab1").Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_stage_another_window_holds_is_left_alone_and_a_second_import_waits()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            CutOff(b.Dir, zip, ".import-live0001");
            var live = Path.Combine(b.Dir, ".import-live0001");
            var state = Snapshot(b.Dir);
            using (new FileStream(Path.Combine(live, "lock"), FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            {
                Assert.Null(ProgressArchive.Recover(b.Dir));
                Assert.True(Directory.Exists(live));
                Assert.Contains("Another Tokenpath window", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir)).Message);
                Assert.Equal(state, Snapshot(b.Dir));
            }
            Assert.False(ProgressArchive.Recover(b.Dir)!.Value.Failed);   // let go: it was cut off, and is put back
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_import_that_stops_and_can_t_move_its_stage_is_never_applied_later()
    {
        // Windows: a file another program holds can't be moved, nor can the folder holding it.
        if (!OperatingSystem.IsWindows()) Assert.Skip("Linux moves a file that is open, and a folder holding one");
        var zip = ExportOf(d => { Lab(d, "lab1", "file 1"); Lab(d, "lab2", "file 2"); });
        using var b = new TempRuns();
        FileStream? grabbed = null;
        try
        {
            Lab(b.Dir, "lab1", "here 1");
            Lab(b.Dir, "lab2", "here 2");
            Lab(b.Dir, "lab9", "here 9");
            // A sync tool opens Lab 1's notebook the moment it is set aside; an editor holds Lab 2's, which stops the import.
            ProgressArchive.AfterMoveAside = away =>
            {
                if (grabbed == null && away.EndsWith(Path.Combine("lab1", "notebook.json"), StringComparison.Ordinal))
                    grabbed = new FileStream(away, FileMode.Open, FileAccess.Read, FileShare.None);
            };
            ProgressArchive.ArchiveException e;
            using (new FileStream(Path.Combine(b.Dir, "lab2", "notebook.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            ProgressArchive.AfterMoveAside = null;
            Assert.True(e.Changed);
            Assert.Contains("not everything could be put back", e.Message);
            var stage = Assert.Single(Directory.GetDirectories(b.Dir, ".import-*"));         // it couldn't move either
            Assert.False(File.Exists(Path.Combine(stage, "import.json")));                     // but its mark is retired
            Assert.True(File.Exists(Path.Combine(stage, "import.stopped.json")));
            grabbed!.Dispose();

            // Work goes on; the next start keeps the stage and applies nothing over that work.
            Lab(b.Dir, "lab9", "my work since");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal("my work since", Notebook.Load("lab9").Predictions["ttft"]);
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
            var kept = Assert.Single(Directory.GetDirectories(Path.Combine(b.Dir, "backups"), "stopped-import-*"));
            Assert.Contains("here 1", File.ReadAllText(Path.Combine(kept, "old", "lab1", "notebook.json")));
        }
        finally
        {
            ProgressArchive.AfterMoveAside = null;
            grabbed?.Dispose();
            File.Delete(zip);
        }
    }

    [Fact]
    public void Each_backup_in_an_undo_and_redo_chain_says_what_restoring_it_does()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            string Ttft() => Notebook.Load("lab1").Predictions["ttft"];
            var t = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);
            var import = ProgressArchive.Import(zip, b.Dir, nowUtc: t);
            Assert.Equal("import", ProgressArchive.Inspect(import.Backup!, b.Dir).Undo!.Before);       // undoes the import
            var undo = ProgressArchive.Import(import.Backup!, b.Dir, nowUtc: t.AddMinutes(1));
            Assert.Equal("here", Ttft());
            Assert.Equal("restore", ProgressArchive.Inspect(undo.Backup!, b.Dir).Undo!.Before);       // redoes it
            var redo = ProgressArchive.Import(undo.Backup!, b.Dir, nowUtc: t.AddMinutes(2));
            Assert.Equal("from the file", Ttft());
            Assert.StartsWith("before-redo-", Path.GetFileName(redo.Backup));
            Assert.Equal("import", ProgressArchive.Inspect(redo.Backup!, b.Dir).Undo!.Before);        // undoes it again
            ProgressArchive.Import(redo.Backup!, b.Dir, nowUtc: t.AddMinutes(3));
            Assert.Equal("here", Ttft());
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_file_whose_list_of_files_is_damaged_says_so()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        try
        {
            // The end record claims more files than the list holds.
            var bytes = File.ReadAllBytes(zip);
            int end = bytes.Length - 22;
            while (end >= 0 && !(bytes[end] == 0x50 && bytes[end + 1] == 0x4B && bytes[end + 2] == 5 && bytes[end + 3] == 6)) end--;
            Assert.True(end >= 0);
            ushort n = BitConverter.ToUInt16(bytes, end + 10);
            BitConverter.GetBytes((ushort)(n + 5)).CopyTo(bytes, end + 8);
            BitConverter.GetBytes((ushort)(n + 5)).CopyTo(bytes, end + 10);
            File.WriteAllBytes(zip, bytes);
            using var b = new TempRuns();
            Assert.Contains("damaged", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(zip, b.Dir)).Message);
            Assert.Contains("damaged", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir)).Message);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_mark_that_can_t_be_read_points_to_the_newest_backup()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00001");
            File.WriteAllText(Path.Combine(b.Dir, ".import-cut00001", "import.json"), "");   // a power cut before it reached the disk
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.Contains("its mark can't be read", said.Text);
            Assert.Contains($"The newest backup, runs/backups/{Path.GetFileName(backup)}, was most likely made just before it", said.Text);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_notebook_damaged_on_this_machine_doesn_t_stop_its_backup_from_putting_it_back()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Lab(d, "lab2", "from the file"); });
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            Put(b.Dir, "lab2/notebook.json", "{\"predictions\": {\"ttft\": \"cut off");   // a power cut mid-save
            var before = Snapshot(b.Dir);
            var r = ProgressArchive.Import(zip, b.Dir);
            var undo = ProgressArchive.Inspect(r.Backup!, b.Dir);
            Assert.Contains("lab2", undo.Labs);
            Assert.False(undo.Notebooks.ContainsKey("lab2"));                    // not read for the preview
            ProgressArchive.Import(r.Backup!, b.Dir);
            Assert.Equal(before, Snapshot(b.Dir));                               // byte for byte, the damaged one too
            // A progress file from elsewhere must still be readable.
            var bad = RawExportOf(d => Put(d, "lab2/notebook.json", "{ not json"));
            try { Assert.Contains("can't be read", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(bad, b.Dir)).Message); }
            finally { File.Delete(bad); }
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovery_cut_off_with_a_damaged_notebook_still_puts_it_back()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Lab(d, "lab2", "from the file"); });
        using var b = new TempRuns();
        try
        {
            Put(b.Dir, "lab2/notebook.json", "{\"predictions\":");
            var (before, _) = CutOff(b.Dir, zip, ".import-cut00002");
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.False(said.Failed, said.Text);
            Assert.Equal(before, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Restoring_what_a_recovery_replaced_is_a_redo_and_its_backup_undoes_it_again()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "lab1/new/" + Ts + "/added.txt", "from the file"); });
        using var b = new TempRuns();
        try
        {
            var (before, _) = CutOff(b.Dir, zip, ".import-cut00003");
            var cutState = Snapshot(b.Dir);
            Assert.False(ProgressArchive.Recover(b.Dir)!.Value.Failed);
            var recovery = Assert.Single(Directory.GetFiles(Path.Combine(b.Dir, "backups"), "before-recovery-*"));
            var redo = ProgressArchive.Import(recovery, b.Dir);                   // back to where the import was cut off
            Assert.Equal("recovery", redo.Undid);
            Assert.Equal(cutState, Snapshot(b.Dir));
            Assert.StartsWith("before-redo-", Path.GetFileName(redo.Backup));
            Assert.Equal("import", ProgressArchive.Inspect(redo.Backup!, b.Dir).Undo!.Before);
            ProgressArchive.Import(redo.Backup!, b.Dir);
            Assert.Equal(before, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_import_waits_while_another_window_is_open_on_the_folder_but_not_for_one_that_crashed()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            // Another process's window: a lock file it holds. This process's own windows never count.
            using (ProgressArchive.HoldInstance(b.Dir))
            {
                var other = Path.Combine(b.Dir, ".app-1-abcdef.lock");
                using (new FileStream(other, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                    Assert.Contains("Another Tokenpath window is open", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir)).Message);
                Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]);
                // Closed without removing its lock (it crashed): the import goes ahead and clears it.
                ProgressArchive.Import(zip, b.Dir);
                Assert.False(File.Exists(other));
                Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);
            }
            Assert.Empty(Directory.GetFiles(b.Dir, ".app-*.lock"));
            // The lock never travels in an export.
            using (ProgressArchive.HoldInstance(b.Dir))
            {
                var out1 = TempFile("again.zip");
                try
                {
                    ProgressArchive.Export(b.Dir, out1, secrets: []);
                    using var z = System.IO.Compression.ZipFile.OpenRead(out1);
                    Assert.DoesNotContain(z.Entries, e => e.FullName.Contains(".lock", StringComparison.Ordinal));
                }
                finally { File.Delete(out1); }
            }
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_manifest_that_gives_a_key_twice_can_t_be_read()
    {
        var zip = TempFile("twice.zip");
        try
        {
            using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            using (var w = new StreamWriter(z.CreateEntry(ProgressArchive.ManifestName).Open()))
                w.Write("{\"format\": 1, \"format\": 1}");
            using var b = new TempRuns();
            Assert.Contains("can't be read", Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(zip, b.Dir)).Message);
        }
        finally { File.Delete(zip); }
    }

    [Theory]
    [InlineData("lab1/NOTEBO~1.JSO", "holds a file it shouldn't")]       // a Windows short name: another name for notebook.json
    [InlineData("lab1/FLOOR~1/x.json", "holds a file it shouldn't")]
    [InlineData("lab1/Notebook.json", "spelled differently from notebook.json")]
    public void Another_name_for_a_file_here_is_refused_before_the_preview(string entry, string said)
    {
        var zip = TempFile("alias.zip");
        try
        {
            using (var z = System.IO.Compression.ZipFile.Open(zip, System.IO.Compression.ZipArchiveMode.Create))
            {
                using (var w = new StreamWriter(z.CreateEntry(ProgressArchive.ManifestName).Open())) w.Write("{\"format\": 1}");
                using (var w = new StreamWriter(z.CreateEntry(entry).Open())) w.Write("{\"predictions\": {\"ttft\": \"from the file\"}}");
            }
            using var b = new TempRuns();
            Assert.Contains(said, Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Inspect(zip, b.Dir)).Message);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_file_spelled_otherwise_than_the_one_here_is_refused_on_Windows()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Linux file names are case-sensitive: two spellings are two files");
        var zip = ExportOf(d => Put(d, "lab1/floor/" + Ts + "/Profile_Export_Aiperf.json", "{\"from\": \"the file\"}"));
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab1", "here");
            var before = Snapshot(b.Dir);
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            Assert.Contains("another spelling of profile_export_aiperf.json here", e.Message);
            Assert.False(e.Changed);
            Assert.Equal(before, Snapshot(b.Dir));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_stage_another_start_is_recovering_is_left_to_it()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (before, _) = CutOff(b.Dir, zip, ".import-cut00005");
            var stage = Path.Combine(b.Dir, ".import-cut00005");
            // The other start holds the stage while it recovers it: from before this one looked, or from just after.
            using (new FileStream(Path.Combine(stage, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None))
                Assert.Null(ProgressArchive.Recover(b.Dir));
            FileStream? other = null;
            ProgressArchive.AfterRecoverListed = () => other = new FileStream(Path.Combine(stage, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            try { Assert.Null(ProgressArchive.Recover(b.Dir)); }
            finally { ProgressArchive.AfterRecoverListed = null; other?.Dispose(); }
            Assert.True(File.Exists(Path.Combine(stage, "import.json")));
            Assert.False(ProgressArchive.Recover(b.Dir)!.Value.Failed);
            Assert.Equal(before, Snapshot(b.Dir));
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Recovering_a_cut_off_undo_labels_its_backups_by_what_was_cut_off()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            string? Ttft() => File.Exists(Path.Combine(b.Dir, "lab1", "notebook.json")) ? Notebook.Load("lab1").Predictions["ttft"] : null;
            Lab(b.Dir, "lab1", "here");
            var t = new DateTime(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);
            var import = ProgressArchive.Import(zip, b.Dir, nowUtc: t);
            var undo = ProgressArchive.Import(import.Backup!, b.Dir, nowUtc: t.AddMinutes(1));     // before-undo: redoes the import
            // Say that undo was cut off half-way: its mark names its backup, and Lab 1's notebook was set aside.
            var stage = Path.Combine(b.Dir, ".import-cut00006");
            Put(stage, "old/lab1/notebook.json", File.ReadAllText(Path.Combine(b.Dir, "lab1", "notebook.json")));
            File.Delete(Path.Combine(b.Dir, "lab1", "notebook.json"));
            File.WriteAllText(Path.Combine(stage, "import.json"), JsonSerializer.Serialize(new { backup = Path.GetRelativePath(b.Dir, undo.Backup!).Replace('\\', '/') }));
            Assert.False(ProgressArchive.Recover(b.Dir, t.AddMinutes(2))!.Value.Failed);
            Assert.Equal("from the file", Ttft());                                                  // as before the undo
            var recovery = Assert.Single(Directory.GetFiles(Path.Combine(b.Dir, "backups"), "before-recovery-*"));
            Assert.Equal("restore", ProgressArchive.Inspect(recovery, b.Dir).Undo!.Cut);
            var again = ProgressArchive.Import(recovery, b.Dir, nowUtc: t.AddMinutes(3));          // back to the half-done undo
            Assert.Null(Ttft());
            // Its backup puts the import back, and says so: a redo, not an undo.
            Assert.Equal("restore", ProgressArchive.Inspect(again.Backup!, b.Dir).Undo!.Before);
            ProgressArchive.Import(again.Backup!, b.Dir, nowUtc: t.AddMinutes(4));
            Assert.Equal("from the file", Ttft());
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_backup_s_notebook_is_read_as_the_lab_reads_it()
    {
        var zip = ExportOf(d => Lab(d, "lab2", "from the file"));
        using var b = new TempRuns();
        try
        {
            // Saved by another editor in UTF-16: the lab loads it, so the preview reads it too, and sees what it holds.
            Directory.CreateDirectory(Path.Combine(b.Dir, "lab2"));
            File.WriteAllText(Path.Combine(b.Dir, "lab2", "notebook.json"), "{\"Predictions\": {\"ttft\": \"here\"}}", System.Text.Encoding.Unicode);
            Assert.Equal("here", Notebook.Load("lab2").Predictions["ttft"]);
            var r = ProgressArchive.Import(zip, b.Dir);
            Assert.Equal("here", ProgressArchive.Inspect(r.Backup!, b.Dir).Notebooks["lab2"].Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_export_names_a_file_the_other_machine_would_refuse()
    {
        using var a = new TempRuns();
        var zip = TempFile("names.zip");
        try
        {
            Lab(a.Dir, "lab1", "here");
            Put(a.Dir, "lab1/notes~1.txt", "mine");
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Export(a.Dir, zip, secrets: []));
            Assert.Contains("runs/lab1/notes~1.txt", e.Message);
            Assert.False(File.Exists(zip));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_folder_spelled_otherwise_than_the_one_here_is_refused_on_Windows()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Linux folder names are case-sensitive: two spellings are two folders");
        var zip = ExportOf(d => Put(d, "observe/Sessions/s1.jsonl", "from the file"));
        using var b = new TempRuns();
        try
        {
            Put(b.Dir, "observe/sessions/s1.jsonl", "mine");
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Import(zip, b.Dir));
            Assert.Contains("whose folder Sessions is another spelling of sessions here", e.Message);
            Assert.Equal("mine", File.ReadAllText(Path.Combine(b.Dir, "observe", "sessions", "s1.jsonl")));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovered_stage_whose_mark_won_t_go_is_never_applied_again()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            CutOff(b.Dir, zip, ".import-cut00007");
            var mark = Path.Combine(b.Dir, ".import-cut00007", "import.json");
            File.SetAttributes(mark, FileAttributes.ReadOnly);
            Assert.False(ProgressArchive.Recover(b.Dir)!.Value.Failed);
            Lab(b.Dir, "lab1", "my work since");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal("my work since", Notebook.Load("lab1").Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_failed_recovery_offers_only_a_backup_that_can_be_read_and_a_folder_that_holds_files()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00008");
            File.WriteAllText(backup, "not a zip");                      // the backup itself is damaged
            Directory.Delete(Path.Combine(b.Dir, ".import-cut00008", "old"), recursive: true);   // nothing set aside
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.Contains($"(its backup can't be read as a zip). That backup is runs/backups/{Path.GetFileName(backup)}.", said.Text);
            Assert.DoesNotContain("backup it can't", said.Text);
            Assert.DoesNotContain("puts it back", said.Text);
            Assert.DoesNotContain("/old", said.Text);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_failed_recovery_never_offers_an_earlier_import_s_backup_as_this_one_s()
    {
        var zip2 = ExportOf(d => Lab(d, "lab2", "from the first file"));
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab2", "here");
            var earlier = ProgressArchive.Import(zip2, b.Dir).Backup!;
            File.SetLastWriteTimeUtc(earlier, DateTime.UtcNow.AddMinutes(-5));
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00009");
            File.WriteAllText(backup, "not a zip");
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.DoesNotContain(Path.GetFileName(earlier), said.Text);
            Assert.DoesNotContain("isn't a progress file", said.Text);
        }
        finally { File.Delete(zip); File.Delete(zip2); }
    }

    [Theory]
    [InlineData("[]")]
    [InlineData("\"x\"")]
    [InlineData("{ \"backup\": 7 }")]
    public void A_mark_of_any_shape_fails_its_recovery_and_offers_the_newest_backup_that_reads(string markText)
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00010");
            File.WriteAllText(Path.Combine(b.Dir, ".import-cut00010", "import.json"), markText);
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.Contains("its mark can't be read", said.Text);
            Assert.Contains($"The newest backup, runs/backups/{Path.GetFileName(backup)}", said.Text);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovered_stage_whose_mark_another_program_holds_is_never_applied_again()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            CutOff(b.Dir, zip, ".import-cut00011");
            var stage = Path.Combine(b.Dir, ".import-cut00011");
            using (new FileStream(Path.Combine(stage, "import.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                Assert.False(ProgressArchive.Recover(b.Dir)!.Value.Failed);
            Lab(b.Dir, "lab1", "my work since");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal("my work since", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.False(Directory.Exists(stage));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovery_that_hits_a_damaged_file_in_its_backup_doesn_t_offer_that_backup()
    {
        var zip = ExportOf(d => { Lab(d, "lab1", "from the file"); Put(d, "calculator/state.json", "{\"from\": \"the file\"}"); });
        using var b = new TempRuns();
        try
        {
            Put(b.Dir, "calculator/state.json", "{\"mine\": true}");
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00012");
            Put(Path.Combine(b.Dir, ".import-cut00012"), "old/calculator/state.json", "{\"mine\": true}");
            File.Delete(Path.Combine(b.Dir, "calculator", "state.json"));
            // Damage the calculator file's header inside the backup: its list of files still reads.
            var bytes = File.ReadAllBytes(backup);
            var name = System.Text.Encoding.UTF8.GetBytes("calculator/state.json");
            int at = -1;
            for (int i = 0; i + 30 + name.Length <= bytes.Length && at < 0; i++)
                if (bytes[i] == 0x50 && bytes[i + 1] == 0x4b && bytes[i + 2] == 3 && bytes[i + 3] == 4 && bytes.AsSpan(i + 30, name.Length).SequenceEqual(name)) at = i;
            Assert.True(at >= 0);
            bytes[at + 2] = 9;
            File.WriteAllBytes(backup, bytes);
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.Contains("its backup is damaged: calculator/state.json can't be unpacked", said.Text);
            Assert.DoesNotContain("can't be read", said.Text);
            Assert.DoesNotContain("puts it back", said.Text);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void An_export_names_a_lab_notebook_the_other_machine_couldn_t_read_and_masks_any_key_in_a_name()
    {
        using var a = new TempRuns();
        var zip = TempFile("nb.zip");
        try
        {
            Lab(a.Dir, "lab1", "here");
            Put(a.Dir, "lab3/notebook.json", "");
            var e = Assert.Throws<ProgressArchive.ArchiveException>(() => ProgressArchive.Export(a.Dir, zip, secrets: []));
            Assert.Contains("runs/lab3/notebook.json can't be read", e.Message);
            Assert.False(File.Exists(zip));
        }
        finally { File.Delete(zip); }
        var key = "hf_" + new string('k', 34);
        var why = ProgressArchive.WontTravel([new ProgressArchive.Item($"lab1/{key}.", "x", 1)]);
        Assert.NotNull(why);
        Assert.DoesNotContain(new string('k', 6), why);
    }

    [Fact]
    public void With_the_mark_unreadable_and_the_newest_backup_damaged_no_earlier_backup_is_offered()
    {
        var zip2 = ExportOf(d => Lab(d, "lab2", "from the first file"));
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            Lab(b.Dir, "lab2", "here");
            var earlier = ProgressArchive.Import(zip2, b.Dir).Backup!;
            File.SetLastWriteTimeUtc(earlier, DateTime.UtcNow.AddMinutes(-5));
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00013");
            File.WriteAllText(backup, "not a zip");
            File.WriteAllText(Path.Combine(b.Dir, ".import-cut00013", "import.json"), "[]");
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.DoesNotContain(Path.GetFileName(earlier), said.Text);
            Assert.DoesNotContain("puts it back", said.Text);
        }
        finally { File.Delete(zip); File.Delete(zip2); }
    }

    [Fact]
    public void A_mark_naming_an_impossible_backup_path_fails_its_recovery_cleanly()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            CutOff(b.Dir, zip, ".import-cut00014");
            File.WriteAllText(Path.Combine(b.Dir, ".import-cut00014", "import.json"), "{ \"backup\": \"backups/a\\u0000b.zip\" }");
            var said = ProgressArchive.Recover(b.Dir)!.Value;
            Assert.True(said.Failed);
            Assert.Contains("runs/backups/", said.Text);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_stage_that_can_t_be_set_aside_after_its_recovery_failed_is_named_where_it_is_and_never_applied()
    {
        if (!OperatingSystem.IsWindows()) Assert.Skip("Linux moves a folder with a file open in it");
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            var (_, backup) = CutOff(b.Dir, zip, ".import-cut00016");
            File.Delete(backup);                                                     // the recovery fails
            var stage = Path.Combine(b.Dir, ".import-cut00016");
            (string Text, bool Failed) said;
            using (new FileStream(Path.Combine(stage, "old", "lab1", "notebook.json"), FileMode.Open, FileAccess.Read, FileShare.Read))
                said = ProgressArchive.Recover(b.Dir)!.Value;                        // and so does setting it aside
            Assert.True(said.Failed);
            Assert.Contains("What the import had moved aside is in runs/.import-cut00016/old.", said.Text);
            Assert.False(File.Exists(Path.Combine(stage, "import.json")));            // retired before the move
            Lab(b.Dir, "lab1", "my work since");
            ProgressArchive.Recover(b.Dir);                                           // sets it aside now, applies nothing
            Assert.Equal("my work since", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.False(Directory.Exists(stage));
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void A_recovery_that_fails_in_any_way_is_retired_and_never_applied_again()
    {
        var zip = ExportOf(d => Lab(d, "lab1", "from the file"));
        using var b = new TempRuns();
        try
        {
            CutOff(b.Dir, zip, ".import-cut00015");
            ProgressArchive.BeforeRecoverApply = () => throw new InvalidOperationException("something no input here throws");
            (string Text, bool Failed) said;
            try { said = ProgressArchive.Recover(b.Dir)!.Value; }
            finally { ProgressArchive.BeforeRecoverApply = null; }
            Assert.True(said.Failed);
            Assert.Contains("something no input here throws", said.Text);
            Assert.Empty(Directory.GetDirectories(b.Dir, ".import-*"));
            Assert.Single(Directory.GetDirectories(Path.Combine(b.Dir, "backups"), "stopped-import-*"));
            Lab(b.Dir, "lab1", "my work since");
            Assert.Null(ProgressArchive.Recover(b.Dir));
            Assert.Equal("my work since", Notebook.Load("lab1").Predictions["ttft"]);
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void The_export_s_name_checks_mask_before_they_cut_and_follow_the_import_s_rules()
    {
        var key = "hf_" + new string('k', 34);
        var why = ProgressArchive.WontTravel([new ProgressArchive.Item("lab1/" + new string('a', 50) + key + ".", "x", 1)]);
        Assert.NotNull(why);
        Assert.DoesNotContain(new string('k', 6), why);
        // The import checks notebook.json's spelling in lab folders only.
        Assert.Null(ProgressArchive.WontTravel([new ProgressArchive.Item("calculator/Notebook.json", "x", 1), new ProgressArchive.Item("observe/Notebook.json", "x", 1)]));
        // A notebook too large to import: said so, not "can't be read".
        var big = ProgressArchive.WontTravel([new ProgressArchive.Item("lab1/notebook.json", "x", 17L << 20)]);
        Assert.Contains("larger than a notebook can be (16 MB)", big);
        // A damaged one: the advice that works (opening the lab writes nothing until a change).
        using var a = new TempRuns();
        Put(a.Dir, "lab2/notebook.json", "{ cut off");
        var broken = ProgressArchive.WontTravel(ProgressArchive.Collect(a.Dir));
        Assert.Contains("change anything in it", broken);
        Assert.DoesNotContain("save it again", broken);
    }

    [Fact]
    public void A_message_never_shows_a_key_whole()
    {
        var nv = "nvapi-" + new string('n', 40);
        var hf = "hf_" + new string('k', 34);
        var e = new ProgressArchive.ArchiveException($"runs/lab1/{nv}.txt couldn't be moved (C:\\x\\{hf}.log)");
        Assert.DoesNotContain(new string('n', 40), e.Message);
        Assert.DoesNotContain(new string('k', 6), e.Message);
        Assert.Contains("nvapi-….txt", e.Message);
        Assert.Contains("hf_….log", e.Message);
    }

    [Fact]
    public void Run_folders_named_from_the_repo_root_are_named_for_this_machine_s_root()
    {
        var zip = TempFile("export.zip");
        var root = Paths.Root;
        try
        {
            using (var a = new TempRuns())
            {
                Paths.SetRoot(Path.GetDirectoryName(a.Dir)!);    // the runs folder inside the "repo": names are relative
                Lab(a.Dir, "lab1", "300");
                var stored = Notebook.Load("lab1").Runs.Single().RunDir;
                Assert.False(Path.IsPathRooted(stored), stored);
                ProgressArchive.Export(a.Dir, zip, secrets: []);
            }
            using var b = new TempRuns();
            Paths.SetRoot(Path.GetDirectoryName(b.Dir)!);
            ProgressArchive.Import(zip, b.Dir);
            var nb = Notebook.Load("lab1");
            var run = nb.Runs.Single().RunDir;
            Assert.Equal($"{Path.GetFileName(b.Dir)}/lab1/floor/{Ts}", run);
            Assert.True(File.Exists(Path.Combine(Paths.ResolveRunDir(run), "profile_export_aiperf.json")));
        }
        finally
        {
            Paths.SetRoot(root);
            File.Delete(zip);
        }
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
            Lab(a.Dir, "lab2", "from the file");      // a lab not started on this machine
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
            Assert.Contains(lines, t => t.StartsWith("• Lab 1: ", StringComparison.Ordinal) && t.Contains("steps done in the file") && t.Contains("takes the file's notebook"));
            Assert.Contains("• 1 Observe recording: added.", lines);
            Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]); // nothing changed yet

            var go = start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(x => x.Content as string == "Import");
            go.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Imported 2 labs, ", StringComparison.Ordinal)), 5000), "no 'Imported' note");
            Assert.Equal("from the file", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.Single(Directory.GetFiles(Path.Combine(b.Dir, "backups"), "before-import-*.zip"));
            Assert.Contains("Export progress…", start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Select(x => x.Content as string));

            // Undo… shows what the backup puts back and removes, then Restore puts it back.
            Click(start, "Undo…");
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Restore the backup before-import-", StringComparison.Ordinal)), 5000), "no restore card");
            Assert.Contains(Texts(start), t => t.StartsWith("• Lab 1: ", StringComparison.Ordinal) && t.Contains("as it was before that import"));
            Assert.Contains(Texts(start), t => t.Contains("that import added: removed"));
            Assert.Contains(Texts(start), t => t.StartsWith("• Lab 2: ", StringComparison.Ordinal) && t.EndsWith("its notebook, which that import added, is removed.", StringComparison.Ordinal));
            Click(start, "Restore");
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Restored ", StringComparison.Ordinal)), 5000), "no 'Restored' note");
            Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]);
            Assert.False(File.Exists(Path.Combine(b.Dir, "observe", "sessions", "s1.json")), "the recording the import added is gone");

            // Undo… now opens the backup the restore made: it redoes the import, and says so.
            Click(start, "Undo…");
            Assert.True(PumpUntil(() => Texts(start).Any(t => t.StartsWith("Redo the import (the backup before-undo-", StringComparison.Ordinal)), 5000), "no redo card");
            Assert.Contains(Texts(start), t => t.StartsWith("• Lab 1: ", StringComparison.Ordinal) && t.Contains("as it was after that import"));
            Assert.DoesNotContain(Texts(start), t => t.Contains("before that import"));
            Assert.Contains("Redo", start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Select(x => x.Content as string));
            // Cancel keeps Undo… on offer.
            Click(start, "Cancel");
            Pump(200);
            Assert.Contains("Undo…", start.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Select(x => x.Content as string));

            // A file that isn't a progress file says so where the card was, and changes nothing.
            var bad = TempFile("bad.zip");
            File.WriteAllText(bad, "hello");
            try
            {
                _ = start.PreviewImport(bad, "bad.zip");
                Assert.True(PumpUntil(() => Texts(start).Any(t => t.Contains("can't be read as a zip")), 5000), "no error note");
                Assert.Equal("here", Notebook.Load("lab1").Predictions["ttft"]);   // as the restore left it
            }
            finally { File.Delete(bad); }
            w.Close();
        }
        finally { File.Delete(zip); }
    }

    static void Click(Avalonia.Visual root, string label)
    {
        var b = root.GetVisualDescendants().OfType<Avalonia.Controls.Button>().Single(x => x.Content as string == label);
        b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Avalonia.Controls.Button.ClickEvent));
    }

    [AvaloniaFact]
    public void While_an_import_runs_no_other_page_opens()
    {
        using var b = new TempRuns();
        var w = new MainWindow(new CliOptions { SnapshotPath = "unused.png", Lab = "start", Width = 1400, Height = 900 }) { Width = 1400, Height = 900 };
        w.Show();
        Pump(400);
        var start = w.GetVisualDescendants().OfType<StartView>().Single();
        var app = (AppState)typeof(StartView).GetField("_app", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(start)!;
        app.Importing = true;
        app.Navigate!.Invoke("lab1", null);
        Pump(200);
        Assert.Empty(w.GetVisualDescendants().OfType<LabView>());
        Assert.False(w.GetVisualDescendants().OfType<Avalonia.Controls.ListBox>().Single(l => l.Name == "TourNav").IsEnabled);
        app.Importing = false;
        app.Navigate!.Invoke("lab1", null);
        Pump(400);
        Assert.Single(w.GetVisualDescendants().OfType<LabView>());
        w.Close();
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
