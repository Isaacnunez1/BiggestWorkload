using System.Text.Json;
using Noctera.Core.Proof;
using Noctera.Core.Restore;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;

namespace Noctera.Core.Recap;

/// <summary>A game's frame rate over the year: the first and last measured sessions, and the best.</summary>
public sealed record FpsSpan(double First, double Last, double Best);

/// <summary>
/// The year's running totals, kept apart from the recent-session lists (which hold only the last few dozen),
/// so Noctera Wrapped covers the whole year. Added to as each game session and work mode ends.
/// </summary>
public sealed record YearStats
{
    public int Year { get; init; }
    public int Sessions { get; init; }
    public int HotSessions { get; init; }
    /// <summary>Minutes played, per game.</summary>
    public Dictionary<string, double> GameMinutes { get; init; } = [];
    /// <summary>Measured frame rates, per game.</summary>
    public Dictionary<string, FpsSpan> Fps { get; init; } = [];
    /// <summary>Minutes in the Creative work mode, per app.</summary>
    public Dictionary<string, double> CreativeMinutes { get; init; } = [];

    public YearStats With(GameSession s)
    {
        var minutes = new Dictionary<string, double>(GameMinutes);
        minutes[s.Game] = minutes.GetValueOrDefault(s.Game) + s.Length.TotalMinutes;
        var fps = new Dictionary<string, FpsSpan>(Fps);
        if (s.Frames is { AvgFps: > 0 } f)
            fps[s.Game] = fps.TryGetValue(s.Game, out var was)
                ? was with { Last = f.AvgFps, Best = Math.Max(was.Best, f.AvgFps) }
                : new FpsSpan(f.AvgFps, f.AvgFps, f.AvgFps);
        return this with
        {
            Sessions = Sessions + 1, HotSessions = HotSessions + (s.Rating == GameRating.TooHot ? 1 : 0),
            GameMinutes = minutes, Fps = fps,
        };
    }

    public YearStats With(WorkModeHistoryEntry e)
    {
        if (e.Kind != WorkModeKind.Creative) return this;
        var minutes = new Dictionary<string, double>(CreativeMinutes);
        minutes[e.Trigger] = minutes.GetValueOrDefault(e.Trigger) + (e.Ended - e.Started).TotalMinutes;
        return this with { CreativeMinutes = minutes };
    }

    /// <summary>A full year for demo mode and the site's pictures.</summary>
    public static YearStats Sample(int year) => new()
    {
        Year = year, Sessions = 214, HotSessions = 0,
        GameMinutes = new() { ["Roblox"] = 9_840, ["Fortnite"] = 3_120, ["Minecraft"] = 1_450 },
        Fps = new() { ["Roblox"] = new(118, 161, 174), ["Fortnite"] = new(142, 158, 171) },
        CreativeMinutes = new() { ["Rhino"] = 11_400, ["Blender"] = 2_260 },
    };
}

/// <summary>One small JSON file per year, beside Noctera's other files.</summary>
public sealed class YearStatsStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private string File(int year) => Path.Combine(folder, $"year-{year}.json");

    public YearStats Load(int year)
    {
        try
        {
            return System.IO.File.Exists(File(year))
                ? JsonSerializer.Deserialize<YearStats>(System.IO.File.ReadAllText(File(year)), Json) ?? new() { Year = year }
                : new() { Year = year };
        }
        catch (Exception e) when (e is JsonException or IOException) { return new() { Year = year }; }
    }

    /// <summary>Every year kept so far, for the all-time totals.</summary>
    public IReadOnlyList<YearStats> LoadAll()
    {
        try
        {
            if (!Directory.Exists(folder)) return [];
            return Directory.GetFiles(folder, "year-*.json")
                .Select(f => int.TryParse(Path.GetFileNameWithoutExtension(f)["year-".Length..], out var y) ? y : 0)
                .Where(y => y > 2000).Select(Load).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    public void Add(GameSession s) => Update(s.Ended.LocalDateTime.Year, y => y.With(s));
    public void Add(WorkModeHistoryEntry e) => Update(e.Ended.LocalDateTime.Year, y => y.With(e));

    private void Update(int year, Func<YearStats, YearStats> change)
    {
        try
        {
            var next = change(Load(year));
            Directory.CreateDirectory(folder);
            var tmp = File(year) + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(next, Json));
            System.IO.File.Move(tmp, File(year), overwrite: true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

/// <summary>The title on the card: what kind of year it was on this PC.</summary>
public sealed record WrappedPersona(string Title, string Line);

/// <summary>Noctera Wrapped: the year on this PC, and what Noctera did for it, to share.</summary>
public sealed record Wrapped
{
    public int Year { get; init; }
    public TimeSpan PlayTime { get; init; }
    public int Sessions { get; init; }
    public string? TopGame { get; init; }
    public TimeSpan TopGameTime { get; init; }
    public TimeSpan CreativeTime { get; init; }
    public string? TopApp { get; init; }
    /// <summary>The game whose frame rate rose most, from its first measured session of the year to its last.</summary>
    public (string Game, double From, double To)? FpsGain { get; init; }
    public (string Game, double Fps)? BestFps { get; init; }
    public int HotSessions { get; init; }
    /// <summary>Windows start-up time, the year's first reading and its latest.</summary>
    public (double From, double To)? Startup { get; init; }
    public (double From, double To)? Render { get; init; }
    public long BytesFreed { get; init; }
    public int Changes { get; init; }
    public int Copies { get; init; }
    public WrappedPersona Persona { get; init; } = Personas.FreshStart;

    public double? StartupFasterPercent => Startup is { From: > 0 } s && s.To < s.From ? (s.From - s.To) / s.From * 100 : null;
    public double? RenderFasterPercent => Render is { From: > 0 } r && r.To < r.From ? (r.From - r.To) / r.From * 100 : null;
    public bool IsEmpty => Sessions == 0 && CreativeTime < TimeSpan.FromMinutes(1) && BytesFreed == 0 && Changes == 0 && Copies == 0;

    /// <summary>Wrapped is offered from 1 December to 15 January (for the year just ended).</summary>
    public static int? SeasonYear(DateTime today) =>
        today.Month == 12 ? today.Year : today.Month == 1 && today.Day <= 15 ? today.Year - 1 : null;

    public static Wrapped Build(YearStats stats, IEnumerable<RestorePoint> points, IEnumerable<DateTime> copies, IEnumerable<ProofReading> proof)
    {
        var year = stats.Year;
        bool In(DateTimeOffset t) => t.LocalDateTime.Year == year;
        var top = stats.GameMinutes.OrderByDescending(g => g.Value).FirstOrDefault();
        var app = stats.CreativeMinutes.OrderByDescending(a => a.Value).FirstOrDefault();
        var gain = stats.Fps.Where(f => f.Value.Last - f.Value.First >= 1).OrderByDescending(f => f.Value.Last - f.Value.First).FirstOrDefault();
        var best = stats.Fps.OrderByDescending(f => f.Value.Best).FirstOrDefault();
        var readings = proof.Where(r => In(r.TakenAt)).OrderBy(r => r.TakenAt).ToList();
        (double, double)? Span(string id)
        {
            var with = readings.Where(r => r[id] is not null).ToList();
            return with.Count >= 2 ? (with[0][id]!.Value, with[^1][id]!.Value) : null;
        }
        var render = Span(ProofMetric.AppRender) ?? Span(ProofMetric.CpuRender);
        var recent = points.Where(p => In(p.CreatedAt)).ToList();
        var w = new Wrapped
        {
            Year = year,
            Sessions = stats.Sessions,
            PlayTime = TimeSpan.FromMinutes(stats.GameMinutes.Values.Sum()),
            TopGame = top.Key,
            TopGameTime = TimeSpan.FromMinutes(top.Value),
            CreativeTime = TimeSpan.FromMinutes(stats.CreativeMinutes.Values.Sum()),
            TopApp = app.Key,
            FpsGain = gain.Key is null ? null : (gain.Key, gain.Value.First, gain.Value.Last),
            BestFps = best.Key is null ? null : (best.Key, best.Value.Best),
            HotSessions = stats.HotSessions,
            Startup = Span(ProofMetric.Startup),
            Render = render,
            BytesFreed = recent.Sum(p => p.BytesFreed ?? 0),
            Changes = recent.Count(p => p.CanUndo && p.UndoneAt is null),
            Copies = copies.Count(t => t.Year == year),
        };
        return w with { Persona = Personas.For(w) };
    }
}

public static class Personas
{
    public static readonly WrappedPersona FrameChaser = new("Frame Chaser", "Every frame counted. Yours went up.");
    public static readonly WrappedPersona RenderMonk = new("Render Monk", "Long hours, steady hands, nothing lost.");
    public static readonly WrappedPersona IceCold = new("Ice Cold", "Played hard all year and never ran hot.");
    public static readonly WrappedPersona CleanFreak = new("Clean Freak", "A spotless PC, kept that way.");
    public static readonly WrappedPersona FreshStart = new("Fresh Start", "The first chapter on this PC.");

    /// <summary>
    /// Creative time ahead of play time makes a Render Monk. Among players: a frame-rate gain of 5 or more makes a Frame Chaser,
    /// a year of play without a hot session an Ice Cold, otherwise a Frame Chaser. Little play or creative time, but plenty
    /// cleaned or tuned, makes a Clean Freak.
    /// </summary>
    public static WrappedPersona For(Wrapped w)
    {
        var busy = w.PlayTime + w.CreativeTime >= TimeSpan.FromHours(5);
        if (busy && w.CreativeTime > w.PlayTime) return RenderMonk;
        if (busy && w.FpsGain is { } g && g.To - g.From >= 5) return FrameChaser;
        if (busy && w.Sessions >= 10 && w.HotSessions == 0) return IceCold;
        if (busy) return FrameChaser;
        if (w.BytesFreed >= 10L * 1024 * 1024 * 1024 || w.Changes >= 5) return CleanFreak;
        return FreshStart;
    }
}
