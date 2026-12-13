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
    /// <summary>Installs a new version as Noctera starts. If it has been running all day, a note offers it instead.</summary>
    public bool AutoUpdate { get; init; } = true;
    /// <summary>The version an automatic update last tried to install. Never tried twice, so a failed install can't loop.</summary>
    public string? AutoUpdateTried { get; init; }
    /// <summary>Empties the Recycle Bin after each clean up. Off until the person turns it on.</summary>
    public bool EmptyRecycleBin { get; init; }
    /// <summary>A note by the clock when the PC gets too hot.</summary>
    public bool HeatAlerts { get; init; } = true;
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
