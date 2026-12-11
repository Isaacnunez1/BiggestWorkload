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
