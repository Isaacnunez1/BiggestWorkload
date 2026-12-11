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
