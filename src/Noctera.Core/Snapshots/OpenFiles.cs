using System.Text.RegularExpressions;

namespace Noctera.Core.Snapshots;

/// <summary>A window of a creative app: which program, and the title it shows (where apps name the open file).</summary>
public sealed record AppWindow(string App, string Title);

/// <summary>A file open in a creative app now. <see cref="Path"/> is null when Noctera can't yet tell where it is saved.</summary>
public sealed record OpenFile(string Name, string? Path, string App);

/// <summary>
/// Which project files are open right now, wherever they are saved (this PC, the desktop, a shared drive), so auto-save
/// can follow them without the person choosing each one. Apps name the open file in their window title, some with the
/// whole path ("Blender [C:\…\Hero.blend]", "Adobe After Effects 2025 - \\nas\…\Promo.aep") and most with the name only
/// ("Pavilion facade.3dm - Rhino 8", "Site plan.psd @ 66.7% (RGB/8)"). A name alone is matched to a full path from the
/// files the PC knows were opened or saved lately.
/// </summary>
public static class OpenFiles
{
    // Where titles separate the file from the rest: " - Rhino 8", " @ 50%", " (12 MB)", "[…]", "Maya 2025: C:\…".
    private static readonly Regex Separators = new(@" - | — | – |\[|\]| @ | \(|\)|: (?=[A-Za-z]:\\|\\\\)|\|", RegexOptions.Compiled);
    // A whole path up to a project file's extension; read before splitting, since folders can have " - " in their names.
    private static readonly Regex FullPath = new(
        @"(?:[A-Za-z]:\\|\\\\)[^""<>|*?\r\n\[\]]*?(?:" + string.Join("|", SnapshotRules.ProjectTypes.Keys.Select(e => Regex.Escape(e))) + @")(?![A-Za-z0-9])",
        RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The project files a window title names: full paths where the title has one, otherwise file names.</summary>
    public static IReadOnlyList<string> Named(string title)
    {
        var found = new List<string>();
        foreach (Match m in FullPath.Matches(title))
            if (SnapshotRules.IsProjectFile(m.Value)) found.Add(m.Value);
        var rest = FullPath.Replace(title, " | ");
        foreach (var raw in Separators.Split(rest))
        {
            var part = raw.Trim().Trim('*', '•', '●', ' ').Trim();
            if (part.Length == 0 || part.IndexOfAny(['\\', '/', ':']) >= 0) continue;
            if (SnapshotRules.IsProjectFile(part) && !found.Any(f => SameName(f, part))) found.Add(part);
        }
        return found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>
    /// The files open in these windows. A name is matched to the newest known file of that name; a title that shows only a
    /// file's name without its extension (Rhino and Premiere can) is matched when it starts with a known file's name.
    /// </summary>
    /// <param name="known">Files the PC knows were opened or saved lately, with when each was last written.</param>
    public static IReadOnlyList<OpenFile> Find(IEnumerable<AppWindow> windows, IReadOnlyCollection<(string Path, DateTime Written)> known)
    {
        var open = new List<OpenFile>();
        foreach (var w in windows)
        {
            var named = Named(w.Title);
            foreach (var n in named)
            {
                if (IsFull(n)) { open.Add(new OpenFile(FileName(n), n, w.App)); continue; }
                open.Add(new OpenFile(n, Newest(known.Where(k => SameName(k.Path, n))), w.App));
            }
            if (named.Count > 0) continue;
            // No extension in the title: a part of it may still be the file's name, before or after the product's
            // ("Pavilion facade - Rhino 8 - [Top]", "Rhino 9 Commercial - Pavilion facade - Perspective").
            foreach (var part in WindowLabels.Candidates(w.Title, w.App))
            {
                var match = known.Where(k => Stem(k.Path).Equals(part, StringComparison.OrdinalIgnoreCase) && AppOwns(w.App, k.Path)).ToList();
                if (Newest(match) is not { } p) continue;
                open.Add(new OpenFile(FileName(p), p, w.App));
                break;
            }
        }
        // One entry per file; a full path beats a bare name of the same file.
        return open
            .GroupBy(f => f.Path ?? "?" + f.Name, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .Where(f => f.Path is not null || !open.Any(o => o.Path is not null && o.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }

    public static bool IsFull(string path) => path.StartsWith(@"\\") || (path.Length > 2 && path[1] == ':' && path[2] == '\\');

    /// <summary>The file's name from a Windows path, on any system (tests run on Linux too).</summary>
    public static string FileName(string path) => System.IO.Path.GetFileName(path.Replace('\\', '/'));

    private static bool SameName(string path, string name) => FileName(path).Equals(name, StringComparison.OrdinalIgnoreCase);

    private static string Stem(string path) => System.IO.Path.GetFileNameWithoutExtension(FileName(path));

    /// <summary>Whether a file is one this app makes: a .3dm for Rhino, a .psd for Photoshop.</summary>
    private static bool AppOwns(string app, string path) =>
        SnapshotRules.ProjectTypes.TryGetValue(System.IO.Path.GetExtension(FileName(path)), out var owner)
        && (owner.Equals(app, StringComparison.OrdinalIgnoreCase) || (app == "Rhino" && owner == "Grasshopper"));

    private static string? Newest(IEnumerable<(string Path, DateTime Written)> files) =>
        files.OrderByDescending(f => f.Written).Select(f => f.Path).FirstOrDefault();
}
