namespace Noctera.Core.Restore;

/// <summary>What a change replaced, saved before the change is made, so it can be put back.</summary>
public sealed record RestorePoint
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.Now;
    /// <summary>The fix handler that made the change and knows how to undo it.</summary>
    public required string Action { get; init; }
    /// <summary>What people see in the list, e.g. "Display refresh rate".</summary>
    public required string Title { get; init; }
    /// <summary>Before and after, in words, e.g. "60 Hz → 165 Hz".</summary>
    public required string Change { get; init; }
    /// <summary>Whatever the handler needs to put things back.</summary>
    public IReadOnlyDictionary<string, string> Previous { get; init; } = new Dictionary<string, string>();
    public DateTimeOffset? UndoneAt { get; init; }
    /// <summary>
    /// False for changes that are recorded but cannot be reversed, such as clearing caches
    /// (the files are gone; apps rebuild them). The list says so instead of offering Undo.
    /// </summary>
    public bool CanUndo { get; init; } = true;
    /// <summary>For a clean up: how much space it freed, for the weekly recap.</summary>
    public long? BytesFreed { get; init; }
    /// <summary>The finding a fix was for (rule and subject), so Guardian can tell when the setting was changed back.</summary>
    public string? RuleId { get; init; }
    public string? Subject { get; init; }
}
