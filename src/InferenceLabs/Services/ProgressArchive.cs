using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// Your progress in one file, to carry on on another machine. It holds everything the app keeps under runs/: each
/// lab's notebook (predictions, gaps, answers, stations) and its runs, the Calculator's last workload and recall, and
/// Observe's recordings. Three things stay behind because they describe this machine rather than your progress:
/// Setup's results (setup.json), the card picked by hand (gpu.json), and the logs. Backups stay behind too.
/// </summary>
public static class ProgressArchive
{
    /// <summary>The file at the archive's root that says what it is.</summary>
    public const string ManifestName = "tokenpath-progress.json";
    /// <summary>Raised only when an older app could no longer read the archive.</summary>
    public const int Format = 1;
    /// <summary>Where an import keeps what it replaced, under runs/.</summary>
    public const string BackupFolder = "backups";

    // An import refuses anything bigger: a progress file is megabytes, not gigabytes.
    const long MaxBytes = 4L << 30;
    const int MaxEntries = 200_000;

    static readonly Regex TopFolder = new(@"^(lab\d{1,3}|calculator|observe)$", RegexOptions.CultureInvariant);

    /// <summary>The key shapes an export refuses to carry. A key is never written into a file that leaves the machine.</summary>
    static readonly (Regex Shape, string What)[] KeyShapes =
    {
        (new Regex(@"nvapi-[A-Za-z0-9_\-]{20,}", RegexOptions.CultureInvariant), "an NVIDIA API key (nvapi-…)"),
        (new Regex(@"\bhf_[A-Za-z0-9]{30,}", RegexOptions.CultureInvariant), "a Hugging Face token (hf_…)"),
    };

    /// <summary>The environment variables whose values an export also looks for.</summary>
    public static readonly string[] KeyVariables =
        { "NVIDIA_API_KEY", "NGC_API_KEY", "HF_TOKEN", "HUGGING_FACE_INFERENCE_LABS_READ", "HUGGING_FACE_HUB_TOKEN" };

    public sealed class ArchiveException(string message) : Exception(message);

    /// <summary>One file to export: its path inside the archive (with /) and on disk.</summary>
    public sealed record Item(string Name, string FullPath, long Bytes);

    /// <summary>What an archive holds, read before importing it.</summary>
    /// <param name="Notebooks">Each lab's notebook in the file, by lab id.</param>
    public sealed record Preview(DateTime? Created, string? App, IReadOnlyDictionary<string, Notebook> Notebooks,
        IReadOnlyList<string> Labs, bool Calculator, int Recordings, int Files, long Bytes);

    public sealed record Imported(IReadOnlyList<string> Labs, int Files, string? Backup);

    // ------------------------------------------------------------------ export

    /// <summary>The files an export takes from <paramref name="runs"/>, in a stable order.</summary>
    public static List<Item> Collect(string runs)
    {
        var items = new List<Item>();
        if (!Directory.Exists(runs)) return items;
        foreach (var top in Directory.EnumerateDirectories(runs).OrderBy(d => d, StringComparer.Ordinal))
        {
            if (!TopFolder.IsMatch(Path.GetFileName(top))) continue;
            // A link inside could point anywhere on the machine: only real files and folders travel.
            var walk = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint, IgnoreInaccessible = true };
            foreach (var f in Directory.EnumerateFiles(top, "*", walk).OrderBy(f => f, StringComparer.Ordinal))
            {
                var name = Path.GetRelativePath(runs, f).Replace('\\', '/');
                // Half-written and set-aside copies are the app's own working files.
                if (name.EndsWith(".tmp", StringComparison.Ordinal) || name.EndsWith(".broken", StringComparison.Ordinal)) continue;
                items.Add(new Item(name, f, new FileInfo(f).Length));
            }
        }
        return items;
    }

    /// <summary>The values of the keys set in this process's environment, long enough to be keys.</summary>
    public static IEnumerable<string> EnvironmentKeys() =>
        KeyVariables.Select(Environment.GetEnvironmentVariable).OfType<string>().Select(v => v.Trim()).Where(v => v.Length >= 12).Distinct();

    /// <summary>
    /// The first file that holds something shaped like a key, or one of <paramref name="secrets"/> (by default the keys
    /// in the environment), with what it looks like; null when none does. Only the file's name is ever reported.
    /// </summary>
    public static (string File, string What)? FindKey(IEnumerable<Item> items, IEnumerable<string>? secrets = null)
    {
        var values = (secrets ?? EnvironmentKeys()).Where(s => s.Length > 0).ToList();
        int overlap = Math.Max(200, values.Count == 0 ? 0 : values.Max(v => v.Length));
        foreach (var item in items)
        {
            // Read in chunks that overlap, so a key across a chunk's edge is still found and a large file isn't read at once.
            using var reader = new StreamReader(item.FullPath, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var buf = new char[1 << 20];
            string carry = "";
            int n;
            while ((n = reader.Read(buf, 0, buf.Length)) > 0)
            {
                var text = carry + new string(buf, 0, n);
                foreach (var (shape, what) in KeyShapes)
                    if (shape.IsMatch(text)) return (item.Name, what);
                foreach (var v in values)
                    if (text.Contains(v, StringComparison.Ordinal)) return (item.Name, "a key set in your environment");
                carry = text.Length > overlap ? text[^overlap..] : text;
            }
        }
        return null;
    }

    /// <summary>Writes <paramref name="items"/> and the manifest as a zip into <paramref name="output"/>.</summary>
    public static void Write(IReadOnlyList<Item> items, Stream output, DateTime? createdUtc = null)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        var labs = items.Select(i => i.Name.Split('/')[0]).Where(t => t.StartsWith("lab", StringComparison.Ordinal)).Distinct().ToList();
        var manifest = new JsonObject
        {
            ["format"] = Format,
            ["app"] = AppVersion,
            ["created"] = (createdUtc ?? DateTime.UtcNow).ToString("O"),
            ["labs"] = new JsonArray(labs.Select(l => (JsonNode)l).ToArray()),
            ["files"] = items.Count,
        };
        using (var s = zip.CreateEntry(ManifestName, CompressionLevel.Optimal).Open())
            JsonSerializer.Serialize(s, manifest, new JsonSerializerOptions { WriteIndented = true });
        foreach (var item in items)
        {
            var entry = zip.CreateEntry(item.Name, CompressionLevel.Optimal);
            entry.LastWriteTime = File.GetLastWriteTime(item.FullPath);
            using var src = File.OpenRead(item.FullPath);
            using var dst = entry.Open();
            src.CopyTo(dst);
        }
    }

    /// <summary>Exports <paramref name="runs"/> to the file <paramref name="zipPath"/>. Throws an
    /// <see cref="ArchiveException"/>, and writes nothing, when a file holds a key.</summary>
    public static int Export(string runs, string zipPath, IEnumerable<string>? secrets = null)
    {
        var items = Collect(runs);
        if (FindKey(items, secrets) is { } hit) throw new ArchiveException(KeyMessage(hit));
        WriteTo(items, zipPath);
        return items.Count;
    }

    public static string KeyMessage((string File, string What) hit) =>
        $"Not exported: {hit.File} holds what looks like {hit.What}. Keys never go into a progress file: remove it from that file (or delete the file), then export again.";

    /// <summary>Writes the archive to a file, through a temporary one beside it: a failed write leaves no half file.</summary>
    public static void WriteTo(IReadOnlyList<Item> items, string zipPath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var tmp = zipPath + ".tmp";
        try
        {
            using (var f = File.Create(tmp)) Write(items, f);
            File.Move(tmp, zipPath, overwrite: true);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    static string AppVersion =>
        typeof(ProgressArchive).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    // ------------------------------------------------------------------ import

    /// <summary>Reads and checks an archive without changing anything. Throws an <see cref="ArchiveException"/> that says
    /// what is wrong when it isn't a progress file this app can import.</summary>
    public static Preview Inspect(string zipPath)
    {
        try
        {
            using var zip = ZipFile.OpenRead(zipPath);
            return Inspect(zip);
        }
        catch (InvalidDataException) { throw new ArchiveException("This isn't a progress file: it can't be read as a zip."); }
    }

    static Preview Inspect(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxEntries) throw new ArchiveException($"This file holds {zip.Entries.Count:N0} files, more than a progress file can.");
        var manifest = zip.GetEntry(ManifestName) ?? throw new ArchiveException($"This isn't a Tokenpath progress file: it has no {ManifestName}.");
        JsonObject m;
        try { using var s = manifest.Open(); m = JsonNode.Parse(s) as JsonObject ?? throw new JsonException(); }
        catch (JsonException) { throw new ArchiveException($"This progress file's {ManifestName} can't be read."); }
        int format = m["format"] is JsonValue fv && fv.TryGetValue<int>(out var f) ? f : 0;
        if (format < 1) throw new ArchiveException($"This progress file's {ManifestName} doesn't say its format.");
        if (format > Format) throw new ArchiveException("This progress file comes from a newer Tokenpath. Update this copy, then import it.");
        DateTime? created = DateTime.TryParse(Str(m["created"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out var c) ? c : null;

        long bytes = 0;
        int files = 0, recordings = 0;
        bool calculator = false;
        var labs = new SortedSet<string>(StringComparer.Ordinal);
        var notebooks = new Dictionary<string, Notebook>();
        foreach (var e in zip.Entries)
        {
            if (e.FullName == ManifestName) continue;
            var name = SafeName(e.FullName);
            if (name.EndsWith('/')) continue; // a folder
            bytes += e.Length;
            if (bytes > MaxBytes) throw new ArchiveException("This file unpacks to more than 4 GB, more than a progress file can.");
            files++;
            var parts = name.Split('/');
            if (parts[0] == "calculator") calculator = true;
            else if (parts[0] == "observe") { if (parts.Length == 3 && parts[1] == "sessions") recordings++; }
            else
            {
                labs.Add(parts[0]);
                if (parts.Length == 2 && parts[1] == "notebook.json")
                {
                    try
                    {
                        using var s = e.Open();
                        notebooks[parts[0]] = JsonSerializer.Deserialize<Notebook>(s, ContentLoader.Json) ?? new Notebook();
                    }
                    catch (JsonException) { throw new ArchiveException($"{name} in this progress file can't be read."); }
                }
            }
        }
        return new Preview(created, Str(m["app"]), notebooks, labs.ToList(), calculator, recordings, files, bytes);
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>An entry's name if it is safe to unpack under runs/ (relative, no "..", in one of the folders a progress
    /// file holds), else an <see cref="ArchiveException"/>.</summary>
    static string SafeName(string fullName)
    {
        var name = fullName.Replace('\\', '/');
        var parts = name.TrimEnd('/').Split('/');
        // Windows drops a name's trailing dots and spaces, so ".. " would climb out like "..": refused too.
        bool bad = name.StartsWith('/') || name.Contains(':') || parts.Any(p => p is "" or "." or ".." || p.Any(char.IsControl) || p.EndsWith('.') || p.EndsWith(' '))
                   || !TopFolder.IsMatch(parts[0]) || (parts.Length == 1 && !name.EndsWith('/'));
        if (bad) throw new ArchiveException($"This progress file holds a file it shouldn't (\"{Shorten(fullName)}\"), so nothing was imported.");
        return name;
    }

    static string Shorten(string s)
    {
        var clean = new string(s.Select(ch => char.IsControl(ch) ? '?' : ch).ToArray());
        return clean.Length > 80 ? clean[..80] + "…" : clean;
    }

    /// <summary>
    /// Imports an archive into <paramref name="runs"/>. Each lab in the file replaces that lab's notebook here (its run
    /// folders are added; the ones already here stay). The Calculator's state is replaced and Observe's recordings
    /// added. Labs the file doesn't hold are left as they are. Before anything changes, what an export would take from
    /// here is saved in runs/backups/; nothing changes at all when the file can't be read or checked.
    /// </summary>
    public static Imported Import(string zipPath, string runs, DateTime? nowUtc = null)
    {
        Preview preview;
        using var zip = OpenChecked(zipPath, out preview);

        // Unpack everything into a folder of its own first: a file that fails half-way leaves runs/ as it was.
        var stage = Path.Combine(runs, ".import-" + Guid.NewGuid().ToString("N")[..8]);
        string? backup = null;
        try
        {
            foreach (var e in zip.Entries)
            {
                if (e.FullName == ManifestName) continue;
                var name = SafeName(e.FullName);
                if (name.EndsWith('/')) continue;
                var dst = Path.GetFullPath(Path.Combine(stage, name.Replace('/', Path.DirectorySeparatorChar)));
                if (!dst.StartsWith(Path.GetFullPath(stage) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new ArchiveException($"This progress file holds a file it shouldn't (\"{Shorten(e.FullName)}\"), so nothing was imported.");
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                using var src = e.Open();
                using var f = File.Create(dst);
                CopyAtMost(src, f, e.Length, name);
            }

            var here = Collect(runs);
            if (here.Count > 0)
            {
                backup = Path.Combine(runs, BackupFolder, $"before-import-{(nowUtc ?? DateTime.UtcNow).ToLocalTime():yyyyMMdd-HHmmss}.zip");
                WriteTo(here, backup); // a backup stays on this machine: it may keep whatever the runs hold
            }

            // A lab in the file starts from the file's notebook (moved over the one here, which is in the backup).
            int moved = 0;
            foreach (var f in Directory.EnumerateFiles(stage, "*", SearchOption.AllDirectories))
            {
                var dst = Path.Combine(runs, Path.GetRelativePath(stage, f));
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Move(f, dst, overwrite: true);
                moved++;
            }
            foreach (var lab in preview.Notebooks.Keys) FixRunDirs(Path.Combine(runs, lab, "notebook.json"), runs, lab);
            return new Imported(preview.Labs, moved, backup);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArchiveException("The import stopped part-way: " + ex.Message +
                                       (backup != null ? $" What was here before is in {Path.GetRelativePath(runs, backup).Replace('\\', '/')}." : " Nothing here was changed."));
        }
        finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); } catch { } }
    }

    static ZipArchive OpenChecked(string zipPath, out Preview preview)
    {
        ZipArchive zip;
        try { zip = ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new ArchiveException("This isn't a progress file: it can't be read as a zip."); }
        try { preview = Inspect(zip); }
        catch { zip.Dispose(); throw; }
        return zip;
    }

    /// <summary>Copies at most what the archive says the entry holds: a file that unpacks to more is refused.</summary>
    static void CopyAtMost(Stream src, Stream dst, long declared, string name)
    {
        var buf = new byte[81920];
        long total = 0;
        int n;
        while ((n = src.Read(buf, 0, buf.Length)) > 0)
        {
            total += n;
            if (total > declared) throw new ArchiveException($"{name} in this progress file unpacks to more than it says, so nothing was imported.");
            dst.Write(buf, 0, n);
        }
    }

    /// <summary>
    /// A notebook names its run folders as the other machine saw them: relative to its repo, or an absolute path when
    /// its runs lived elsewhere. Each is found by its last two parts (step and time) in this lab's folder, and named as
    /// this machine names it.
    /// </summary>
    static void FixRunDirs(string notebook, string runs, string lab)
    {
        if (!File.Exists(notebook)) return;
        JsonNode? root;
        try { root = JsonNode.Parse(File.ReadAllText(notebook)); }
        catch (JsonException) { return; }
        if (root is not JsonObject obj) return;
        var list = obj.FirstOrDefault(p => string.Equals(p.Key, "Runs", StringComparison.OrdinalIgnoreCase)).Value as JsonArray;
        if (list == null) return;
        bool changed = false;
        foreach (var r in list.OfType<JsonObject>())
        {
            var key = r.Select(p => p.Key).FirstOrDefault(k => string.Equals(k, "RunDir", StringComparison.OrdinalIgnoreCase));
            if (key == null || r[key]?.GetValueKind() != JsonValueKind.String) continue;
            var stored = r[key]!.GetValue<string>();
            var tail = stored.Replace('\\', '/').TrimEnd('/').Split('/');
            if (tail.Length < 2 || tail[^1] is "" or "." or ".." || tail[^2] is "" or "." or "..") continue;
            // A run folder is runs/<lab>/<step>/<time>: the file's copy is now in this lab's folder.
            var here = Path.Combine(runs, lab, tail[^2], tail[^1]);
            if (!Directory.Exists(here)) continue;
            var name = Paths.RunDirArg(here);
            if (name == stored) continue;
            r[key] = name;
            changed = true;
        }
        if (changed) File.WriteAllText(notebook, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
