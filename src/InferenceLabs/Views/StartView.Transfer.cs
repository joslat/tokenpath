using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;

namespace InferenceLabs;

/// <summary>
/// Start here's "Moving to another machine?" line: your progress exported to one file, and imported from one, with
/// what an import would replace shown before anything changes.
/// </summary>
public sealed partial class StartView
{
    string? _transferNote;
    bool _transferBad, _transferBusy;
    PendingImport? _pending;
    /// <summary>The backup the last import or restore made: opening it undoes that.</summary>
    string? _undo;

    /// <param name="Temp">The file was copied to a temporary one to be read, and is deleted afterwards.</param>
    sealed record PendingImport(string File, string Shown, ProgressArchive.Preview Preview, bool Temp);

    static readonly FilePickerFileType ProgressFile = new("Tokenpath progress") { Patterns = ["*.zip"] };

    Control Transfer()
    {
        if (_pending is { } p) return ImportCard(p);
        var row = new WrapPanel { Orientation = Orientation.Horizontal };
        row.Children.Add(Ui.T("Moving to another machine?", 13, Skin.Dim, wrap: false).Also(t =>
        {
            t.VerticalAlignment = VerticalAlignment.Center;
            t.Margin = new Thickness(0, 0, 10, 0);
        }));
        var export = Small(Ui.Btn(_transferBusy ? "Working…" : "Export progress…", Export));
        ToolTip.SetTip(export, "Your notebooks, answers and runs (with their console and server logs, which can show this machine's " +
                               "paths and user name), the Calculator's state and Observe's recordings, in one .zip. Setup's results, " +
                               "the card you picked, the app's error log and your keys stay on this machine.");
        var import = Small(Ui.Btn("Import progress…", Import));
        ToolTip.SetTip(import, "Read a progress file. It shows what it would replace before anything changes, and saves that first " +
                               "in runs/backups/. A backup from there, imported, undoes the import that made it.");
        export.IsEnabled = import.IsEnabled = !_transferBusy;
        row.Children.Add(export);
        row.Children.Add(import);
        var box = Ui.V(6, row);
        bool canUndo = _undo is { } b && File.Exists(b);   // also beside an error that left everything as it was
        if (_transferNote != null || canUndo)
        {
            var line = new WrapPanel { Orientation = Orientation.Horizontal };
            if (_transferNote is { } note)
                line.Children.Add(Wide(Ui.T(note, 13, _transferBad ? Skin.CriticalText : Skin.GoodText), 900).Also(t => t.VerticalAlignment = VerticalAlignment.Center));
            if (canUndo && _undo is { } backup)
            {
                var undo = Small(Ui.Btn("Undo…", () => _ = PreviewImport(backup, "the backup " + Path.GetFileName(backup))));
                undo.Margin = new Thickness(_transferNote == null ? 0 : 10, 0, 0, 0);
                undo.IsEnabled = !_transferBusy;
                ToolTip.SetTip(undo, "Shows what it would put back and remove, before anything changes.");
                line.Children.Add(undo);
            }
            box.Children.Add(line);
        }
        return Ui.Tour(box, "TourStartTransfer");
    }

    static Button Small(Button b)
    {
        b.FontSize = 13;
        b.MinHeight = 30;
        b.Padding = new Thickness(12, 4);
        b.Margin = new Thickness(0, 0, 8, 0);
        return b;
    }

    void Note(string? text, bool bad)
    {
        _transferNote = text;
        _transferBad = bad;
        Changed();
    }

    void Busy(bool on)
    {
        _transferBusy = on;
        Changed();
    }

    /// <summary>Why an import must wait, or null: a running step writes to its notebook.</summary>
    string? Running() =>
        _app.RunningSteps().FirstOrDefault() is ({ } lab, { } step)
            ? $"Stop the steps that are running first (Lab {lab.Lab.Number}: {step.Title}). An import replaces notebooks, and a running step writes to its own."
            : null;

    static string Count(int n, string one) => n == 1 ? $"1 {one}" : $"{n:N0} {one}s";

    async void Export()
    {
        if (_transferBusy || Notebook.ReadOnly) return;
        _app.SaveOpenPages?.Invoke();
        var items = ProgressArchive.Collect(Paths.Runs);
        if (items.Count == 0)
        {
            Note("Nothing to export yet: your progress starts with your first prediction, answer or run.", false);
            return;
        }
        Busy(true);
        try
        {
            if (ProgressArchive.Untravelled(items) is { } name)
            {
                Note(ProgressArchive.NameMessage(name), true);
                return;
            }
            if (await Task.Run(() => ProgressArchive.FindKey(items)) is { } hit)
            {
                Note(ProgressArchive.KeyMessage(hit), true);
                return;
            }
            if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
            var file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export your progress",
                SuggestedFileName = $"tokenpath-progress-{DateTime.Now:yyyy-MM-dd}.zip",
                DefaultExtension = "zip",
                FileTypeChoices = [ProgressFile],
            });
            if (file == null) return;
            if (file.TryGetLocalPath() is { } local)
            {
                // Inside runs/, the next export would carry this one too.
                if (IsInside(local, Paths.Runs))
                {
                    Note("Not exported: pick a folder outside the runs folder, which the export reads.", true);
                    return;
                }
                await Task.Run(() => ProgressArchive.WriteTo(items, local));
            }
            else
            {
                // Written whole first: the check for keys runs as it is written, and a key found leaves nothing there.
                var temp = Path.Combine(Path.GetTempPath(), "tokenpath-export-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
                try
                {
                    await Task.Run(() => ProgressArchive.WriteTo(items, temp));
                    await using var s = await file.OpenWriteAsync();
                    if (s.CanSeek) s.SetLength(0);
                    await using var src = File.OpenRead(temp);
                    await src.CopyToAsync(s);
                }
                finally { try { File.Delete(temp); } catch { } }
            }
            int labs = items.Select(i => i.Name.Split('/')[0]).Where(t => t.StartsWith("lab", StringComparison.Ordinal)).Distinct().Count();
            Note($"Exported {Count(labs, "lab")} ({Count(items.Count, "file")}, {Mb(items.Sum(i => i.Bytes))}) to {file.Name}. " +
                 "On the other machine: Start here → Import progress….", false);
        }
        catch (ProgressArchive.ArchiveException ex) { Note(ex.Message, true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Note("Not exported: " + ex.Message, true); }
        finally { Busy(false); }
    }

    static bool IsInside(string path, string folder)
    {
        var f = Path.GetFullPath(folder).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        return Path.GetFullPath(path).StartsWith(f, cmp);
    }

    static string Mb(long bytes) => bytes < 1 << 20 ? $"{Math.Max(1, bytes >> 10):N0} KB" : $"{bytes / 1048576.0:0.#} MB";

    async void Import()
    {
        if (_transferBusy || Notebook.ReadOnly) return;
        if (Running() is { } why) { Note(why, true); return; }
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage) return;
        var files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import your progress",
            AllowMultiple = false,
            FileTypeFilter = [ProgressFile],
        });
        if (files.Count == 0) return;
        var picked = files[0];
        if (picked.TryGetLocalPath() is { } local) { await PreviewImport(local, picked.Name); return; }
        // Not a file on this machine's disk (a portal or a phone's storage): read through a temporary copy.
        var temp = Path.Combine(Path.GetTempPath(), "tokenpath-import-" + Guid.NewGuid().ToString("N")[..8] + ".zip");
        try
        {
            await using var src = await picked.OpenReadAsync();
            await using var dst = File.Create(temp);
            await src.CopyToAsync(dst);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch { }
            Note("Can't read that file: " + ex.Message, true);
            return;
        }
        await PreviewImport(temp, picked.Name, temp: true);
    }

    /// <summary>
    /// What Import progress… does once a file is picked: reads and checks it, then shows what it would change, or why
    /// it can't be imported. Nothing changes until Import is pressed. <paramref name="temp"/>: a copy, deleted when done.
    /// </summary>
    public async Task PreviewImport(string path, string shown, bool temp = false)
    {
        Busy(true);
        try
        {
            // A backup is taken for one only in runs/backups/: restoring one removes files.
            var preview = await Task.Run(() => ProgressArchive.Inspect(path, Paths.Runs));
            if (_pending is { } old && old.File != path) Forget(old);
            _pending = new PendingImport(path, shown, preview, temp);
            temp = false; // kept until the import is done or cancelled
            _transferNote = null;
        }
        catch (ProgressArchive.ArchiveException ex) { _transferNote = ex.Message; _transferBad = true; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { _transferNote = "Can't read that file: " + ex.Message; _transferBad = true; }
        finally
        {
            if (temp) try { File.Delete(path); } catch { }
            Busy(false);
        }
    }

    Control ImportCard(PendingImport p)
    {
        var list = Ui.V(3);
        void Line(string s, IBrush? ink = null) => list.Children.Add(Ui.T("• " + s, 13.5, ink ?? Skin.Soft));
        bool undo = p.Preview.Undo != null;
        // A backup made before a restore redoes the import that restore undid; one a recovery made holds an import cut off.
        bool redo = p.Preview.Undo?.Before == "restore";
        bool cut = p.Preview.Undo?.Before == "recovery";
        // What was cut off: an import (or redo), or an undo, which a recovery's backup records.
        string op = p.Preview.Undo?.Cut == "restore" ? "undo" : "import";
        string then = redo ? "after that import" : cut ? $"when that {op} was cut off" : "before that import";
        var edited = new List<string>();
        foreach (var id in p.Preview.Labs.OrderBy(id => Lab(id)?.Number ?? int.MaxValue).ThenBy(id => id, StringComparer.Ordinal))
        {
            var lab = Lab(id);
            if (lab == null) { Line($"{id}: not a lab in this copy of Tokenpath; its files go to runs/{id}"); continue; }
            var name = $"Lab {lab.Number}: {lab.Title}";
            p.Preview.Notebooks.TryGetValue(id, out var nb);
            if (undo) Line(nb != null ? $"{name}: its notebook as it was {then}." : $"{name}: files as they were {then}.");
            else if (nb != null && lab.IsReady)
            {
                var (fd, ft) = nb.Progress(lab);
                var (hd, _) = Route.Progress(_app, lab);
                // The notebook is the lab's record: the runs here stay on disk, but the lab shows the file's.
                Line($"{name}: {fd} of {ft} steps done in the file, {hd} here. The lab takes the file's notebook and runs; the runs here stay on disk but leave its record.");
                if (fd < hd) Line($"The file has less of Lab {lab.Number} done than this machine.", Skin.CriticalText);
            }
            else if (nb != null) Line($"{name}: the file's notebook replaces this one.");
            else Line($"{name}: runs only, added. The notebook here stays.");
            if (nb != null && nb.Commands.Count + nb.Params.Count > 0) edited.Add($"Lab {lab.Number}: {nb.Commands.Count + nb.Params.Count}");
        }
        if (p.Preview.Calculator) Line(undo ? "The Calculator's last workload and recall: back as they were." : "The Calculator's last workload and recall: the file's replace these.");
        if (p.Preview.Recordings > 0) Line($"{Count(p.Preview.Recordings, "Observe recording")}: {(undo ? "back as they were" : "added")}.");
        string who = redo ? "restore" : cut ? "recovery" : "import";
        if (p.Preview.Undo is { Remove.Count: > 0 } u)
        {
            // A lab whose notebook goes: what was done in it since goes too, so it is named.
            foreach (var id in u.Remove.Where(n => n.EndsWith("/notebook.json", StringComparison.Ordinal) && n.Count(ch => ch == '/') == 1)
                                       .Select(n => n[..n.IndexOf('/')]).Where(id => !p.Preview.Labs.Contains(id)))
                Line(Lab(id) is { } l ? $"Lab {l.Number}: {l.Title}: its notebook, which that {who} added, is removed." : $"{id}: its notebook, which that {who} added, is removed.");
            Line($"{Count(u.Remove.Count, "file")} that {who} added: removed.");
        }
        if (edited.Count > 0)
            Line($"Commands and values edited by hand come too ({string.Join(", ", edited)}). They go into what runs in Ubuntu when you press Run, so import only a file you trust.", Skin.Dim);

        var made = p.Preview.Created is { } c ? $", made {c.ToLocalTime().ToString("d MMM yyyy, HH:mm", CultureInfo.InvariantCulture)}" : "";
        string verb = redo ? "Redo" : undo ? "Restore" : "Import";
        var go = Small(Ui.Btn(_transferBusy ? (redo ? "Redoing…" : undo ? "Restoring…" : "Importing…") : verb, () => DoImport(p), "nv"));
        // Cancel keeps Undo… on offer: the backup it opened is still there.
        var cancel = Small(Ui.Btn("Cancel", () => { Forget(p); _pending = null; Note(null, false); }));
        go.IsEnabled = cancel.IsEnabled = !_transferBusy;
        var body = Ui.V(10,
            Ui.T(redo ? $"Redo the import ({p.Shown}{made})?" : undo ? $"Restore {p.Shown}{made}?" : $"Import {p.Shown}{made}?", 15, Skin.Ink, FontWeight.SemiBold),
            list,
            Wide(Ui.T(redo
                ? "It puts back what the import brought and removes what the restore added: what you did in those labs since is replaced too. What's here now is saved first, in runs/backups/."
                : cut
                ? $"It puts back the files as that {op} had left them when it was cut off, and removes what the recovery added: what you did in those labs since is replaced too. What's here now is saved first, in runs/backups/."
                : undo
                ? "It puts back what that import replaced and removes what it added: what you did in those labs since is replaced too. What's here now is saved first, in runs/backups/."
                : "Labs the file doesn't hold stay as they are. What this replaces is saved first, in runs/backups/, and Undo puts it back.", 13, Skin.Dim), 900),
            new WrapPanel { Orientation = Orientation.Horizontal, Children = { go, cancel } });
        if (_transferNote is { } note) body.Children.Add(Wide(Ui.T(note, 13, _transferBad ? Skin.CriticalText : Skin.GoodText), 900));
        return Ui.Tour(Ui.Card(body, 14, Skin.CardHi), "TourStartTransfer");
    }

    /// <summary>The window was asked to close while an import runs: it closes when the import ends.</summary>
    public void ClosingAfterImport()
    {
        _transferNote = "Tokenpath closes when the import ends.";
        _transferBad = false;
        Changed();
    }

    static void Forget(PendingImport p)
    {
        if (p.Temp) try { File.Delete(p.File); } catch { }
    }

    async void DoImport(PendingImport p)
    {
        if (_transferBusy) return;
        if (Running() is { } why) { Note(why, true); return; }
        _app.SaveOpenPages?.Invoke();
        Busy(true);
        // Until it ends no other page opens and the window waits to close: a page opened now would hold the old files.
        _app.Importing = true;
        try
        {
            var r = await Task.Run(() => ProgressArchive.Import(p.File, Paths.Runs));
            _pending = null;
            Forget(p);
            _app.ProgressImported?.Invoke();
            var labs = r.Labs.Count > 0 ? Count(r.Labs.Count, "lab") + ", " : "";
            _transferNote = r.Files + r.Removed == 0
                ? "Nothing changed: " + (r.Restored ? "what that backup holds is what's here now." : "every file in it is already here, as it is in the file.")
                : r.Restored
                ? $"Restored {Count(r.Files, "file")}" + (r.Removed > 0 ? $" and removed {Count(r.Removed, "file")} the {(r.Undid == "restore" ? "restore" : r.Undid == "recovery" ? "recovery" : "import")} had added." : ".")
                : $"Imported {labs}{Count(r.Files, "file")}.";
            _transferBad = false;
            // Nothing changed: the backup that undoes the last change is still the one to offer.
            if (r.Backup != null) _undo = r.Backup;
        }
        catch (ProgressArchive.ArchiveException ex)
        {
            _pending = null;
            Forget(p);
            if (ex.Changed) _app.ProgressImported?.Invoke();
            _transferNote = ex.Message;
            _transferBad = true;
            // Put back as it was: the last Undo… still does what it says. Changed part-way: it may not.
            if (ex.Changed) _undo = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _transferNote = "Nothing was imported: " + ex.Message;
            _transferBad = true;
        }
        finally
        {
            _app.Importing = false;
            Busy(false);
        }
    }
}
