namespace Noctera.Core.Cleanup;

/// <summary>
/// One kind of leftover Noctera can clear, such as browser caches. Only folders that Windows
/// or apps rebuild on their own belong here: never documents, downloads, pictures or anything
/// a person made.
/// </summary>
public sealed record CleanupCategory
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required string Description { get; init; }
    /// <summary>What to know before clearing it, e.g. "Close Chrome for a full clean".</summary>
    public string Note { get; init; } = "";
    /// <summary>Ticked when the page opens. Off for things that cost something to rebuild.</summary>
    public bool SelectedByDefault { get; init; } = true;
    /// <summary>Only files older than this are touched, so nothing in use right now goes.</summary>
    public TimeSpan MinimumAge { get; init; } = TimeSpan.Zero;
    /// <summary>
    /// Folders to clear. A segment may be "*" to match every folder at that level,
    /// e.g. Chrome\User Data\*\Cache for every Chrome profile.
    /// </summary>
    public required IReadOnlyList<string> Roots { get; init; }
}

public sealed record CleanupEstimate(CleanupCategory Category, IReadOnlyList<string> Folders, long Bytes, int Files);

public sealed record CleanupResult(long BytesFreed, int FilesRemoved, int FilesSkipped, IReadOnlyList<string> Categories);

/// <summary>The weekly tune-up: Clean up's usual choices and a fresh health check, once a week, at a quiet moment.</summary>
public sealed record TuneUpState
{
    public bool Enabled { get; init; }
    public DateTimeOffset? LastRun { get; init; }
    public string LastSummary { get; init; } = "";

    public static readonly TimeSpan Every = TimeSpan.FromDays(7);

    public bool IsDue(DateTimeOffset now) => Enabled && (LastRun is not { } last || now - last >= Every);

    public static string Summary(long bytesFreed, int newFindings) =>
        (bytesFreed > 0 ? $"Freed {FormatBytes(bytesFreed)}" : "Nothing to clear") + " · "
        + (newFindings == 0 ? "no new fixes" : newFindings == 1 ? "1 fix to look at" : $"{newFindings} fixes to look at");

    private static string FormatBytes(long b) => b >= 1L << 30 ? $"{b / (double)(1L << 30):0.#} GB" : b >= 1L << 20 ? $"{b / (double)(1L << 20):0} MB" : $"{b / 1024d:0} KB";
}

public sealed class TuneUpStore(string file)
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "tune-up.json");

    public TuneUpState Load()
    {
        try { return File.Exists(file) ? System.Text.Json.JsonSerializer.Deserialize<TuneUpState>(File.ReadAllText(file), Json) ?? new() : new(); }
        catch (Exception e) when (e is System.Text.Json.JsonException or IOException) { return new(); }
    }

    public void Save(TuneUpState s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(s, Json));
        File.Move(tmp, file, overwrite: true);
    }
}
