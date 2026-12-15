using System.Text.RegularExpressions;
using Noctera.Core.Recap;

namespace Noctera.Core.Checkup;

/// <summary>
/// The grade over time. A quiet checkup runs once a day; when the grade drops a letter, a card says what changed, in the
/// checkup's own words. It only speaks when something really changed: no drop, no card.
/// </summary>
public static partial class GradeWatch
{
    private const string Letters = "ABCDF";

    /// <summary>True when <paramref name="now"/> is a worse letter than <paramref name="before"/>.</summary>
    public static bool Dropped(string? before, string now) =>
        before is { Length: 1 } && Letters.IndexOf(before[0]) is >= 0 and var b && Letters.IndexOf(now[0]) is var n && n > b;

    [GeneratedRegex(@"\d+([.,]\d+)?")]
    private static partial Regex Numbers();

    /// <summary>A reason without its numbers, so "5 start-up apps can wait" and "7 start-up apps can wait" are one kind.</summary>
    public static string Kind(string reason) => Numbers().Replace(reason, "#");

    /// <summary>The reasons that weren't there last time (by kind), most points first; all of them when nothing was kept.</summary>
    public static IReadOnlyList<CheckupReason> New(CheckupResult now, IReadOnlyList<string>? before)
    {
        var old = (before ?? []).Select(Kind).ToHashSet();
        var fresh = now.Reasons.Where(r => !old.Contains(Kind(r.Text))).OrderByDescending(r => r.Points).ToList();
        // Same kinds, but worse (more apps, more junk): the biggest reason is still the one to name.
        return fresh.Count > 0 ? fresh : now.Reasons.OrderByDescending(r => r.Points).ToList();
    }

    /// <summary>The card for a drop, or null when the grade didn't drop.</summary>
    public static SessionCard? Card(string? before, CheckupResult now, IReadOnlyList<string>? beforeReasons)
    {
        if (!Dropped(before, now.Grade)) return null;
        var reasons = New(now, beforeReasons);
        var note = reasons.FirstOrDefault() is { } top
            ? top.Text + (reasons.Count > 1 ? $", and {reasons.Count - 1} more." : ".") + (reasons.Any(r => r.AfinaCanFix) ? " Afina can fix it in one click." : "")
            : null;
        return new SessionCard("CHECKUP", $"From {before} to {now.Grade}", $"{now.Score} out of 100", [], note, "checkup");
    }
}
