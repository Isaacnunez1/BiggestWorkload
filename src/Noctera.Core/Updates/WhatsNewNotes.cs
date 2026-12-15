namespace Noctera.Core.Updates;

/// <summary>
/// Picks the lines of WhatsNew.txt the person hasn't seen yet. New lines are added at the top,
/// so everything above the newest line they last saw is new.
/// </summary>
public static class WhatsNewNotes
{
    /// <summary>When it isn't known what the person last saw: this many of the newest lines.</summary>
    public const int WhenUnknown = 3;
    /// <summary>At most this many lines in the note, even after a long time without updating.</summary>
    public const int Most = 8;

    public static IReadOnlyList<string> Lines(string text) =>
        (text ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();

    /// <summary>The lines added since <paramref name="lastSeen"/> (the newest line shown last time), newest first.</summary>
    public static IReadOnlyList<string> Since(IReadOnlyList<string> lines, string? lastSeen)
    {
        if (lines.Count == 0) return [];
        var i = lastSeen is null ? -1 : lines.ToList().IndexOf(lastSeen);
        return (i < 0 ? lines.Take(WhenUnknown) : lines.Take(Math.Min(i, Most))).ToList();
    }
}
