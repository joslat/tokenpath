using System.Text;
using System.Text.RegularExpressions;

namespace InferenceLabs;

public enum TokKind { Command, Word, Flag, Operator }

/// <summary>A piece of a command as shown in a chip. A flag and its value travel together.</summary>
public sealed record Chip(TokKind Kind, string Raw, string? ValueRaw = null)
{
    public bool HasParam => Raw.Contains("{{") || (ValueRaw?.Contains("{{") ?? false);
}

/// <summary>A small shell-ish tokenizer: enough to explain the commands in the labs, not a bash parser.</summary>
public static class CommandTokenizer
{
    static readonly HashSet<string> Operators = new() { "&&", "||", "|", ";", "&", ">", ">>" };

    // Flags that never take a value (so the next word is not paired with them).
    static readonly HashSet<string> Valueless = new()
    {
        "--streaming", "--network-latency-automatic", "--no-server-metrics", "--no-gpu-telemetry",
        "--show-trace-timing", "--version", "--help", "-sS", "-LsSf", "-s", "-S", "-L", "-f", "-v",
        "--no-enable-prefix-caching", "--apply-chat-template", "--quiet",
    };

    public static List<List<Chip>> Tokenize(string command)
    {
        var lines = new List<List<Chip>>();
        var text = Regex.Replace(command.Replace("\r\n", "\n"), @"\\\n\s*", " ");
        foreach (var line in text.Split('\n'))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            var words = SplitWords(line);
            var chips = new List<Chip>();
            bool expectCommand = true;
            for (int i = 0; i < words.Count; i++)
            {
                var w = words[i];
                if (Operators.Contains(w)) { chips.Add(new Chip(TokKind.Operator, w)); expectCommand = true; continue; }
                if (expectCommand && !w.StartsWith('-') && !IsAssignment(w)) { chips.Add(new Chip(TokKind.Command, w)); expectCommand = false; continue; }
                if (IsAssignment(w) && expectCommand) { chips.Add(new Chip(TokKind.Word, w)); continue; }
                expectCommand = false;
                if (w.StartsWith('-') && w.Length > 1 && !Valueless.Contains(w))
                {
                    var eq = w.IndexOf('=');
                    if (w.StartsWith("--") && eq > 2) { chips.Add(new Chip(TokKind.Flag, w[..eq], w[(eq + 1)..])); continue; }
                    if (i + 1 < words.Count && !words[i + 1].StartsWith('-') && !Operators.Contains(words[i + 1]))
                    {
                        chips.Add(new Chip(TokKind.Flag, w, words[i + 1]));
                        i++;
                        continue;
                    }
                }
                chips.Add(new Chip(w.StartsWith('-') ? TokKind.Flag : TokKind.Word, w));
            }
            lines.Add(chips);
        }
        return lines;
    }

    static bool IsAssignment(string w) => Regex.IsMatch(w, @"^[A-Za-z_][A-Za-z0-9_]*=");

    /// <summary>Split on whitespace outside quotes; keep the quotes in the word. Split a trailing ';'.</summary>
    static List<string> SplitWords(string line)
    {
        var words = new List<string>();
        var sb = new StringBuilder();
        char quote = '\0';
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quote != '\0')
            {
                sb.Append(c);
                if (c == quote && (quote == '\'' || line[i - 1] != '\\')) quote = '\0';
                continue;
            }
            if (c == '\'' || c == '"') { quote = c; sb.Append(c); continue; }
            if (char.IsWhiteSpace(c)) { Flush(); continue; }
            sb.Append(c);
        }
        Flush();
        return words;

        void Flush()
        {
            if (sb.Length == 0) return;
            var w = sb.ToString();
            sb.Clear();
            if (w.Length > 1 && w.EndsWith(';') && !w.EndsWith("\\;")) { words.Add(w[..^1]); words.Add(";"); }
            else words.Add(w);
        }
    }
}

/// <summary>Finds the explanation for a chip: step annotations first, then the glossary.</summary>
public static class Explainer
{
    public static (string title, string text) Explain(Chip chip, StepDef step, Glossary g, Func<string, string> expand, IReadOnlyDictionary<string, ParamDef> pars)
    {
        string disp = expand(chip.Raw);
        string? dispVal = chip.ValueRaw != null ? expand(chip.ValueRaw) : null;
        string title = dispVal != null ? $"{disp} {dispVal}" : disp;
        var parts = new List<string>();

        string? Ann(params string?[] keys)
        {
            foreach (var k in keys)
                if (k != null && step.Annotations.TryGetValue(k, out var a)) return a;
            return null;
        }

        switch (chip.Kind)
        {
            case TokKind.Flag:
                if (g.Flags.TryGetValue(chip.Raw, out var f)) parts.Add(f);
                if (Ann(chip.ValueRaw != null ? $"{chip.Raw} {chip.ValueRaw}" : null, dispVal != null ? $"{disp} {dispVal}" : null, chip.Raw) is string a1)
                    parts.Add("Here: " + a1);
                if (chip.ValueRaw != null && ParamNote(chip.ValueRaw, pars) is string pn) parts.Add(pn);
                break;
            case TokKind.Operator:
                if (g.Words.TryGetValue(chip.Raw, out var op)) parts.Add(op);
                break;
            default:
                if (Ann(chip.Raw, disp) is string a2) parts.Add(a2);
                else if (g.Words.TryGetValue(chip.Raw, out var w) || g.Words.TryGetValue(disp, out w)) parts.Add(w);
                else if (g.Flags.TryGetValue(chip.Raw, out var sub)) parts.Add(sub);
                else if (ParamNote(chip.Raw, pars) is string pn2) parts.Add(pn2);
                else parts.Add(Guess(disp));
                break;
        }
        if (parts.Count == 0) parts.Add(Guess(dispVal ?? disp));
        return (title, string.Join("\n\n", parts));
    }

    static string? ParamNote(string raw, IReadOnlyDictionary<string, ParamDef> pars)
    {
        var m = Regex.Match(raw, @"\{\{(\w+)\}\}");
        if (!m.Success) return null;
        var id = m.Groups[1].Value;
        if (id == "run_dir") return "This run's own results folder, runs/<lab>/<step>/<time>. The app creates it, and reads AIPerf's JSON from it afterwards for the checks and the report.";
        return pars.TryGetValue(id, out var p)
            ? $"Comes from the lab parameter \"{p.Label}\" at the top of the page. {p.Help}"
            : null;
    }

    static string Guess(string s)
    {
        if (s.StartsWith("http")) return "An address.";
        if (s.StartsWith("'") || s.StartsWith("\"")) return "A quoted argument, passed to the command as one piece.";
        if (s.Contains('/') || s.StartsWith("~")) return "A path.";
        if (Regex.IsMatch(s, @"^\d+(\.\d+)?$")) return "A number.";
        return "An argument to the command.";
    }
}
