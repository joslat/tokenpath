using System.Text.Json;

namespace InferenceLabs;

public sealed class RunRecord
{
    public string StepId { get; set; } = "";
    /// <summary>Relative to the repo root, or absolute as the labs' shell sees it (/mnt/c/... in WSL).</summary>
    public string RunDir { get; set; } = "";
    public DateTime StartedUtc { get; set; }
    public double Seconds { get; set; }
    public int ExitCode { get; set; }

    /// <summary>A step exits with this code when it decides not to run on this machine (say, a NIM on a driver that's too
    /// old): it isn't a failure, and it counts as done for its station, but it isn't a successful run either.</summary>
    public const int SkipExit = 86;
    [System.Text.Json.Serialization.JsonIgnore] public bool Skipped => ExitCode == SkipExit;
    public int Requests { get; set; }
    /// <summary>You pressed Stop: not a failure of the step.</summary>
    public bool Stopped { get; set; }
    public string Kind { get; set; } = "";
    public string Model { get; set; } = "";
    /// <summary>A server step's stop: when its server stopped (Stop server, its own exit, or the app closing), so a
    /// measurement is credited to a server that was running when it started. Null while it runs, for other steps, and
    /// in runs recorded before this was kept (or when the app was killed): such a server counts as possibly running
    /// until the next of its lab's servers started (see LabContext.AnsweredBy).</summary>
    public DateTime? EndedUtc { get; set; }
    /// <summary>The lab's parameter values when the step ran, so a report quotes what ran, not today's values
    /// (a card found later can change a planned value). Null in runs recorded before this was kept.</summary>
    public Dictionary<string, string>? Params { get; set; }
}

/// <summary>
/// Your lab notebook: predictions, gap notes, parameter values, edited commands and every run.
/// Saved as runs/&lt;lab&gt;/notebook.json, next to the run folders it points at.
/// </summary>
public sealed class Notebook
{
    public Dictionary<string, string> Predictions { get; set; } = new();
    public Dictionary<string, string> Gaps { get; set; } = new();
    public Dictionary<string, string> Params { get; set; } = new();
    public Dictionary<string, string> Commands { get; set; } = new();
    public List<RunRecord> Runs { get; set; } = new();
    public bool Strict { get; set; } = true;
    /// <summary>Stations you marked done by hand, by section title. A station also counts as done once its steps have run.</summary>
    public Dictionary<string, bool> Stations { get; set; } = new();
    /// <summary>Your explain-it-back answers, by question id (r1, r2, r3).</summary>
    public Dictionary<string, string> Recall { get; set; } = new();
    /// <summary>You opened the report, after answering or by choosing to skip the questions.</summary>
    public bool ReportOpened { get; set; }
    /// <summary>How many of the lab's steps had run when you skipped the questions (-1: you didn't skip). Skipping
    /// before the lab was finished asks once more when it is.</summary>
    public int RecallSkippedAt { get; set; } = -1;

    /// <summary>The lab's steps that count for progress: not optional, and not the keys dialog.</summary>
    public static IEnumerable<StepDef> Counted(LabDef lab) => lab.AllSteps.Where(s => !s.Optional && s.Kind != "keys");

    /// <summary>How many of the lab's counted steps have run (or were skipped here), out of how many.</summary>
    public (int done, int total) Progress(LabDef lab)
    {
        var counted = Counted(lab).ToList();
        return (counted.Count(s => Done(lab, s)), counted.Count);
    }

    /// <summary>A step has run. A server counts once it was recorded ready, or once a step that needs it ran
    /// (notebooks from before servers were recorded only show the steps that used them). In a lab of stations, a
    /// station you marked done counts for all its steps, so the route agrees with the station headers.</summary>
    public bool Done(LabDef lab, StepDef s) =>
        Settled(s.Id)
        || (s.Kind == "service" && lab.AllSteps.Any(t => t.Target == s.Id && Settled(t.Id)))
        || lab.Sections.Any(sec => sec.IsStation && sec.Steps.Contains(s) && Stations.GetValueOrDefault(sec.Title));

    /// <summary>A step ran and failed, and hasn't succeeded since.</summary>
    public bool Failed(string stepId) => !Settled(stepId) && Runs.Any(r => r.StepId == stepId && r.ExitCode != 0 && !r.Stopped);

    public bool Stopped(string stepId) => !Settled(stepId) && !Failed(stepId) && Runs.Any(r => r.StepId == stepId && r.Stopped);

    /// <summary>When the step last succeeded (or was skipped on this machine), in UTC.</summary>
    public DateTime? LastSuccess(string stepId) =>
        Runs.Where(r => r.StepId == stepId && (r.ExitCode == 0 || r.Skipped)).Select(r => (DateTime?)r.StartedUtc.AddSeconds(r.Seconds)).Max();

    string _file = "";

    public static Notebook Load(string labId)
    {
        var file = Path.Combine(Paths.Runs, labId, "notebook.json");
        Notebook nb;
        try
        {
            nb = File.Exists(file)
                ? JsonSerializer.Deserialize<Notebook>(File.ReadAllText(file), ContentLoader.Json) ?? new Notebook()
                : new Notebook();
        }
        catch (Exception)
        {
            // A damaged notebook should not stop the app; keep a copy and start fresh.
            try { File.Copy(file, file + ".broken", overwrite: true); } catch { }
            nb = new Notebook();
        }
        nb._file = file;
        return nb;
    }

    /// <summary>Set by a headless snapshot that runs nothing: looking at a lab must never rewrite its notebook.</summary>
    public static bool ReadOnly { get; set; }

    bool _retired;

    /// <summary>An import replaced this lab's notebook on disk: this copy, still held by the page it was open in,
    /// never writes again.</summary>
    public void Retire() => _retired = true;

    public void Save()
    {
        if (ReadOnly || _retired) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
            var tmp = _file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, _file, overwrite: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public RunRecord? Latest(string stepId, bool okOnly = true) =>
        Runs.Where(r => r.StepId == stepId && (!okOnly || r.ExitCode == 0))
            .OrderByDescending(r => r.StartedUtc)
            .FirstOrDefault();

    /// <summary>The step ran successfully, or decided it isn't needed here.</summary>
    public bool Settled(string stepId) => Runs.Any(r => r.StepId == stepId && (r.ExitCode == 0 || r.Skipped));

    public RunRecord? First(string stepId) =>
        Runs.Where(r => r.StepId == stepId && r.ExitCode == 0).OrderBy(r => r.StartedUtc).FirstOrDefault();
}
