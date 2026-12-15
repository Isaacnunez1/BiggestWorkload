using Noctera.Core.Proof;
using Noctera.Core.Restore;

namespace Noctera.Core.Recap;

/// <summary>
/// "What Afina did for you": everything Afina has done on this PC since it was installed, not just this year.
/// Only what was measured or recorded counts; a total with nothing behind it stays empty rather than guessed.
/// </summary>
public sealed record AfinaTotals
{
    public long BytesFreed { get; init; }
    /// <summary>Changes made and still in place (undone ones don't count).</summary>
    public int Changes { get; init; }
    public int Copies { get; init; }
    /// <summary>Windows start-up time: the first reading and the latest, in seconds.</summary>
    public (double From, double To)? Startup { get; init; }
    /// <summary>The game whose frame rate rose most, from its first measured session to its latest.</summary>
    public (string Game, double From, double To)? FpsGain { get; init; }
    public string? FirstGrade { get; init; }
    public string? LastGrade { get; init; }
    /// <summary>When Afina first did or measured something, for "since …".</summary>
    public DateTimeOffset? Since { get; init; }

    public double? StartupSecondsSaved => Startup is { } s && s.From - s.To >= 0.5 ? s.From - s.To : null;
    public double? FpsGained => FpsGain is { } g && g.To - g.From >= 1 ? g.To - g.From : null;
    public bool GradeImproved => FirstGrade is { } f && LastGrade is { } l && string.CompareOrdinal(l, f) < 0;
    public bool IsEmpty => BytesFreed == 0 && Changes == 0 && Copies == 0 && StartupSecondsSaved is null && FpsGained is null && LastGrade is null;

    public static AfinaTotals Build(IEnumerable<YearStats> years, IEnumerable<RestorePoint> points, IEnumerable<DateTime> copies,
        IEnumerable<ProofReading> proof, string? firstGrade, string? lastGrade)
    {
        var pointList = points.ToList();
        var copyList = copies.ToList();
        var startups = proof.Where(r => r[ProofMetric.Startup] is > 0).OrderBy(r => r.TakenAt).ToList();

        // Each game's first measured frame rate is from the earliest year it was measured, its latest from the newest.
        var spans = new Dictionary<string, (double First, double Last)>();
        foreach (var y in years.OrderBy(y => y.Year))
            foreach (var (game, f) in y.Fps)
                spans[game] = spans.TryGetValue(game, out var was) ? (was.First, f.Last) : (f.First, f.Last);
        var gain = spans.Where(s => s.Value.Last - s.Value.First >= 1).OrderByDescending(s => s.Value.Last - s.Value.First).FirstOrDefault();

        var starts = pointList.Select(p => p.CreatedAt)
            .Concat(startups.Take(1).Select(r => r.TakenAt))
            .ToList();
        if (copyList.Count > 0) starts.Add(new DateTimeOffset(copyList.Min()));

        return new AfinaTotals
        {
            BytesFreed = pointList.Sum(p => p.BytesFreed ?? 0),
            Changes = pointList.Count(p => p.CanUndo && p.UndoneAt is null),
            Copies = copyList.Count,
            Startup = startups.Count >= 2 ? (startups[0][ProofMetric.Startup]!.Value, startups[^1][ProofMetric.Startup]!.Value) : null,
            FpsGain = gain.Key is null ? null : (gain.Key, gain.Value.First, gain.Value.Last),
            FirstGrade = firstGrade,
            LastGrade = lastGrade,
            Since = starts.Count > 0 ? starts.Min() : null,
        };
    }
}
