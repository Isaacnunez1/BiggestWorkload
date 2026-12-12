namespace Noctera.Core.Recovery;

/// <summary>Folders where apps leave their automatic saves.</summary>
public sealed record RecoveryPlaces(string LocalAppData, string RoamingAppData, string Temp, string PublicDocuments);

/// <summary>One automatic save an app left behind, e.g. after a crash.</summary>
public sealed record Autosave(string App, string Path, DateTime SavedAt, long Bytes)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>
/// Finds the automatic saves of creative apps, newest first, so work lost to a crash can be opened again.
/// Read-only: nothing is moved or deleted.
/// </summary>
public static class Autosaves
{
    /// <summary>App, base folder, folders under it ("*" matches any one folder), file pattern.</summary>
    private static IEnumerable<(string App, string Base, string[] Dirs, string Files)> Sources(RecoveryPlaces p) =>
    [
        ("Rhino", p.LocalAppData, ["McNeel", "Rhinoceros", "*", "AutoSave"], "*.3dm"),
        ("Rhino", p.RoamingAppData, ["McNeel", "Rhinoceros", "*", "AutoSave"], "*.3dm"),
        ("Rhino", p.Temp, [], "*AutoSave*.3dm"),
        ("ZBrush", p.PublicDocuments, ["ZBrushData*", "QuickSave"], "*.zpr"),
        ("Blender", p.Temp, [], "*.blend"),
        ("Photoshop", p.RoamingAppData, ["Adobe", "Adobe Photoshop*", "AutoRecover"], "*.psb"),
        ("Photoshop", p.RoamingAppData, ["Adobe", "Adobe Photoshop*", "AutoRecover"], "*.psd"),
        ("Illustrator", p.RoamingAppData, ["Adobe", "Adobe Illustrator*", "*", "*", "DataRecovery"], "*.ai"),
        ("Illustrator", p.RoamingAppData, ["Adobe", "Adobe Illustrator*", "*", "*", "DataRecovery"], "*"),
    ];

    private static readonly EnumerationOptions AnyCase = new() { MatchCasing = MatchCasing.CaseInsensitive, IgnoreInaccessible = true };

    public static IReadOnlyList<Autosave> Find(RecoveryPlaces places, DateTime now, int days = 14)
    {
        var since = now.AddDays(-days);
        var found = new Dictionary<string, Autosave>(StringComparer.OrdinalIgnoreCase);
        foreach (var (app, root, dirs, files) in Sources(places))
        {
            if (string.IsNullOrEmpty(root)) continue;
            foreach (var folder in Expand(root, dirs))
            {
                IEnumerable<string> paths;
                try { paths = Directory.EnumerateFiles(folder, files, AnyCase).ToList(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                foreach (var path in paths)
                {
                    try
                    {
                        var info = new FileInfo(path);
                        if (info.LastWriteTime < since || info.Length == 0 || found.ContainsKey(path)) continue;
                        found[path] = new Autosave(app, path, info.LastWriteTime, info.Length);
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
                }
            }
        }
        return found.Values.OrderByDescending(a => a.SavedAt).Take(40).ToList();
    }

    private static IEnumerable<string> Expand(string root, string[] dirs)
    {
        IEnumerable<string> current = Directory.Exists(root) ? [root] : [];
        foreach (var part in dirs)
            current = current.SelectMany(c =>
            {
                try
                {
                    return part.Contains('*')
                        ? Directory.EnumerateDirectories(c, part, AnyCase).ToList()
                        : Directory.Exists(System.IO.Path.Combine(c, part)) ? [System.IO.Path.Combine(c, part)] : [];
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
            });
        return current;
    }
}
