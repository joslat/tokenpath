using System.Buffers;
using System.IO.Compression;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace InferenceLabs;

/// <summary>
/// Your progress in one file, to carry on on another machine. It holds everything the app keeps under runs/: each
/// lab's notebook (predictions, gaps, answers, stations) and its runs, with their console and server logs, the
/// Calculator's last workload and recall, and Observe's recordings. What describes this machine stays behind: Setup's
/// results (setup.json), the card picked by hand (gpu.json), the app's own error log, and the backups.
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
    // A manifest or a notebook is kilobytes: one this big isn't either, and isn't read into memory.
    const long MaxJson = 16L << 20;

    static readonly Regex TopFolder = new(@"^(lab\d{1,3}|calculator|observe)$", RegexOptions.CultureInvariant);
    // Names Windows keeps for devices, with or without an extension: such a file can't be made there.
    static readonly Regex Reserved = new(@"^(con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])(\..*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    // A Windows short name (NOTEBO~1.JSO): another name for a file or folder already there, which the preview can't see.
    static readonly Regex ShortName = new(@"^[^.~]{1,6}~\d{1,6}(\.[^.]{0,3})?$", RegexOptions.CultureInvariant);

    /// <summary>The key shapes an export refuses to carry. A key is never written into a file that leaves the machine.</summary>
    static readonly (Regex Shape, string What)[] KeyShapes =
    {
        (new Regex(@"nvapi-[A-Za-z0-9_\-]{20,}", RegexOptions.CultureInvariant), "an NVIDIA API key (nvapi-…)"),
        // No word boundary before it: "token%3Dhf_…" in a URL is still a token.
        (new Regex(@"hf_[A-Za-z0-9]{30,}", RegexOptions.CultureInvariant), "a Hugging Face token (hf_…)"),
    };

    /// <summary>The environment variables whose values an export also looks for.</summary>
    public static readonly string[] KeyVariables =
        { "NVIDIA_API_KEY", "NGC_API_KEY", "HF_TOKEN", "HUGGING_FACE_INFERENCE_LABS_READ", "HUGGING_FACE_HUB_TOKEN" };

    /// <param name="changed">Files under runs/ changed before it stopped, so pages holding the old ones must be dropped.</param>
    /// <summary>What went wrong, said on Start here: anything in it that looks like a key (a file's name, a path in an
    /// error from the system) is cut to its prefix first.</summary>
    public sealed class ArchiveException(string message, bool changed = false) : Exception(Masked(message))
    {
        public bool Changed { get; } = changed;
        /// <summary>A file in the archive that won't unpack, though its list of files reads.</summary>
        public bool DamagedFile { get; init; }
    }

    /// <summary>Text with every key in it cut to its prefix, for a message shown outside this class.</summary>
    public static string Mask(string text) => Masked(text);

    /// <summary>Text with every key in it cut to its prefix: keys of the known shapes, and the values of key variables.</summary>
    static string Masked(string text, IEnumerable<string>? values = null)
    {
        foreach (var (shape, _) in KeyShapes)
            text = shape.Replace(text, m => m.Value.StartsWith("nvapi-", StringComparison.Ordinal) ? "nvapi-…" : "hf_…");
        foreach (var v in values ?? EnvironmentKeys())
            if (v.Length > 0) text = text.Replace(v, "…", StringComparison.Ordinal);
        return text;
    }

    /// <summary>One file to export: its path inside the archive (with /) and on disk.</summary>
    public sealed record Item(string Name, string FullPath, long Bytes);

    /// <summary>What a backup undoes: restoring it puts its files back and removes these, which the import added.</summary>
    /// <param name="Folders">Folders the import made, removed once nothing else is in them.</param>
    /// <param name="Before">What the backup was made before: "import" (restoring it undoes the import), "restore"
    /// (restoring it redoes the import that restore undid), or "recovery" (it holds an import cut off half-way).</param>
    /// <param name="Cut">A recovery's backup only: what restoring the backup it recovered from did ("import" undid an
    /// import, "restore" redid one): restoring this one undoes that recovery, and its own backup does that again.</param>
    public sealed record UndoPlan(IReadOnlyList<string> Remove, IReadOnlyList<string> Folders, string Before = "import", string? Cut = null);

    /// <summary>What an archive holds, read before importing it.</summary>
    /// <param name="Notebooks">Each lab's notebook in the file, by lab id.</param>
    /// <param name="Undo">Set when the file is a backup an import made: importing it undoes that import.</param>
    public sealed record Preview(DateTime? Created, string? App, IReadOnlyDictionary<string, Notebook> Notebooks,
        IReadOnlyList<string> Labs, bool Calculator, int Recordings, int Files, long Bytes, UndoPlan? Undo = null);

    /// <param name="Backup">What was here before, with what to remove to undo it: importing it undoes this import.</param>
    /// <param name="Removed">Files a restore removed (the ones the undone import had added).</param>
    public sealed record Imported(IReadOnlyList<string> Labs, int Files, string? Backup, bool Restored = false, int Removed = 0, string? Undid = null);

    static StringComparer Names => OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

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

    /// <summary>The values of the keys set in the environment, long enough to be keys: this process's, and on Windows
    /// your account's too (set after Tokenpath started, they reach its steps but not its own environment).</summary>
    public static IEnumerable<string> EnvironmentKeys()
    {
        var all = KeyVariables.Select(Environment.GetEnvironmentVariable);
        if (OperatingSystem.IsWindows())
            all = all.Concat(KeyVariables.Select(v => Environment.GetEnvironmentVariable(v, EnvironmentVariableTarget.User)));
        return all.OfType<string>().Select(v => v.Trim()).Where(v => v.Length >= 12).Distinct().ToList();
    }

    /// <summary>
    /// The first file that holds something shaped like a key, or one of <paramref name="secrets"/> (by default the keys
    /// in the environment), in its contents or its name, with what it looks like; null when none does. Only the file's
    /// name is ever reported.
    /// </summary>
    public static (string File, string What)? FindKey(IEnumerable<Item> items, IEnumerable<string>? secrets = null)
    {
        var scan = new KeyScanner(secrets ?? EnvironmentKeys());
        foreach (var item in items)
            if ((scan.Match(item.Name) ?? Copy(item.FullPath, scan, null)) is { } what) return (scan.Mask(item.Name), what);
        return null;
    }

    /// <summary>
    /// Writes <paramref name="items"/> and the manifest as a zip into <paramref name="output"/>, checking each file for a
    /// key as it is written (it may have changed since it was checked): a key stops it with an <see cref="ArchiveException"/>,
    /// and what was written is then no progress file. <see cref="WriteTo"/> leaves nothing behind when that happens.
    /// </summary>
    public static void Write(IReadOnlyList<Item> items, Stream output, DateTime? createdUtc = null, IEnumerable<string>? secrets = null) =>
        Write(items, output, Manifest(items, createdUtc ?? DateTime.UtcNow), new KeyScanner(secrets ?? EnvironmentKeys()));

    static JsonObject Manifest(IReadOnlyList<Item> items, DateTime createdUtc) => new()
    {
        ["format"] = Format,
        ["app"] = AppVersion,
        ["created"] = createdUtc.ToUniversalTime().ToString("O"),
        ["labs"] = new JsonArray(items.Select(i => i.Name.Split('/')[0]).Where(t => t.StartsWith("lab", StringComparison.Ordinal)).Distinct()
            .Select(l => (JsonNode)l).ToArray()),
        ["files"] = items.Count,
    };

    /// <param name="scan">Null for a backup, which stays on this machine and may keep whatever the runs hold.</param>
    static void Write(IReadOnlyList<Item> items, Stream output, JsonObject manifest, KeyScanner? scan)
    {
        using var zip = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);
        using (var s = zip.CreateEntry(ManifestName, CompressionLevel.Optimal).Open())
            JsonSerializer.Serialize(s, manifest, new JsonSerializerOptions { WriteIndented = true });
        foreach (var item in items)
        {
            if (scan?.Match(item.Name) is { } inName) throw new ArchiveException(KeyMessage((scan.Mask(item.Name), inName)));
            // A backup is written as fast as it can be: an import waits for it.
            var entry = zip.CreateEntry(item.Name, scan == null ? CompressionLevel.Fastest : CompressionLevel.Optimal);
            entry.LastWriteTime = ZipTime(File.GetLastWriteTime(item.FullPath));
            using var dst = entry.Open();
            if (Copy(item.FullPath, scan, dst) is { } what) throw new ArchiveException(KeyMessage((scan!.Mask(item.Name), what)));
        }
    }

    // A zip keeps times from 1980 to 2107; a file dated outside them (a restored or copied one can be) gets the nearest.
    static DateTimeOffset ZipTime(DateTime t) =>
        t.Year < 1980 ? new DateTime(1980, 1, 1, 0, 0, 0, DateTimeKind.Local) : t.Year > 2107 ? new DateTime(2107, 12, 31, 0, 0, 0, DateTimeKind.Local) : t;

    /// <summary>Exports <paramref name="runs"/> to the file <paramref name="zipPath"/>. Throws an
    /// <see cref="ArchiveException"/>, and writes nothing, when a file holds a key.</summary>
    public static int Export(string runs, string zipPath, IEnumerable<string>? secrets = null)
    {
        var items = Collect(runs);
        if (WontTravel(items) is { } why) throw new ArchiveException(why);
        var keys = (secrets ?? EnvironmentKeys()).ToList();
        if (FindKey(items, keys) is { } hit) throw new ArchiveException(KeyMessage(hit));
        WriteTo(items, zipPath, keys);
        return items.Count;
    }

    /// <summary>Why another machine's import would refuse this progress, or null: a file whose name it refuses (a
    /// Windows short name, a device name, a trailing dot), or a lab notebook it can't read. The export says so here,
    /// naming the file, rather than the other machine refusing the whole file. Masked: a name can hold a key.</summary>
    public static string? WontTravel(IEnumerable<Item> items)
    {
        foreach (var i in items)
        {
            var parts = i.Name.Split('/');
            bool lab = parts.Length == 2 && parts[0] is not ("calculator" or "observe");
            bool badName = lab && parts[1] != "notebook.json" && parts[1].Equals("notebook.json", StringComparison.OrdinalIgnoreCase);
            if (!badName) try { SafeName(i.Name); } catch (ArchiveException) { badName = true; }
            if (badName)
                return Masked($"Not exported: runs/{Shorten(i.Name)} has a name another machine's import refuses (one Windows uses for short names or devices, or another spelling of notebook.json). Rename or delete it, then export again.");
            if (lab && parts[1] == "notebook.json")
            {
                if (i.Bytes > MaxJson)
                    return Masked($"Not exported: runs/{Shorten(i.Name)} is larger than a notebook can be (16 MB), and another machine's import would refuse the whole file for it. Delete it, or move it out of runs/, then export again.");
                // Opening the lab sets a damaged notebook aside and starts a fresh one, written at its first change.
                if (!NotebookReads(i.FullPath))
                    return Masked($"Not exported: runs/{Shorten(i.Name)} can't be read, and another machine's import would refuse the whole file for it. Open that lab and change anything in it (a prediction or an answer), so it is written again, or delete the file (its predictions and answers go with it); then export again.");
            }
        }
        return null;
    }

    /// <summary>Read as an import reads a progress file's notebook.</summary>
    static bool NotebookReads(string path)
    {
        try
        {
            using var r = new StreamReader(path, detectEncodingFromByteOrderMarks: true);
            JsonSerializer.Deserialize<Notebook>(r.ReadToEnd(), ContentLoader.Json);
            return true;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException) { return false; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return true; }   // the export's own read says so
    }

    public static string KeyMessage((string File, string What) hit) =>
        $"Not exported: {hit.File} holds what looks like {hit.What}. Keys never go into a progress file: remove it from that file (or delete the file), then export again.";

    /// <summary>Writes the archive to a file, through a temporary one beside it: a failed write, or a key found while
    /// writing, leaves no half file.</summary>
    public static void WriteTo(IReadOnlyList<Item> items, string zipPath, IEnumerable<string>? secrets = null) =>
        WriteTo(zipPath, s => Write(items, s, DateTime.UtcNow, secrets));

    /// <param name="overwrite">False for a backup: a name another window took meanwhile is never written over; the next
    /// free one (-2, -3…) is used, and returned.</param>
    static string WriteTo(string zipPath, Action<Stream> write, bool overwrite = true)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(zipPath))!);
        var tmp = zipPath + "." + Guid.NewGuid().ToString("N")[..8] + ".tmp";
        try
        {
            using (var f = File.Create(tmp))
            {
                write(f);
                f.Flush(flushToDisk: true); // on the disk before an import's mark names it
            }
            if (overwrite) { File.Move(tmp, zipPath, overwrite: true); return zipPath; }
            var stem = zipPath[..^4];
            for (int i = 2; ; i++)
            {
                try { File.Move(tmp, zipPath, overwrite: false); return zipPath; }
                catch (IOException) when (File.Exists(zipPath) && i < 100) { zipPath = $"{stem}-{i}.zip"; }
            }
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    static string AppVersion =>
        typeof(ProgressArchive).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "";

    // ------------------------------------------------------------------ keys

    /// <summary>
    /// Reads a file in chunks, giving each to <paramref name="copyTo"/> and checking it for keys; what the key found
    /// looks like, or null. A file a step is still writing can be read: others may write and delete while it is open.
    /// </summary>
    static string? Copy(string path, KeyScanner? scan, Stream? copyTo)
    {
        using var src = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        const int Chunk = 1 << 20;
        var buf = ArrayPool<byte>.Shared.Rent(Chunk);
        var chars = scan == null ? null : ArrayPool<char>.Shared.Rent(Encoding.UTF8.GetMaxCharCount(Chunk));
        try
        {
            Decoder? decoder = null;
            scan?.Start();
            int n;
            while ((n = src.Read(buf, 0, Chunk)) > 0)
            {
                if (scan == null) { copyTo?.Write(buf, 0, n); continue; }
                int skip = 0;
                if (decoder == null)
                {
                    // Text as the app and its tools write it: UTF-8, or UTF-16 with its byte-order mark.
                    var enc = n >= 2 && buf[0] == 0xFF && buf[1] == 0xFE ? Encoding.Unicode
                            : n >= 2 && buf[0] == 0xFE && buf[1] == 0xFF ? Encoding.BigEndianUnicode : Encoding.UTF8;
                    if (enc != Encoding.UTF8) skip = 2;
                    decoder = enc.GetDecoder();
                }
                int c = decoder.GetChars(buf, skip, n - skip, chars!, 0);
                // Checked before it is written: a chunk that holds a key never reaches the archive.
                if (scan.Feed(chars.AsSpan(0, c)) is { } what) return what;
                copyTo?.Write(buf, 0, n);
            }
            return null;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buf);
            if (chars != null) ArrayPool<char>.Shared.Return(chars);
        }
    }

    /// <summary>Finds keys in text read in pieces: the pieces overlap, so a key across two of them is still found.</summary>
    sealed class KeyScanner(IEnumerable<string> values)
    {
        readonly List<string> _values = values.Where(s => s.Length > 0).ToList();
        string _carry = "";
        int Overlap => Math.Max(200, _values.Count == 0 ? 0 : _values.Max(v => v.Length));

        public void Start() => _carry = "";

        public string? Feed(ReadOnlySpan<char> chunk)
        {
            var text = _carry + new string(chunk);
            var hit = Match(text);
            _carry = text.Length > Overlap ? text[^Overlap..] : text;
            return hit;
        }

        public string? Match(string text)
        {
            foreach (var (shape, what) in KeyShapes)
                if (shape.IsMatch(text)) return what;
            foreach (var v in _values)
                if (text.Contains(v, StringComparison.Ordinal)) return "a key set in your environment";
            return null;
        }

        /// <summary>A file's name as it can be shown: what looks like a key cut to its first characters.</summary>
        public string Mask(string text) => Masked(text, _values);
    }

    // ------------------------------------------------------------------ import

    /// <summary>Reads and checks an archive without changing anything. Throws an <see cref="ArchiveException"/> that says
    /// what is wrong when it isn't a progress file this app can import.</summary>
    /// <param name="runs">The runs folder it would go into: a backup is then accepted only from its backups folder.</param>
    public static Preview Inspect(string zipPath, string? runs = null)
    {
        using var zip = Open(zipPath);
        var preview = InspectChecked(zip);
        if (runs != null) CheckBackupPlace(preview, zipPath, runs);
        return preview;
    }

    /// <summary>
    /// Restoring a backup removes files, and the manifest that says it is one can be written by anyone: a file is taken
    /// for a backup only where this machine keeps its own, in runs/backups/.
    /// </summary>
    static void CheckBackupPlace(Preview preview, string zipPath, string runs)
    {
        if (preview.Undo == null) return;
        var dir = Path.GetFullPath(Path.Combine(runs, BackupFolder)).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        if (!Path.GetFullPath(zipPath).StartsWith(dir, cmp))
            throw new ArchiveException("This is a backup an import made, not a progress file. A backup is restored only from this machine's runs/backups/ folder.");
    }

    static ZipArchive Open(string zipPath)
    {
        try { return ZipFile.OpenRead(zipPath); }
        catch (InvalidDataException) { throw new ArchiveException("This isn't a progress file: it can't be read as a zip."); }
    }

    static ArchiveException Damaged(string name) => new($"This progress file is damaged: {Shorten(name)} can't be unpacked, so nothing was imported.") { DamagedFile = true };

    /// <summary>As <see cref="Inspect(ZipArchive)"/>, with a zip whose list of files is damaged said so.</summary>
    static Preview InspectChecked(ZipArchive zip)
    {
        try { return Inspect(zip); }
        catch (InvalidDataException) { throw new ArchiveException("This progress file is damaged: its list of files can't be read, so nothing was imported."); }
    }

    static Preview Inspect(ZipArchive zip)
    {
        if (zip.Entries.Count > MaxEntries) throw new ArchiveException($"This file holds {zip.Entries.Count:N0} files, more than a progress file can.");
        var manifest = zip.GetEntry(ManifestName) ?? throw new ArchiveException($"This isn't a Tokenpath progress file: it has no {ManifestName}.");
        if (manifest.Length > MaxJson) throw new ArchiveException($"This progress file's {ManifestName} is too large to be one.");
        JsonObject m;
        try
        {
            using var s = manifest.Open();
            m = JsonNode.Parse(s) as JsonObject ?? throw new JsonException();
            _ = m.Count; // a key given twice shows only when the object is first read: here, where it is said
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException) { throw new ArchiveException($"This progress file's {ManifestName} can't be read."); }
        catch (InvalidDataException) { throw Damaged(ManifestName); }
        int format = m["format"] is JsonValue fv && fv.TryGetValue<int>(out var f) ? f : 0;
        if (format < 1) throw new ArchiveException($"This progress file's {ManifestName} doesn't say its format.");
        if (format > Format) throw new ArchiveException("This progress file comes from a newer Tokenpath. Update this copy, then import it.");
        DateTime? created = DateTime.TryParse(Str(m["created"]), null, System.Globalization.DateTimeStyles.RoundtripKind, out var c) ? c : null;
        var undo = Str(m["kind"]) == "backup"
            ? new UndoPlan(ToRemove(m["remove"], folders: false), ToRemove(m["removeFolders"], folders: true), Str(m["before"]) is "restore" or "recovery" ? Str(m["before"])! : "import",
                         Str(m["before"]) == "recovery" ? (Str(m["cut"]) == "restore" ? "restore" : "import") : null)
            : null;

        long bytes = 0;
        int files = 0, recordings = 0;
        bool calculator = false;
        var labs = new SortedSet<string>(StringComparer.Ordinal);
        var notebooks = new Dictionary<string, Notebook>();
        // Two names that differ only in case are one file on Windows: which one it got would depend on their order.
        var seen = new HashSet<string>(Names);
        foreach (var e in zip.Entries)
        {
            if (e.FullName == ManifestName) continue;
            var name = SafeName(e.FullName);
            if (name.EndsWith('/')) continue; // a folder
            if (!seen.Add(name)) throw new ArchiveException($"This progress file holds \"{Shorten(name)}\" twice (or two names that differ only in case), so nothing was imported.");
            bytes += e.Length;
            if (bytes > MaxBytes) throw new ArchiveException("This file unpacks to more than 4 GB, more than a progress file can.");
            files++;
            var parts = name.Split('/');
            if (parts[0] == "calculator") calculator = true;
            else if (parts[0] == "observe")
            {
                if (parts.Length == 3 && parts[1] == "sessions" && !name.EndsWith(".story.json", StringComparison.Ordinal)) recordings++;
            }
            else
            {
                labs.Add(parts[0]);
                if (parts.Length == 2 && parts[1] != "notebook.json" && parts[1].Equals("notebook.json", StringComparison.OrdinalIgnoreCase))
                    throw new ArchiveException($"This progress file holds \"{Shorten(name)}\", spelled differently from notebook.json, so nothing was imported.");
                if (parts.Length == 2 && parts[1] == "notebook.json")
                {
                    if (e.Length > MaxJson) throw new ArchiveException($"{name} in this progress file is too large to be a notebook.");
                    try
                    {
                        // Read as the app reads it (its byte-order mark says the encoding), so what the preview shows
                        // is what the lab will load.
                        using var r = new StreamReader(e.Open(), detectEncodingFromByteOrderMarks: true);
                        notebooks[parts[0]] = JsonSerializer.Deserialize<Notebook>(r.ReadToEnd(), ContentLoader.Json) ?? new Notebook();
                    }
                    // A backup puts back this machine's own files byte for byte, a notebook damaged here included: it
                    // isn't read for the preview, and doesn't stop the restore. A progress file's must be readable.
                    catch (Exception ex) when (ex is JsonException or ArgumentException or NotSupportedException)
                    {
                        if (undo == null) throw new ArchiveException($"{name} in this progress file can't be read.");
                    }
                    catch (InvalidDataException) { throw Damaged(name); }
                }
            }
        }
        return new Preview(created, Str(m["app"]), notebooks, labs.ToList(), calculator, recordings, files, bytes, undo);
    }

    static string? Str(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    /// <summary>A backup's list of files or folders to remove, each checked as an entry's name is.</summary>
    static List<string> ToRemove(JsonNode? node, bool folders) =>
        node is not JsonArray a ? []
            : a.Select(x => Str(x) ?? throw new ArchiveException("This backup's list of what to remove can't be read."))
               .Select(s => folders ? SafeName(s.TrimEnd('/') + "/").TrimEnd('/') : SafeName(s))
               .Where(s => folders || !s.EndsWith('/')).ToList();

    /// <summary>An entry's name if it is safe to unpack under runs/ (relative, no "..", no name Windows can't make, in
    /// one of the folders a progress file holds), else an <see cref="ArchiveException"/>.</summary>
    static string SafeName(string fullName)
    {
        var name = fullName.Replace('\\', '/');
        var parts = name.TrimEnd('/').Split('/');
        // Windows drops a name's trailing dots and spaces, so ".. " would climb out like "..": refused too.
        bool bad = name.StartsWith('/') || name.Contains(':')
                   || parts.Any(p => p is "" or "." or ".." || p.Any(char.IsControl) || p.EndsWith('.') || p.EndsWith(' ') || Reserved.IsMatch(p) || ShortName.IsMatch(p))
                   || !TopFolder.IsMatch(parts[0]) || (parts.Length == 1 && !name.EndsWith('/'));
        if (bad) throw new ArchiveException($"This progress file holds a file it shouldn't (\"{Shorten(fullName)}\"), so nothing was imported.");
        return name;
    }

    static string Shorten(string s)
    {
        // Masked before it is cut: a key across the cut would no longer match.
        var clean = new string(Masked(s).Select(ch => char.IsControl(ch) ? '?' : ch).ToArray());
        return clean.Length > 80 ? clean[..80] + "…" : clean;
    }

    /// <summary>
    /// Imports an archive into <paramref name="runs"/>. Each lab in a progress file replaces that lab's notebook here
    /// (its run folders are added; the ones already here stay). The Calculator's state is replaced and Observe's
    /// recordings added. Labs the file doesn't hold are left as they are. A backup (see <see cref="Preview.Undo"/>)
    /// undoes the import that made it: its files come back and the ones that import added go.
    /// Before anything changes, the files about to be replaced or removed are saved in runs/backups/, with what to
    /// remove to undo it. Nothing changes when the file can't be read or checked, and when a step fails part-way,
    /// everything is put back as it was.
    /// </summary>
    public static Imported Import(string zipPath, string runs, DateTime? nowUtc = null)
    {
        using var zip = Open(zipPath);
        var preview = InspectChecked(zip);
        CheckBackupPlace(preview, zipPath, runs);
        var now = (nowUtc ?? DateTime.UtcNow).ToLocalTime();
        // Another Tokenpath importing into this folder at the same time would move the same files.
        if (Directory.Exists(runs) && Directory.EnumerateDirectories(runs, ".import-*").Any(Live))
            throw new ArchiveException("Another Tokenpath window is importing into this runs folder. Wait for it to finish, then import again.");
        if (OtherWindow(runs))
            throw new ArchiveException("Another Tokenpath window is open on this runs folder. Close it, then try again: a lab open there would save its old notebook over what this brings.");
        return Apply(zip, preview, runs, now);
    }

    /// <summary>The file a stage keeps while an import moves files: it names the backup that undoes what has moved.</summary>
    const string StageMark = "import.json";
    /// <summary>A mark that was tried and failed, or an import that stopped part-way: never applied by itself.</summary>
    const string StoppedMark = "import.stopped.json";
    /// <summary>Written once a recovery has put things back: its stage is only cleared after, never applied again.</summary>
    const string RecoveredMark = "import.recovered";
    /// <summary>Held open, unshared, while an import runs: a stage whose lock can't be had is another window's, live.</summary>
    const string StageLock = "lock";

    // ------------------------------------------------------------------ one window at a time

    static readonly HashSet<string> OwnInstances = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Held while a Tokenpath window is open on this runs folder. An import refuses while another window holds one: a
    /// lab page open there keeps its old notebook, and would write it back over the imported one.
    /// </summary>
    public static IDisposable? HoldInstance(string runs)
    {
        try
        {
            Directory.CreateDirectory(runs);
            var path = Path.Combine(runs, $".app-{Environment.ProcessId}-{Guid.NewGuid().ToString("N")[..6]}.lock");
            var held = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
            lock (OwnInstances) OwnInstances.Add(path);
            return new Held(held, path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    sealed class Held(FileStream file, string path) : IDisposable
    {
        public void Dispose()
        {
            lock (OwnInstances) OwnInstances.Remove(path);
            file.Dispose();
        }
    }

    /// <summary>Another window holds this runs folder. A lock no one holds is left from one that crashed: removed.</summary>
    static bool OtherWindow(string runs)
    {
        if (!Directory.Exists(runs)) return false;
        foreach (var f in Directory.EnumerateFiles(runs, ".app-*.lock").ToList())
        {
            lock (OwnInstances) if (OwnInstances.Contains(f)) continue;
            if (IsHeld(f)) return true;
            try { File.Delete(f); } catch { }
        }
        return false;
    }

    static bool IsHeld(string path)
    {
        try { using var _ = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None); return false; }
        catch (FileNotFoundException) { return false; }
        catch (IOException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    /// <summary>Tests only: runs once start-up recovery has listed the stages, as another start could take one then.</summary>
    internal static Action? AfterRecoverListed;
    /// <summary>Tests only: runs as a stage's recovery opens its backup, to throw what no input here can.</summary>
    internal static Action? BeforeRecoverApply;

    /// <summary>Tests only: runs after each file is moved aside, as another program could open it then.</summary>
    internal static Action<string>? AfterMoveAside;

    static bool Live(string stage) => IsHeld(Path.Combine(stage, StageLock));

    /// <param name="recovery">Undoing an import cut off: it backs up what it replaces, as every import does, but writes
    /// no mark of its own. The stage it undoes keeps its mark until it is done, so a recovery cut off in turn is simply
    /// done again at the next start.</param>
    static Imported Apply(ZipArchive zip, Preview preview, string runs, DateTime now, bool recovery = false)
    {
        var stage = Path.Combine(runs, ".import-" + Guid.NewGuid().ToString("N")[..8]);
        var fresh = Path.Combine(stage, "new");
        var old = Path.Combine(stage, "old");
        // Made first, and locked: an import that only adds (a backup of nothing) still has its folder for the mark.
        Directory.CreateDirectory(fresh);
        FileStream? held = new(Path.Combine(stage, StageLock), FileMode.Create, FileAccess.ReadWrite, FileShare.None);
        string Here(string n) => Path.Combine(runs, n.Replace('/', Path.DirectorySeparatorChar));
        string Staged(string n) => Path.Combine(fresh, n.Replace('/', Path.DirectorySeparatorChar));

        var names = new List<string>();
        string? backup = null, doing = null;
        var aside = new List<(string Here, string Away)>();
        var placed = new List<(string From, string Here)>();
        var made = new List<string>();
        bool keepStage = false;
        try
        {
            CheckRoom(runs, preview.Bytes);
            // Unpack everything into a folder of its own first: a file that fails half-way leaves runs/ as it was.
            foreach (var e in zip.Entries)
            {
                if (e.FullName == ManifestName) continue;
                var name = SafeName(e.FullName);
                if (name.EndsWith('/')) continue;
                var dst = Path.GetFullPath(Staged(name));
                if (!dst.StartsWith(Path.GetFullPath(fresh) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new ArchiveException($"This progress file holds a file it shouldn't (\"{Shorten(e.FullName)}\"), so nothing was imported.");
                Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                try
                {
                    using var src = e.Open();
                    using var f = File.Create(dst);
                    CopyAtMost(src, f, e.Length, name);
                }
                catch (InvalidDataException) { throw Damaged(name); }
                names.Add(name);
            }
            // The file's notebooks name their run folders as the other machine did: named as this one does, before they move.
            if (preview.Undo == null)
                foreach (var lab in preview.Notebooks.Keys) FixRunDirs(Staged(lab + "/notebook.json"), fresh, runs, lab);

            // A file already here, byte for byte, doesn't change: importing the same file twice changes nothing, and
            // leaves the backup that undoes the first one as it was.
            names.RemoveAll(n => File.Exists(Here(n)) && SameBytes(Staged(n), Here(n)));
            // What changes: files replaced, files added (and the folders they need), and for an undo, files removed.
            var inFile = new HashSet<string>(names, Names);
            var replace = names.Where(n => File.Exists(Here(n))).ToList();
            var add = names.Where(n => !File.Exists(Here(n))).ToList();
            var remove = (preview.Undo?.Remove ?? []).Where(n => !inFile.Contains(n) && File.Exists(Here(n))).Distinct(Names).ToList();
            // Windows finds a file whatever the case of its name: one spelled otherwise here is another file to the
            // preview, which would replace this one unseen.
            if (OperatingSystem.IsWindows())
            {
                // The folders too: observe/Sessions/ would be observe/sessions/ here.
                var checkedDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var n in names)
                {
                    var parts = n.Split('/');
                    string dir = runs;
                    for (int i = 0; i < parts.Length - 1; i++)
                    {
                        var sub = Path.Combine(dir, parts[i]);
                        if (!Directory.Exists(sub)) break;
                        if (checkedDirs.Add(sub))
                        {
                            var real = new DirectoryInfo(dir).EnumerateDirectories()
                                .FirstOrDefault(d => string.Equals(d.Name, parts[i], StringComparison.OrdinalIgnoreCase))?.Name;
                            if (real != null && real != parts[i])
                                throw new ArchiveException($"This progress file holds \"{Shorten(n)}\", whose folder {parts[i]} is another spelling of {real} here, so nothing was imported.");
                        }
                        dir = sub;
                    }
                }
            }
            if (OperatingSystem.IsWindows())
                foreach (var n in replace)
                {
                    var here = Here(n);
                    var real = new DirectoryInfo(Path.GetDirectoryName(here)!).EnumerateFiles()
                        .FirstOrDefault(f => string.Equals(f.Name, Path.GetFileName(here), StringComparison.OrdinalIgnoreCase))?.Name;
                    if (real != null && real != Path.GetFileName(here))
                        throw new ArchiveException($"This progress file holds \"{Shorten(n)}\", another spelling of {real} here, so nothing was imported.");
                }
            var folders = new List<string>(); // outermost first
            foreach (var n in add)
            {
                if (Directory.Exists(Here(n))) throw new ArchiveException($"Nothing was imported: runs/{n} is a folder here, and the file holds a file by that name.");
                var parts = n.Split('/');
                for (int i = 1; i < parts.Length; i++)
                {
                    var dir = string.Join('/', parts[..i]);
                    if (File.Exists(Here(dir))) throw new ArchiveException($"Nothing was imported: runs/{dir} is a file here, and the file holds a folder by that name.");
                    if (!Directory.Exists(Here(dir)) && !folders.Contains(dir, Names)) folders.Add(dir);
                }
            }

            if (names.Count == 0 && remove.Count == 0)
            {
                RemoveFolders(runs, preview.Undo);
                return new Imported(preview.Labs, 0, null, preview.Undo != null, 0, preview.Undo?.Before);
            }
            // Each file it will move, opened once first: one another program holds is named, before any backup is written.
            foreach (var n in replace.Concat(remove))
            {
                doing = n;
                using var _ = new FileStream(Here(n), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            }
            doing = null;
            // What restoring this backup does: an import's undoes it, an undo's redoes the import, a redo's undoes it again.
            var (kind, tag) = recovery ? ("before-recovery", "recovery")
                : preview.Undo == null ? ("before-import", "import")
                : preview.Undo.Before == "recovery" ? ("before-redo", preview.Undo.Cut ?? "import")
                : preview.Undo.Before == "restore" ? ("before-redo", "import")
                : ("before-undo", "restore");
            // Room for the backup too: on a full disk it would fail half-written, and a recovery is tried only once.
            CheckRoom(runs, replace.Concat(remove).Sum(n => new FileInfo(Here(n)).Length), "the backup of what it replaces needs up to");
            // Only what was written is this import's backup: a name planned and taken by another window isn't.
            backup = WriteBackup(BackupPath(runs, kind, now), runs, replace.Concat(remove).ToList(), add, folders, now, tag, recovery ? preview.Undo?.Before : null);
            // From here files move: the mark names the backup, so an import cut off (the app closed, the machine
            // stopped) is undone the next time Tokenpath starts.
            if (!recovery) WriteMark(Path.Combine(stage, StageMark), Rel(runs, backup));

            // Out of the way first: a file here that is in use stops it at this point, and everything moves back.
            foreach (var n in replace.Concat(remove))
            {
                doing = n;
                var away = Path.Combine(old, n.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(away)!);
                File.Move(Here(n), away);
                aside.Add((Here(n), away));
                AfterMoveAside?.Invoke(away);
            }
            foreach (var dir in folders)
            {
                doing = dir;
                Directory.CreateDirectory(Here(dir));
                made.Add(Here(dir));
            }
            foreach (var n in names)
            {
                doing = n;
                File.Move(Staged(n), Here(n));
                placed.Add((Staged(n), Here(n)));
            }
            doing = null;
            if (!recovery) File.Delete(Path.Combine(stage, StageMark)); // all moved: nothing to undo at the next start
            RemoveFolders(runs, preview.Undo);
            return new Imported(preview.Labs, names.Count, backup, preview.Undo != null, remove.Count, preview.Undo?.Before);
        }
        catch (Exception ex) when (ex is not ArchiveException)
        {
            var what = doing != null ? $"runs/{doing} couldn't be moved ({ex.Message.TrimEnd('.')})" : ex.Message.TrimEnd('.');
            var hint = doing != null ? " Close what has it open (an editor, a sync or backup tool), then import again." : "";
            if (aside.Count + placed.Count + made.Count == 0)
            {
                DeleteQuietly(backup);
                throw new ArchiveException($"Nothing was imported: {what}.{hint}");
            }
            if (PutBack(aside, placed, made))
            {
                DeleteQuietly(backup);
                throw new ArchiveException($"Nothing was imported: {what}, so everything was put back as it was.{hint}");
            }
            keepStage = true;
            held.Dispose();
            held = null;
            // Its mark retired first: if the stage can't move either, no later start applies it over work done since.
            try { File.Move(Path.Combine(stage, StageMark), Path.Combine(stage, StoppedMark)); } catch { }
            // Kept, never applied by itself later: the learner goes on working, and a later start must not undo that.
            var kept = KeepStage(runs, stage, now);
            throw new ArchiveException($"The import stopped part-way: {what}, and not everything could be put back. " +
                                       (backup != null ? $"runs/{Rel(runs, backup)} holds what was here: Import progress… with that file puts it back. " : "") +
                                       $"What it had moved aside is in runs/{Rel(runs, kept)}/old.", changed: true);
        }
        finally
        {
            held?.Dispose();
            if (!keepStage) try { if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true); } catch { }
        }
    }

    static string Rel(string runs, string path) => Path.GetRelativePath(runs, path).Replace('\\', '/');

    /// <summary>Moves back what an import moved, newest first; false when something couldn't be.</summary>
    static bool PutBack(List<(string Here, string Away)> aside, List<(string From, string Here)> placed, List<string> made)
    {
        bool ok = true;
        void Try(Action a)
        {
            try { a(); }
            catch (Exception) { ok = false; }
        }
        for (int i = placed.Count - 1; i >= 0; i--) { var p = placed[i]; Try(() => File.Move(p.Here, p.From)); }
        for (int i = made.Count - 1; i >= 0; i--) { var d = made[i]; Try(() => Directory.Delete(d)); } // empty again by now
        for (int i = aside.Count - 1; i >= 0; i--) { var a = aside[i]; Try(() => File.Move(a.Away, a.Here)); }
        return ok;
    }

    static void DeleteQuietly(string? path)
    {
        if (path != null) try { File.Delete(path); } catch { }
    }

    /// <summary>
    /// Run when Tokenpath starts, before any notebook is read. An import cut off while it moved files (Tokenpath closed,
    /// or the machine stopped) leaves its stage behind with a mark naming its backup: restoring that backup puts back
    /// what was there. It is tried once. If it fails, the stage goes to runs/backups/ with what it had moved aside, and is
    /// never applied by itself later, over work done since. A stage without a mark had moved nothing, and is removed. A
    /// stage another Tokenpath window holds is live, and left alone. Returns what it did, for the Start page, or null.
    /// </summary>
    public static (string Text, bool Failed)? Recover(string runs, DateTime? nowUtc = null)
    {
        if (!Directory.Exists(runs)) return null;
        var now = (nowUtc ?? DateTime.UtcNow).ToLocalTime();
        var said = new List<string>();
        bool failed = false;
        // Marked stages first: one whose recovery was itself cut off left an unmarked stage, cleared after.
        var stages = Directory.EnumerateDirectories(runs, ".import-*").Where(d => !Live(d))
            .OrderBy(d => File.Exists(Path.Combine(d, StageMark)) ? 0 : 1).ThenBy(d => d, StringComparer.Ordinal).ToList();
        AfterRecoverListed?.Invoke();
        foreach (var stage in stages)
        {
            var mark = Path.Combine(stage, StageMark);
            // Held while it is recovered: a second Tokenpath starting meanwhile leaves it alone, as a live import.
            FileStream? held;
            try { held = new FileStream(Path.Combine(stage, StageLock), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // Whatever one stage throws, the others are still checked, and what is known is said.
            try
            {
                if (!Directory.Exists(stage) || File.Exists(Path.Combine(stage, RecoveredMark))
                    || (!File.Exists(mark) && !File.Exists(Path.Combine(stage, StoppedMark)) && !Directory.Exists(Path.Combine(stage, "old")) && !Directory.Exists(Path.Combine(stage, "new"))))
                {
                    // Another start finished with it just before (nothing left but its lock), or it was recovered and
                    // only its clean-up failed: never applied again over work done since.
                    held.Dispose();
                    ClearRecovered(stage, mark);
                    continue;
                }
                if (File.Exists(mark))
                {
                    string? backup = null;
                    try { backup = JsonNode.Parse(File.ReadAllText(mark)) is JsonObject o ? Str(o["backup"]) : null; }
                    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException) { }
                    var path = backup == null ? null : Path.Combine(runs, backup.Replace('/', Path.DirectorySeparatorChar));
                    try
                    {
                        if (path == null) throw new ArchiveException("its mark can't be read");
                        if (!File.Exists(path)) throw new ArchiveException("its backup is missing");
                        BeforeRecoverApply?.Invoke();
                        Imported done;
                        using (var zip = Open(path))
                        {
                            var preview = InspectChecked(zip);
                            CheckBackupPlace(preview, path, runs);
                            done = Apply(zip, preview, runs, now, recovery: true);
                        }
                        said.Add("An import or restore was cut off before it finished (Tokenpath closed, or the machine stopped). What was there before it is back." +
                                 (done.Backup != null ? $" What it had brought so far is in runs/{Rel(runs, done.Backup)}." : ""));
                        // Said done first, then emptied while still held, so a start that finds it after sees nothing to
                        // do: a mark that won't go (read-only, or held open by another program) is never applied again.
                        try { File.WriteAllText(Path.Combine(stage, RecoveredMark), ""); } catch { }
                        foreach (var sub in new[] { "new", "old" }) try { Directory.Delete(Path.Combine(stage, sub), recursive: true); } catch { }
                        held.Dispose();
                        ClearRecovered(stage, mark);
                    }
                    // Any failure retires the mark and keeps the stage: tried once, never applied by itself later.
                    catch (Exception ex)
                    {
                        failed = true;
                        try { File.Move(mark, Path.Combine(stage, StoppedMark)); } catch { }
                        held.Dispose();   // a folder holding an open file can't move
                        var kept = KeepStage(runs, stage, now);
                        // A backup damaged inside (a file in it that won't unpack) reads its list fine: it isn't offered.
                        bool damaged = ex is InvalidDataException or ArchiveException { DamagedFile: true };
                        bool readable = path != null && !damaged && Readable(path);
                        // Another backup only when the mark can't say which is this one's: any other is older, from an
                        // earlier import, and would put back more than this one cut off.
                        var newest = path == null ? NewestBackup(runs) : null;
                        var why = ex.Message.TrimEnd('.');
                        if (why.StartsWith("Nothing was imported: ", StringComparison.Ordinal)) why = why["Nothing was imported: ".Length..];
                        bool unreadSaid = false;
                    if (why.StartsWith("This isn't a progress file: ", StringComparison.Ordinal))
                    {
                        var rest = why["This isn't a progress file: ".Length..];
                        why = rest.StartsWith("it ", StringComparison.Ordinal) ? "its backup " + rest[3..] : "its backup: " + rest;
                        unreadSaid = true;
                    }
                        if (why.StartsWith("This progress file is damaged: ", StringComparison.Ordinal)) why = "its backup is damaged: " + why["This progress file is damaged: ".Length..].Replace(", so nothing was imported", "");
                        else if (ex is InvalidDataException) why = "a file in its backup is damaged";
                        if (damaged && path != null) why += $" (runs/{backup})";
                        said.Add($"An import or restore was cut off before it finished, and putting back what was there didn't work ({why}). " +
                                 (readable ? $"runs/{backup} holds it: Import progress… with that file puts it back. "
                                  : path != null && File.Exists(path) && !damaged ? (unreadSaid ? $"That backup is runs/{backup}. " : $"Its backup, runs/{backup}, can't be read. ")
                                  : "") +
                                 (newest != null ? $"The newest backup, runs/{Rel(runs, newest)}, was most likely made just before it: Import progress… with that file puts it back. " : "") +
                                 (HasFiles(Path.Combine(kept, "old")) ? $"What the import had moved aside is in runs/{Rel(runs, kept)}/old." : ""));
                    }
                }
                else
                {
                    held.Dispose();
                    if (File.Exists(Path.Combine(stage, StoppedMark)) || HasFiles(Path.Combine(stage, "old")))
                        KeepStage(runs, stage, now); // set aside by an import that stopped, or a recovery cut off: kept, not applied
                    else
                        try { Directory.Delete(stage, recursive: true); } catch { }
                }
            }
            catch (Exception ex)
            {
                failed = true;
                held.Dispose();
                said.Add($"Checking an import that was cut off failed ({Masked(ex.Message).TrimEnd('.')}). What it had set aside is in runs/{BackupFolder}/"
                         + (Directory.Exists(stage) ? $" or in runs/{Rel(runs, stage)}/." : "."));
            }
            held.Dispose();
        }
        return said.Count == 0 ? null : (string.Join(" ", said), failed);
    }

    static string? NewestBackup(string runs)
    {
        var dir = Path.Combine(runs, BackupFolder);
        // The newest only: the one before it is from an earlier import, and would undo that one too.
        return Directory.Exists(dir) && Directory.GetFiles(dir, "before-*.zip").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() is { } newest
               && Readable(newest) ? newest : null;
    }

    /// <summary>A backup that opens and reads: only such a file is offered as the way back.</summary>
    static bool Readable(string path)
    {
        try { using var zip = Open(path); InspectChecked(zip); return true; }
        catch (Exception ex) when (ex is ArchiveException or IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { return false; }
    }

    /// <summary>A recovered stage's clean-up. The mark goes first: while another program holds it, the stage stays
    /// whole, with the file that says it was recovered, so the next start only tries this again. Deleting the
    /// folder could take that file and leave the mark.</summary>
    static void ClearRecovered(string stage, string mark)
    {
        foreach (var m in new[] { mark, Path.Combine(stage, StoppedMark) })
            if (File.Exists(m)) try { File.SetAttributes(m, FileAttributes.Normal); File.Delete(m); } catch { }
        if (File.Exists(mark) || File.Exists(Path.Combine(stage, StoppedMark))) return;
        try { Directory.Delete(stage, recursive: true); } catch { }
    }

    static bool HasFiles(string dir) => Directory.Exists(dir) && Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any();

    /// <summary>The mark, on the disk before any file moves: written whole to a temporary file, then put in place.</summary>
    static void WriteMark(string path, string backup)
    {
        var tmp = path + ".tmp";
        using (var f = File.Create(tmp))
        {
            JsonSerializer.Serialize(f, new JsonObject { ["backup"] = backup });
            f.Flush(flushToDisk: true);
        }
        File.Move(tmp, path);
    }

    /// <summary>Moves a stage out of runs/ into backups/, where nothing applies it; returns where it is now.</summary>
    static string KeepStage(string runs, string stage, DateTime now)
    {
        var to = Path.Combine(runs, BackupFolder, $"stopped-import-{now:yyyyMMdd-HHmmss}");
        for (int i = 2; Directory.Exists(to); i++) to = Path.Combine(runs, BackupFolder, $"stopped-import-{now:yyyyMMdd-HHmmss}-{i}");
        try
        {
            Directory.CreateDirectory(Path.Combine(runs, BackupFolder));
            Directory.Move(stage, to);
            return to;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return stage; }
    }

    /// <summary>An undo also takes away the folders the import made, once nothing else is in them.</summary>
    static void RemoveFolders(string runs, UndoPlan? undo)
    {
        foreach (var dir in (undo?.Folders ?? []).OrderByDescending(d => d.Length))
        {
            var path = Path.Combine(runs, dir.Replace('/', Path.DirectorySeparatorChar));
            try { if (Directory.Exists(path) && !Directory.EnumerateFileSystemEntries(path).Any()) Directory.Delete(path); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>False when either can't be read: the move that follows says which file, and what to close.</summary>
    static bool SameBytes(string a, string b)
    {
        try { return SameBytesOrThrow(a, b); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    static bool SameBytesOrThrow(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var sa = File.OpenRead(a);
        using var sb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var x = new byte[81920];
        var y = new byte[81920];
        while (true)
        {
            int n = sa.ReadAtLeast(x, x.Length, throwOnEndOfStream: false);
            int m = sb.ReadAtLeast(y, y.Length, throwOnEndOfStream: false);
            if (n != m || !x.AsSpan(0, n).SequenceEqual(y.AsSpan(0, m))) return false;
            if (n == 0) return true;
        }
    }

    /// <summary>The disk holding runs/ needs room for the file unpacked once, and some to spare.</summary>
    static void CheckRoom(string runs, long bytes, string needs = "the file unpacks to")
    {
        long free;
        try { free = new DriveInfo(Path.GetFullPath(runs)).AvailableFreeSpace; }
        catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException) { return; }
        if (free < bytes + (256L << 20))
            throw new ArchiveException($"Nothing was imported: {needs} {Mb(bytes)}, and the disk holding runs/ has {Mb(free)} free.");
    }

    static string Mb(long bytes) => bytes < 1 << 20 ? $"{Math.Max(1, bytes >> 10):N0} KB" : $"{bytes / 1048576.0:N0} MB";

    static string BackupPath(string runs, string what, DateTime now)
    {
        var path = Path.Combine(runs, BackupFolder, $"{what}-{now:yyyyMMdd-HHmmss}.zip");
        for (int i = 2; File.Exists(path); i++) path = Path.Combine(runs, BackupFolder, $"{what}-{now:yyyyMMdd-HHmmss}-{i}.zip");
        return path;
    }

    /// <summary>A backup: the files about to be replaced or removed, as they are now, and what the import adds, so that
    /// importing the backup removes it again.</summary>
    /// <returns>Where it was written: the next free name if another window took this one meanwhile.</returns>
    static string WriteBackup(string path, string runs, IReadOnlyList<string> keep, IReadOnlyList<string> remove, IReadOnlyList<string> folders, DateTime now, string before, string? cut = null)
    {
        var items = keep.Select(n =>
        {
            var f = Path.Combine(runs, n.Replace('/', Path.DirectorySeparatorChar));
            return new Item(n, f, new FileInfo(f).Length);
        }).ToList();
        var manifest = Manifest(items, now.ToUniversalTime());
        manifest["kind"] = "backup";
        manifest["before"] = before;
        manifest["remove"] = new JsonArray(remove.Select(n => (JsonNode)n).ToArray());
        manifest["removeFolders"] = new JsonArray(folders.Select(n => (JsonNode)n).ToArray());
        if (cut != null) manifest["cut"] = cut;
        return WriteTo(path, s => Write(items, s, manifest, scan: null), overwrite: false);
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
    /// its runs lived elsewhere. Each is found by its last two parts (step and time) in this lab's folder, in the file
    /// (<paramref name="fresh"/>) or already here, and named as this machine names it under <paramref name="runs"/>.
    /// </summary>
    static void FixRunDirs(string notebook, string fresh, string runs, string lab)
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
            // A run folder is runs/<lab>/<step>/<time>: the file's copy goes in this lab's folder here.
            var here = Path.Combine(runs, lab, tail[^2], tail[^1]);
            if (!Directory.Exists(Path.Combine(fresh, lab, tail[^2], tail[^1])) && !Directory.Exists(here)) continue;
            var name = Paths.RunDirArg(here);
            if (name == stored) continue;
            r[key] = name;
            changed = true;
        }
        if (changed) File.WriteAllText(notebook, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }
}
