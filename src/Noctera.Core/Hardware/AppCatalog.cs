namespace Noctera.Core.Hardware;

/// <summary>Creative apps and game launchers Noctera recognises by their installed name.</summary>
public static class AppCatalog
{
    private static readonly (string Match, string Name, AppCategory Category)[] Known =
    [
        ("Blender", "Blender", AppCategory.ThreeD),
        ("Autodesk Maya", "Maya", AppCategory.ThreeD),
        ("Autodesk 3ds Max", "3ds Max", AppCategory.ThreeD),
        ("ZBrush", "ZBrush", AppCategory.ThreeD),
        ("Substance 3D Painter", "Substance Painter", AppCategory.ThreeD),
        ("Cinema 4D", "Cinema 4D", AppCategory.ThreeD),
        ("Houdini", "Houdini", AppCategory.ThreeD),
        ("Unreal Engine", "Unreal Engine", AppCategory.ThreeD),
        ("Epic Games Launcher", "Epic Games", AppCategory.Gaming),
        ("Adobe Photoshop", "Photoshop", AppCategory.Design),
        ("Adobe Illustrator", "Illustrator", AppCategory.Design),
        ("Affinity", "Affinity", AppCategory.Design),
        ("Adobe Premiere Pro", "Premiere Pro", AppCategory.Video),
        ("Adobe After Effects", "After Effects", AppCategory.Video),
        ("DaVinci Resolve", "DaVinci Resolve", AppCategory.Video),
        ("Steam", "Steam", AppCategory.Gaming),
        ("Battle.net", "Battle.net", AppCategory.Gaming),
        ("EA app", "EA app", AppCategory.Gaming),
    ];

    /// <summary>Maps raw uninstall-entry names to known apps, one entry per app.</summary>
    public static IReadOnlyList<InstalledApp> Recognise(IEnumerable<string> displayNames)
    {
        var found = new Dictionary<string, InstalledApp>();
        foreach (var raw in displayNames)
        {
            foreach (var (match, name, category) in Known)
            {
                if (raw.StartsWith(match, StringComparison.OrdinalIgnoreCase) && !found.ContainsKey(name))
                    found[name] = new InstalledApp(name, category);
            }
        }
        return found.Values.OrderBy(a => a.Category).ThenBy(a => a.Name).ToList();
    }
}
