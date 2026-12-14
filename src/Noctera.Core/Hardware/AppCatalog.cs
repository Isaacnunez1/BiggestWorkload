using System.Text.RegularExpressions;

namespace Noctera.Core.Hardware;

/// <summary>A creative app or launcher Noctera knows by name and by program file.</summary>
public sealed record KnownApp(string Name, AppCategory Category, string NamePattern, IReadOnlyList<string> ExeNames)
{
    private readonly Regex _pattern = new(NamePattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>True when an installed program's name (as in Settings › Apps) is this app.</summary>
    public bool MatchesName(string displayName) => _pattern.IsMatch(displayName);

    public bool MatchesExe(string fileName) =>
        ExeNames.Any(e => string.Equals(e, Path.GetFileName(fileName.Replace('\\', '/')), StringComparison.OrdinalIgnoreCase));
}

/// <summary>Creative apps and game launchers Noctera recognises.</summary>
public static class AppCatalog
{
    public static readonly IReadOnlyList<KnownApp> Known =
    [
        // 3D modelling, sculpting, CAD and rendering
        new("Blender", AppCategory.ThreeD, @"^Blender\b", ["blender.exe"]),
        new("Rhino", AppCategory.ThreeD, @"^(Rhino|Rhinoceros)\b", ["Rhino.exe"]),
        new("ZBrush", AppCategory.ThreeD, @"\bZBrush\b", ["ZBrush.exe"]),
        new("Maya", AppCategory.ThreeD, @"^Autodesk Maya\b", ["maya.exe"]),
        new("3ds Max", AppCategory.ThreeD, @"^Autodesk 3ds Max\b", ["3dsmax.exe"]),
        new("Cinema 4D", AppCategory.ThreeD, @"\bCinema 4D\b", ["Cinema 4D.exe"]),
        new("Houdini", AppCategory.ThreeD, @"^Houdini\b", ["houdini.exe", "houdinifx.exe", "houdinicore.exe"]),
        new("Substance 3D Painter", AppCategory.ThreeD, @"Substance (3D )?Painter", ["Adobe Substance 3D Painter.exe", "Substance Painter.exe"]),
        new("Modo", AppCategory.ThreeD, @"^Modo\b", ["modo.exe"]),
        new("SketchUp", AppCategory.ThreeD, @"^SketchUp\b", ["SketchUp.exe"]),
        new("Fusion 360", AppCategory.ThreeD, @"^Autodesk Fusion( 360)?\b", ["Fusion360.exe"]),
        new("SolidWorks", AppCategory.ThreeD, @"^SOLIDWORKS\b", ["SLDWORKS.exe"]),
        new("KeyShot", AppCategory.ThreeD, @"^KeyShot\b", ["keyshot.exe"]),
        new("Marvelous Designer", AppCategory.ThreeD, @"^Marvelous Designer\b", ["Marvelous Designer.exe", "MarvelousDesigner.exe"]),
        new("Unreal Engine", AppCategory.ThreeD, @"^Unreal Engine\b", ["UnrealEditor.exe", "UE4Editor.exe"]),
        new("Unity", AppCategory.ThreeD, @"^Unity\b(?! Hub)", ["Unity.exe"]),
        // Roblox Studio is where games are made: creative. The Roblox player is a game (see GameDetector).
        new("Roblox Studio", AppCategory.ThreeD, @"^Roblox Studio\b", ["RobloxStudioBeta.exe"]),
        new("Twinmotion", AppCategory.ThreeD, @"^Twinmotion\b", ["Twinmotion.exe"]),
        new("Lumion", AppCategory.ThreeD, @"^Lumion\b", ["Lumion.exe"]),
        // Design
        new("Photoshop", AppCategory.Design, @"^Adobe Photoshop\b", ["Photoshop.exe"]),
        new("Illustrator", AppCategory.Design, @"^Adobe Illustrator\b", ["Illustrator.exe"]),
        new("Affinity", AppCategory.Design, @"^Affinity\b", ["Photo.exe", "Designer.exe", "Publisher.exe"]),
        new("Figma", AppCategory.Design, @"^Figma\b", ["Figma.exe"]),
        // Video
        new("Premiere Pro", AppCategory.Video, @"^Adobe Premiere Pro\b", ["Adobe Premiere Pro.exe"]),
        new("After Effects", AppCategory.Video, @"^Adobe After Effects\b", ["AfterFX.exe"]),
        new("DaVinci Resolve", AppCategory.Video, @"^DaVinci Resolve\b", ["Resolve.exe"]),
        // Games
        new("Steam", AppCategory.Gaming, @"^Steam$", ["steam.exe"]),
        new("Epic Games", AppCategory.Gaming, @"^Epic Games Launcher\b", ["EpicGamesLauncher.exe"]),
        new("Battle.net", AppCategory.Gaming, @"^Battle\.net\b", ["Battle.net.exe"]),
        new("EA app", AppCategory.Gaming, @"^EA app\b", ["EADesktop.exe"]),
    ];

    public static KnownApp? ByExe(string fileName) => Known.FirstOrDefault(k => k.MatchesExe(fileName));

    /// <summary>Maps installed-program names to known apps, one entry per app.</summary>
    public static IReadOnlyList<InstalledApp> Recognise(IEnumerable<string> displayNames)
    {
        var found = new Dictionary<string, InstalledApp>();
        foreach (var raw in displayNames)
        foreach (var k in Known)
            if (k.MatchesName(raw.Trim()) && !found.ContainsKey(k.Name))
                found[k.Name] = new InstalledApp(k.Name, k.Category);
        return Order(found.Values);
    }

    /// <summary>A program Windows has seen used, by its path and usage numbers.</summary>
    public sealed record Usage(string ExePath, DateTime? LastUsed, TimeSpan TimeInFront, int TimesOpened);

    /// <summary>
    /// Combines what is installed, what is running and what Windows has seen used into one entry per app.
    /// Apps that are running or have been used count even if their installer left no entry (portable copies, Store apps).
    /// </summary>
    public static IReadOnlyList<InstalledApp> Merge(
        IEnumerable<InstalledApp> installed, IEnumerable<string> runningExePaths, IEnumerable<Usage> usage)
    {
        var apps = installed.ToDictionary(a => a.Name);

        foreach (var u in usage)
        {
            if (ByExe(u.ExePath) is not { } k) continue;
            var app = apps.GetValueOrDefault(k.Name) ?? new InstalledApp(k.Name, k.Category);
            apps[k.Name] = app with
            {
                ExePath = app.ExePath ?? (IsFullPath(u.ExePath) ? u.ExePath : null),
                LastUsed = Max(app.LastUsed, u.LastUsed),
                TimeInFront = app.TimeInFront + u.TimeInFront,
                TimesOpened = app.TimesOpened + u.TimesOpened,
            };
        }

        foreach (var path in runningExePaths)
        {
            if (ByExe(path) is not { } k) continue;
            var app = apps.GetValueOrDefault(k.Name) ?? new InstalledApp(k.Name, k.Category);
            apps[k.Name] = app with { IsRunning = true, ExePath = IsFullPath(path) ? path : app.ExePath };
        }

        return Order(apps.Values);
    }

    /// <summary>
    /// Updates which apps are open, between scans. An app that has just opened or just closed
    /// counts as used now, so switching from ZBrush to Rhino makes Rhino the main app at once,
    /// and after closing everything the one closed last stays the main app.
    /// </summary>
    public static IReadOnlyList<InstalledApp> WithRunning(IEnumerable<InstalledApp> apps, IEnumerable<string> runningExePaths, DateTime now)
    {
        var running = new Dictionary<string, string>();
        foreach (var path in runningExePaths)
            if (ByExe(path) is { } k) running.TryAdd(k.Name, path);

        var result = apps.Select(a => running.ContainsKey(a.Name)
                ? a.IsRunning ? a : a with { IsRunning = true, LastUsed = now }
                : a.IsRunning ? a with { IsRunning = false, LastUsed = now } : a)
            .ToList();
        foreach (var (name, path) in running)
            if (result.All(a => a.Name != name))
            {
                var k = Known.First(x => x.Name == name);
                result.Add(new InstalledApp(k.Name, k.Category) { IsRunning = true, LastUsed = now, ExePath = IsFullPath(path) ? path : null });
            }
        return Order(result);
    }

    /// <summary>
    /// The creative app this person works in: one open right now (the one opened last, if several); else the one used most recently
    /// in the last month (ties go to more time in front); else the one with the most time in front;
    /// else the first 3D app installed.
    /// </summary>
    public static InstalledApp? MainCreativeApp(IEnumerable<InstalledApp> apps, DateTime now)
    {
        var creative = apps.Where(a => a.Category != AppCategory.Gaming).ToList();
        return creative.Where(a => a.IsRunning).OrderByDescending(a => a.LastUsed).ThenByDescending(a => a.TimeInFront).FirstOrDefault()
               ?? creative.Where(a => a.LastUsed is { } d && now - d < TimeSpan.FromDays(30))
                   .OrderByDescending(a => a.LastUsed!.Value.Date).ThenByDescending(a => a.TimeInFront).FirstOrDefault()
               ?? creative.Where(a => a.TimeInFront > TimeSpan.Zero).OrderByDescending(a => a.TimeInFront).FirstOrDefault()
               ?? creative.FirstOrDefault(a => a.Category == AppCategory.ThreeD)
               ?? creative.FirstOrDefault();
    }

    /// <summary>A full Windows path such as C:\... (checked by hand so it also works when tests run on Linux).</summary>
    private static bool IsFullPath(string p) =>
        (p.Length > 2 && char.IsLetter(p[0]) && p[1] == ':' && p[2] is '\\' or '/') || p.StartsWith(@"\\");

    private static DateTime? Max(DateTime? a, DateTime? b) => a is null ? b : b is null ? a : a > b ? a : b;

    private static List<InstalledApp> Order(IEnumerable<InstalledApp> apps) =>
        apps.OrderBy(a => a.Category).ThenBy(a => a.Name).ToList();
}
