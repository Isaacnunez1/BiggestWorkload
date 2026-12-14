using System.Text.RegularExpressions;

namespace Noctera.Core.Snapshots;

/// <summary>
/// What to call each window of an app when several are open, so the person can tell which file is which.
/// Rhino opens each file in its own copy of the program, and its title can put the file before or after the product
/// ("Chair.3dm (36 MB) - Rhino 8 Commercial - Top", "Rhino 9 Commercial - Chair.3dm") or leave it out.
/// </summary>
public static class WindowLabels
{
    private static readonly Regex Pieces = new(@" - | — | – |\[|\]|\|", RegexOptions.Compiled);
    // Parts of a title that are never the file: the product, its edition, the viewport.
    private static readonly Regex NotAFile = new(
        @"^(rhino(ceros)?( \d+)?( (commercial|evaluation|educational|edu|wip|beta|trial|for mac))*|commercial|evaluation|educational|wip|beta|perspective|top|bottom|front|back|left|right|parallel|two-point perspective|plan|elevation)$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Size = new(@"\s*\(\d[\d.,]*\s*[KMGT]?B\)\s*$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>
    /// The label for one window. <paramref name="docs"/> are the files the Rhino plug-in says this copy has open
    /// (full paths, or names of models never saved), and are trusted over the title. <paramref name="commandLine"/> is how
    /// the program was started: a Rhino opened by double-clicking a file has that file's path in it, which is used when
    /// the title doesn't name one.
    /// </summary>
    public static string For(string? title, string app, IReadOnlyList<string>? docs = null, string? commandLine = null)
    {
        if (docs is { Count: > 0 })
            return Short(string.Join(", ", docs.Select(d => Untitled(OpenFiles.FileName(d)))));
        if (!string.IsNullOrWhiteSpace(title))
        {
            if (OpenFiles.Named(title) is { Count: > 0 } named)
                return Short(string.Join(", ", named.Select(OpenFiles.FileName)));
            if (Candidates(title, app).FirstOrDefault() is { } part) return Short(Untitled(part));
        }
        if (!string.IsNullOrWhiteSpace(commandLine) && OpenFiles.Named(commandLine).Where(OpenFiles.IsFull).ToList() is { Count: > 0 } started)
            return Short(string.Join(", ", started.Select(OpenFiles.FileName)));
        return "";
    }

    /// <summary>The parts of a window title that may be the open file's name: not the product, edition or viewport.</summary>
    public static IEnumerable<string> Candidates(string title, string app)
    {
        foreach (var raw in Pieces.Split(title))
        {
            var part = Size.Replace(raw.Trim().Trim('*', '•', '●').Trim(), "");
            if (part.Length < 2 || NotAFile.IsMatch(part) || part.Equals(app, StringComparison.OrdinalIgnoreCase)) continue;
            yield return part;
        }
    }

    /// <summary>
    /// Labels for all of an app's windows, in order. Windows that can't be told apart by name are numbered, so no two
    /// rows read the same: "Rhino window 1", "Untitled (new model) 2".
    /// </summary>
    public static IReadOnlyList<string> All(IReadOnlyList<(string? Title, IReadOnlyList<string>? Docs, string? CommandLine)> windows, string app)
    {
        var unknown = 0;
        var labels = windows.Select(w => For(w.Title, app, w.Docs, w.CommandLine)).Select(l => l.Length == 0 ? $"{app} window {++unknown}" : l).ToList();
        foreach (var same in labels.Select((l, i) => (l, i)).GroupBy(x => x.l, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var n = 0;
            foreach (var (l, i) in same) labels[i] = $"{l} {++n}";
        }
        return labels;
    }

    private static string Untitled(string name) =>
        name.StartsWith("Untitled", StringComparison.OrdinalIgnoreCase) ? "Untitled (new model)" : name;

    private static string Short(string name) => name.Length > 70 ? name[..67] + "…" : name;
}
