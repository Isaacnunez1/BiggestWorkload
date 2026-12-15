namespace Noctera.Core.Startup;

public enum StartupScope { CurrentUser, AllUsers }
public enum StartupAdvice { Unknown, CanWait, Keep, Essential }

/// <summary>A program Windows starts at sign-in.</summary>
public sealed record StartupEntry
{
    public required string Id { get; init; }           // unique: location + name
    public required string Name { get; init; }
    public string? Description { get; init; }
    public string? Command { get; init; }
    public string? ExePath { get; init; }
    public StartupScope Scope { get; init; }
    public bool Enabled { get; init; } = true;
    /// <summary>Where Windows keeps its on/off switch (the same one Task Manager uses).</summary>
    public required string ApprovalKey { get; init; }
    public required string ApprovalValue { get; init; }
}

/// <summary>
/// Reads and writes Windows' own "start-up approved" switch, the one Task Manager's Startup apps tab uses.
/// Nothing is deleted: the entry stays, marked off, and can be turned back on here or in Task Manager.
/// </summary>
public static class StartupApproval
{
    public const string Root = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved";

    /// <summary>No value means on. Otherwise an odd first byte means turned off.</summary>
    public static bool IsEnabled(byte[]? value) => value is not { Length: > 0 } || (value[0] & 1) == 0;

    public static byte[] On() => [0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0];

    public static byte[] Off(DateTime whenUtc)
    {
        var bytes = new byte[12];
        bytes[0] = 0x03;
        BitConverter.GetBytes(whenUtc.ToFileTimeUtc()).CopyTo(bytes, 4);
        return bytes;
    }
}

/// <summary>Plain advice for programs that often start with Windows.</summary>
public static class StartupAdviceBook
{
    private static readonly (string Exe, StartupAdvice Advice, string Note)[] Book =
    [
        ("SecurityHealthSystray.exe", StartupAdvice.Essential, "Windows Security. Leave it on."),
        ("Noctera.exe", StartupAdvice.Keep, "Keeps work modes and snapshots running."),
        ("RtkAudUService64.exe", StartupAdvice.Keep, "Your sound driver's helper. Leave it on."),
        ("nvcplui.exe", StartupAdvice.Keep, "NVIDIA settings."),
        ("Steam.exe", StartupAdvice.CanWait, "Opens when you start a game; updates then."),
        ("EpicGamesLauncher.exe", StartupAdvice.CanWait, "Opens when you start a game."),
        ("EADesktop.exe", StartupAdvice.CanWait, "Opens when you start a game."),
        ("Battle.net.exe", StartupAdvice.CanWait, "Opens when you start a game."),
        ("Discord.exe", StartupAdvice.CanWait, "Opens in a moment when you need it."),
        ("Spotify.exe", StartupAdvice.CanWait, "Opens in a moment when you need it."),
        ("ms-teams.exe", StartupAdvice.CanWait, "Opens when you need it; you will not get calls until then."),
        ("Teams.exe", StartupAdvice.CanWait, "Opens when you need it; you will not get calls until then."),
        ("Creative Cloud.exe", StartupAdvice.CanWait, "Adobe apps start it themselves when they need it."),
        ("Adobe Desktop Service.exe", StartupAdvice.CanWait, "Adobe apps start it themselves when they need it."),
        ("OneDrive.exe", StartupAdvice.Unknown, "Syncs your files. Off means no syncing until you open it."),
        ("Dropbox.exe", StartupAdvice.Unknown, "Syncs your files. Off means no syncing until you open it."),
        ("GoogleDriveFS.exe", StartupAdvice.Unknown, "Syncs your files. Off means no syncing until you open it."),
        ("iCloudServices.exe", StartupAdvice.Unknown, "Syncs your files. Off means no syncing until you open it."),
        ("Razer Synapse 3.exe", StartupAdvice.Keep, "Keeps your mouse and keyboard settings; off may reset them."),
        ("lghub.exe", StartupAdvice.Keep, "Keeps your mouse and keyboard settings; off may reset them."),
        ("iCUE.exe", StartupAdvice.Keep, "Keeps your device lighting and settings; off may reset them."),
        ("msedge.exe", StartupAdvice.CanWait, "Starts Edge early so it opens faster. Not needed."),
        ("Overwolf.exe", StartupAdvice.CanWait, "Game overlays. Opens when you need it."),
        ("CCleaner64.exe", StartupAdvice.CanWait, "Not needed at start-up."),
    ];

    public static (StartupAdvice Advice, string? Note) For(string? exePath)
    {
        if (exePath is null) return (StartupAdvice.Unknown, null);
        var name = Path.GetFileName(exePath.Replace('\\', '/'));
        foreach (var (exe, advice, note) in Book)
            if (string.Equals(exe, name, StringComparison.OrdinalIgnoreCase)) return (advice, note);
        return (StartupAdvice.Unknown, null);
    }
}

public static class CommandLine
{
    /// <summary>The program in a start-up command: "\"C:\x\a.exe\" --min" or "C:\x\a.exe -b" → C:\x\a.exe.</summary>
    public static string? ExeOf(string? command)
    {
        if (string.IsNullOrWhiteSpace(command)) return null;
        var c = Environment.ExpandEnvironmentVariables(command.Trim());
        if (c.StartsWith('"'))
        {
            var end = c.IndexOf('"', 1);
            return end > 1 ? c[1..end] : null;
        }
        var exe = c.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        return exe > 0 ? c[..(exe + 4)] : c.Split(' ')[0];
    }
}

/// <summary>The Start-up apps search: an app matches when every word typed is in its name or its description.</summary>
public static class StartupSearch
{
    public static bool Matches(string query, string name, string? description)
    {
        var words = (query ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return words.All(w => name.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                           || (description ?? "").Contains(w, StringComparison.CurrentCultureIgnoreCase));
    }
}
