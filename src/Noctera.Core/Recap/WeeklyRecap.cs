using Noctera.Core.Restore;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;

namespace Noctera.Core.Recap;

/// <summary>The last seven days on this PC, in a few figures: play, clean up, changes, copies and focus.</summary>
public sealed record WeeklyRecap
{
    public DateTimeOffset From { get; init; }
    public DateTimeOffset To { get; init; }
    public int Sessions { get; init; }
    public TimeSpan PlayTime { get; init; }
    /// <summary>The game played longest this week.</summary>
    public string? TopGame { get; init; }
    public TimeSpan TopGameTime { get; init; }
    /// <summary>The best measured frame rate this week, and in which game.</summary>
    public string? BestFpsGame { get; init; }
    public double? BestFps { get; init; }
    /// <summary>Game sessions where the PC ran too hot.</summary>
    public int HotSessions { get; init; }
    public long BytesFreed { get; init; }
    /// <summary>Changes Noctera made that can be undone (each has a restore point).</summary>
    public int Changes { get; init; }
    /// <summary>Project snapshot copies taken.</summary>
    public int Copies { get; init; }
    /// <summary>Time in work modes (a game or creative app with priority).</summary>
    public TimeSpan FocusTime { get; init; }

    public bool IsEmpty => Sessions == 0 && BytesFreed == 0 && Changes == 0 && Copies == 0 && FocusTime < TimeSpan.FromMinutes(1);

    public static readonly TimeSpan Week = TimeSpan.FromDays(7);

    public static WeeklyRecap Build(DateTimeOffset now, IEnumerable<GameSession> games, IEnumerable<RestorePoint> points,
        IEnumerable<DateTime> copies, IEnumerable<WorkModeHistoryEntry> focus)
    {
        var from = now - Week;
        bool In(DateTimeOffset t) => t > from && t <= now;
        var week = games.Where(g => In(g.Ended)).ToList();
        var top = week.GroupBy(g => g.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => (Game: g.First().Game, Time: g.Aggregate(TimeSpan.Zero, (t, s) => t + s.Length)))
            .OrderByDescending(g => g.Time).FirstOrDefault();
        var best = week.Where(g => g.Frames is not null).OrderByDescending(g => g.Frames!.AvgFps).FirstOrDefault();
        var recent = points.Where(p => In(p.CreatedAt)).ToList();
        return new WeeklyRecap
        {
            From = from,
            To = now,
            Sessions = week.Count,
            PlayTime = week.Aggregate(TimeSpan.Zero, (t, s) => t + s.Length),
            TopGame = top.Game,
            TopGameTime = top.Time,
            BestFpsGame = best?.Game,
            BestFps = best?.Frames?.AvgFps,
            HotSessions = week.Count(g => g.Rating == GameRating.TooHot),
            BytesFreed = recent.Sum(p => p.BytesFreed ?? 0),
            Changes = recent.Count(p => p.CanUndo && p.UndoneAt is null),
            Copies = copies.Count(t => In(new DateTimeOffset(t))),
            FocusTime = focus.Where(f => In(f.Ended)).Aggregate(TimeSpan.Zero, (t, f) => t + (f.Ended - f.Started)),
        };
    }
}

/// <summary>When the weekly note is due: Sunday from 6 pm, or the first time Noctera runs after that, once a week.</summary>
public static class RecapSchedule
{
    public static DateTime LastSundayEvening(DateTime now)
    {
        var sunday = now.Date.AddDays(-(int)now.DayOfWeek).AddHours(18);
        return sunday > now ? sunday.AddDays(-7) : sunday;
    }

    public static bool IsDue(DateTime now, DateTime? lastShown) =>
        lastShown is not { } last || last < LastSundayEvening(now);
}
