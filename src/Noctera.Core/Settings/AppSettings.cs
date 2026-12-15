using System.Text.Json;

namespace Noctera.Core.Settings;

/// <summary>App-wide choices from the Settings page.</summary>
public sealed record AppSettings
{
    /// <summary>Closing the window keeps Noctera in the tray, so work modes keep working.</summary>
    public bool CloseToTray { get; init; } = true;
    public bool CheckForUpdates { get; init; } = true;
    /// <summary>The tray note about closing to the tray has been shown once.</summary>
    public bool TrayNoteShown { get; init; }
    public DateTimeOffset? LastUpdateCheck { get; init; }
    /// <summary>The version an automatic update last tried to install. Never tried twice, so a failed install can't loop.</summary>
    public string? AutoUpdateTried { get; init; }
    /// <summary>Empties the Recycle Bin after each clean up. Off until the person turns it on.</summary>
    public bool EmptyRecycleBin { get; init; }
    /// <summary>A note by the clock when the PC gets too hot.</summary>
    public bool HeatAlerts { get; init; } = true;
    /// <summary>The FPS overlay over games. Off until the person turns it on.</summary>
    public bool FpsOverlay { get; init; }
    /// <summary>Which corner of the screen it sits in: TopLeft, TopRight, BottomLeft or BottomRight.</summary>
    public string OverlayCorner { get; init; } = "TopLeft";
    /// <summary>How big it is: Small, Medium or Large. Large is for smaller screens, where Small is hard to read.</summary>
    public string OverlaySize { get; init; } = "Medium";
    /// <summary>A note on Sunday evening with the week on this PC.</summary>
    public bool WeeklyRecap { get; init; } = true;
    /// <summary>When the weekly note was last shown, so it comes once a week.</summary>
    public DateTime? LastRecapShown { get; init; }
    /// <summary>While a game runs on Wi-Fi: no background network scans, low-latency mode. Windows' normal behaviour returns when the game closes.</summary>
    public bool SteadyWifi { get; init; }
    /// <summary>NVIDIA Studio drivers instead of Game Ready: the same driver tested for creative apps, released a little later.</summary>
    public bool NvidiaStudio { get; init; }
    /// <summary>The NVIDIA driver Noctera last installed, and whether it was Studio, so the Drivers page knows which kind is in.</summary>
    public string? NvidiaInstalledVersion { get; init; }
    public bool? NvidiaInstalledStudio { get; init; }
    /// <summary>"Gaming" or "Creative": which tools the sidebar shows. Null until the person answers the first-launch question.</summary>
    public string? Side { get; init; }
    /// <summary>The NVIDIA driver version a note by the clock last announced, so each is announced once.</summary>
    public string? NvidiaNoted { get; init; }
    /// <summary>The newest What's New line the person has seen, so the note after an update shows only what is new.</summary>
    public string? WhatsNewSeen { get; init; }
    /// <summary>Start-up entries you have seen, so Guardian can tell which ones added themselves since. Null until the first look.</summary>
    public string[]? GuardianKnownStartup { get; init; }
    /// <summary>The checkup's first grade on this PC, and its latest, for "What Afina did for you".</summary>
    public string? FirstGrade { get; init; }
    public string? LastGrade { get; init; }
    /// <summary>A random id for Ask Noctera's free questions a day. Not tied to the person or the PC. Null until the first question.</summary>
    public string? AskInstall { get; init; }
    /// <summary>A small card by the clock when a game or a work session ends.</summary>
    public bool SessionCards { get; init; } = true;
    /// <summary>A card when Afina finds a new game, or when a game's update undid the settings Afina matched to this PC.</summary>
    public bool GameWatch { get; init; } = true;
    /// <summary>Games already seen, so only new ones are announced. Null until the first look.</summary>
    public string[]? KnownGames { get; init; }
    /// <summary>A quiet checkup once a day, and a card when the grade drops, with why.</summary>
    public bool GradeWatch { get; init; } = true;
    /// <summary>When the quiet daily checkup last ran.</summary>
    public DateTime? GradeCheckedOn { get; init; }
    /// <summary>The reasons behind the latest grade, so a drop can say what is new.</summary>
    public string[]? LastGradeReasons { get; init; }
    /// <summary>Share frame rates anonymously to compare with similar PCs. Off until the person turns it on.</summary>
    public bool CompareFps { get; init; }
    /// <summary>The latest comparison for each game, shown in its report.</summary>
    public Dictionary<string, Noctera.Core.Stats.SimilarPcs>? SimilarFps { get; init; }
    /// <summary>A random id for the opt-in stats, apart from Ask Noctera's. Null until first used.</summary>
    public string? StatsInstall { get; init; }
    /// <summary>Send anonymous counts of which pages are used. Off until the person turns it on.</summary>
    public bool ShareUsage { get; init; }
    /// <summary>When usage counts were last sent.</summary>
    public DateTime? UsageSentOn { get; init; }
    /// <summary>"en" or "es".</summary>
    public string Language { get; init; } = "en";
}

public sealed class AppSettingsStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "settings.json");

    public AppSettings Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException) { return new(); }
    }

    public void Save(AppSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, file, overwrite: true);
    }
}
