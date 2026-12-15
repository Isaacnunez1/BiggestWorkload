using System.Globalization;
using Noctera.Core.Sensors;

namespace Noctera.Core.Recap;

/// <summary>One figure on a session card: "141" over "AVERAGE FPS", with how it compares to usual.</summary>
public sealed record CardStat(string Value, string Label, string? Change = null, bool Good = true);

/// <summary>The small card Afina shows when a game or a work session ends.</summary>
public sealed record SessionCard(string Eyebrow, string Title, string Subtitle, IReadOnlyList<CardStat> Stats, string? Note, string Link);

public static class SessionCards
{
    /// <summary>Shorter games get no card: a launcher opened by mistake, a quick look at a menu.</summary>
    public static readonly TimeSpan ShortestGame = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan ShortestWork = TimeSpan.FromMinutes(10);
    /// <summary>How far back "your usual" looks.</summary>
    public static readonly TimeSpan Usual = TimeSpan.FromDays(30);

    private static string Duration(TimeSpan t) =>
        t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalHours} h {t.Minutes} min";

    private static string Pct(double change) => (change > 0 ? "+" : "−") + Math.Abs(Math.Round(change * 100)).ToString(CultureInfo.InvariantCulture) + "%";

    /// <summary>A long session counts for more than a 2-minute menu visit.</summary>
    private static double Weighted(IReadOnlyList<FpsPoint> p, Func<FpsPoint, double> value) =>
        p.Sum(x => value(x) * Math.Max(1, x.Minutes)) / p.Sum(x => Math.Max(1, x.Minutes));

    /// <summary>
    /// The card for a game that just closed. <paramref name="history"/> is the FPS history (it may already hold this
    /// session); <paramref name="quieted"/> is how many background apps Game mode slowed while it ran.
    /// </summary>
    public static SessionCard Game(GameSession done, IReadOnlyList<FpsPoint> history, int quieted, bool firstTime = false)
    {
        var earlier = history
            .Where(p => p.Game == done.Game && p.When < done.Ended.AddSeconds(-1) && p.When >= done.Ended - Usual && p.AvgFps > 0)
            .ToList();
        var stats = new List<CardStat>();
        string? note = null;
        if (done.Frames is { AvgFps: > 0 } f)
        {
            stats.Add(Compare(f.AvgFps, earlier.Count >= 2 ? Weighted(earlier, p => p.AvgFps) : null, "AVERAGE FPS"));
            if (f.LowFps > 0) stats.Add(Compare(f.LowFps, earlier.Count(p => p.LowFps > 0) >= 2 ? Weighted(earlier.Where(p => p.LowFps > 0).ToList(), p => p.LowFps) : null, "WORST MOMENTS"));
            if (earlier.Count >= 3 && f.AvgFps > earlier.Max(p => p.AvgFps)) note = $"Your smoothest {done.Game} session in 30 days.";
        }
        if (done.GpuTempPeak is { } t) stats.Add(new CardStat($"{t:0}°C", "GPU AT MOST", null, t < 83));
        if (quieted > 0) stats.Add(new CardStat(quieted.ToString(CultureInfo.InvariantCulture), quieted == 1 ? "APP KEPT QUIET" : "APPS KEPT QUIET"));
        if (note is null && done.Rating is GameRating.TooHot or GameRating.Struggling or GameRating.CpuLimited) note = done.Headline + ". Game reports says what to try.";
        if (note is null && stats.FirstOrDefault()?.Change is { } c && c.StartsWith('−')) note = "Lower than usual. Game reports shows what changed.";
        if (firstTime && note is null) note = $"First time Afina has seen {done.Game}. Every session from now on is compared with this one.";
        return new SessionCard(firstTime ? "NEW GAME" : "GAME OVER", done.Game, Duration(done.Length) + " played", stats, note, "reports");
    }

    private static CardStat Compare(double now, double? usual, string label)
    {
        var value = Math.Round(now).ToString(CultureInfo.InvariantCulture);
        if (usual is not { } u || u <= 0) return new CardStat(value, label);
        var change = (now - u) / u;
        return Math.Abs(change) < FpsTrend.Noticeable
            ? new CardStat(value, label, "your usual")
            : new CardStat(value, label, Pct(change) + " vs usual", change > 0);
    }

    /// <summary>The card for a creative app's work session that just ended.</summary>
    public static SessionCard Work(string app, TimeSpan length, int copies, int crashCopies, int quieted, bool autoSaveOn)
    {
        var stats = new List<CardStat>();
        if (autoSaveOn) stats.Add(new CardStat(copies.ToString(CultureInfo.InvariantCulture), copies == 1 ? "COPY KEPT" : "COPIES KEPT"));
        if (crashCopies > 0) stats.Add(new CardStat(crashCopies.ToString(CultureInfo.InvariantCulture), crashCopies == 1 ? "CRASH BACKUP" : "CRASH BACKUPS"));
        if (quieted > 0) stats.Add(new CardStat(quieted.ToString(CultureInfo.InvariantCulture), quieted == 1 ? "APP KEPT QUIET" : "APPS KEPT QUIET"));
        var note = !autoSaveOn ? "Auto-save is off. Turn it on and Afina keeps copies of your work as you go."
            : copies == 0 ? "Nothing new to copy this time: the files didn't change."
            : "Every copy is in Auto-save, ready to bring back.";
        return new SessionCard(autoSaveOn ? "WORK SAVED" : "WORK DONE", app, Duration(length) + " of work", stats, note, "snapshots");
    }
}
