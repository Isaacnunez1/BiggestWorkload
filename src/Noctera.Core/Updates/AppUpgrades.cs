namespace Noctera.Core.Updates;

/// <summary>An installed app with a newer version, as Windows' own package manager (winget) reports it.</summary>
public sealed record AppUpgrade(string Name, string Id, string Version, string Available, string? Source)
{
    /// <summary>winget shortens long ids with "…" to fit its table; such an id can't be passed back as it is.</summary>
    public bool IdShortened => Id.EndsWith('…');
    /// <summary>The id to ask winget for: the whole id, or the part before "…" (matched loosely).</summary>
    public string IdQuery => IdShortened ? Id.TrimEnd('…') : Id;
}

/// <summary>What looking for updates found.</summary>
public sealed record AppUpgradeList(IReadOnlyList<AppUpgrade> Apps, bool WingetMissing = false, string? Error = null)
{
    public static AppUpgradeList Missing => new([], WingetMissing: true);
}

/// <summary>How one app's update went, in plain words.</summary>
public sealed record AppUpgradeResult(bool Ok, string Message, bool NeedsRestart = false);

public interface IAppUpgrades
{
    Task<AppUpgradeList> ListAsync(CancellationToken cancel = default);
    Task<AppUpgradeResult> UpgradeAsync(AppUpgrade app, CancellationToken cancel = default);
}

/// <summary>Reads the table <c>winget upgrade</c> prints.</summary>
public static class WingetTable
{
    /// <summary>
    /// The first table in winget's output: the apps it can update. The header is in the PC's language, so columns are found
    /// by the dashed line under it, not by their names. A row is read from the right, since only the app's name has spaces
    /// (and wide letters in a name shift the columns after it): source (when the table has that column), available version,
    /// installed version (which may start with "&lt;" or "&gt;"), id, and the rest is the name. Later tables (apps that need
    /// to be named one by one, pinned apps) are left out, as winget leaves them out of an update of everything.
    /// </summary>
    public static IReadOnlyList<AppUpgrade> Parse(string output)
    {
        var lines = output.Replace("\r\n", "\n").Split('\n')
            .Select(l => { var i = l.LastIndexOf('\r'); return (i >= 0 ? l[(i + 1)..] : l).TrimEnd(); })
            .ToList();
        var dash = lines.FindIndex(l => l.Length >= 10 && l.All(c => c == '-'));
        if (dash < 1) return [];
        var columns = lines[dash - 1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Length;
        var hasSource = columns >= 5;

        var apps = new List<AppUpgrade>();
        for (var i = dash + 1; i < lines.Count; i++)
        {
            var tokens = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
            if (tokens.Count == 0) break;
            var minimum = hasSource ? 5 : 4;
            if (tokens.Count < minimum) break; // the "N upgrades available." line, or the end of the table
            string? source = null;
            if (hasSource) { source = tokens[^1]; tokens.RemoveAt(tokens.Count - 1); }
            var available = tokens[^1]; tokens.RemoveAt(tokens.Count - 1);
            var version = tokens[^1]; tokens.RemoveAt(tokens.Count - 1);
            if (tokens.Count >= 3 && tokens[^1] is "<" or ">") { version = tokens[^1] + " " + version; tokens.RemoveAt(tokens.Count - 1); }
            if (tokens.Count < 2) break;
            var id = tokens[^1]; tokens.RemoveAt(tokens.Count - 1);
            var name = string.Join(' ', tokens);
            if (!LooksLikeVersion(available)) break;
            apps.Add(new AppUpgrade(name, id, version, available, source));
        }
        return apps;
    }

    private static bool LooksLikeVersion(string s) => s.Any(char.IsDigit);
}

/// <summary>What winget's exit codes mean, said plainly. Codes not listed here are shown as they are.</summary>
public static class WingetExit
{
    public const int UpdateNotApplicable = unchecked((int)0x8A15002B);
    public const int PackageInUse = unchecked((int)0x8A150101);
    public const int InstallInProgress = unchecked((int)0x8A150102);
    public const int FileInUse = unchecked((int)0x8A150103);
    public const int MissingDependency = unchecked((int)0x8A150104);
    public const int DiskFull = unchecked((int)0x8A150105);
    public const int NotEnoughMemory = unchecked((int)0x8A150106);
    public const int NoNetwork = unchecked((int)0x8A150107);
    public const int RestartToFinish = unchecked((int)0x8A150109);
    public const int RestartFirst = unchecked((int)0x8A15010A);
    public const int RestartStarted = unchecked((int)0x8A15010B);
    public const int Cancelled = unchecked((int)0x8A15010C);
    public const int AlreadyInstalled = unchecked((int)0x8A15010D);
    public const int BlockedByPolicy = unchecked((int)0x8A15010F);
    public const int HashMismatch = unchecked((int)0x8A150011);

    public static AppUpgradeResult Explain(int code) => code switch
    {
        0 => new(true, "Updated"),
        AlreadyInstalled => new(true, "Already up to date"),
        RestartToFinish or RestartStarted => new(true, "Updated. Restart the PC to finish.", NeedsRestart: true),
        UpdateNotApplicable => new(false, "No newer version fits this PC yet."),
        PackageInUse or FileInUse => new(false, "The app is open. Close it and try again."),
        InstallInProgress => new(false, "Another install is running. Try again when it's done."),
        MissingDependency => new(false, "It needs something else installed first."),
        DiskFull => new(false, "Not enough free space. Clean up, then try again."),
        NotEnoughMemory => new(false, "Not enough free memory. Close some apps, then try again."),
        NoNetwork => new(false, "No internet connection."),
        RestartFirst => new(false, "Restart the PC first, then try again.", NeedsRestart: true),
        Cancelled => new(false, "Cancelled."),
        BlockedByPolicy => new(false, "This PC's policy doesn't allow it."),
        HashMismatch => new(false, "The download didn't match what its publisher listed, so it wasn't installed."),
        _ => new(false, $"The installer stopped (code 0x{code:X8})."),
    };
}
