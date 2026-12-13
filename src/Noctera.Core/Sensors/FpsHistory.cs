using System.Text.Json;

namespace Noctera.Core.Sensors;

/// <summary>One measured play session, kept for the long run: game reports keep only the last 40 sessions.</summary>
public sealed record FpsPoint(string Game, DateTimeOffset When, double AvgFps, double LowFps, double Minutes);

/// <summary>A change that may have moved a game's frame rate: its settings matched, a fix applied.</summary>
public sealed record FpsMarker(DateTimeOffset When, string Label);

public sealed class FpsHistoryStore(string file)
{
    public const int Kept = 1000;
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "fps-history.json");

    public List<FpsPoint> Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<FpsPoint>>(File.ReadAllText(file), Json) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException) { return []; }
    }

    /// <summary>Adds sessions that measured a frame rate and are not kept yet; oldest go first past <see cref="Kept"/>.</summary>
    public void Add(IEnumerable<GameSession> sessions)
    {
        var all = Load();
        var known = all.Select(p => (p.Game, p.When)).ToHashSet();
        var added = false;
        foreach (var s in sessions)
        {
            if (s.Frames is not { AvgFps: > 0 } f || !known.Add((s.Game, s.Ended))) continue;
            all.Add(new FpsPoint(s.Game, s.Ended, Math.Round(f.AvgFps, 1), Math.Round(f.LowFps, 1), Math.Round(s.Length.TotalMinutes, 1)));
            added = true;
        }
        if (!added) return;
        all = all.OrderBy(p => p.When).TakeLast(Kept).ToList();
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all, Json));
        File.Move(tmp, file, overwrite: true);
    }
}

/// <summary>What a game's frame rate has done over time, in a sentence or two.</summary>
public sealed record FpsTrend(int Sessions, double Average, double Best, double LowestDip, string Summary, string? SinceChange)
{
    /// <summary>A real difference: frame rates move a few percent between sessions on their own.</summary>
    public const double Noticeable = 0.07;

    public static FpsTrend Of(IReadOnlyList<FpsPoint> points, IReadOnlyList<FpsMarker> markers)
    {
        var p = points.OrderBy(x => x.When).ToList();
        if (p.Count == 0) return new(0, 0, 0, 0, "No sessions measured yet.", null);
        // Longer sessions count for more: a 2-minute menu visit says less than an evening of play.
        static double Avg(IEnumerable<FpsPoint> s)
        {
            var l = s.ToList();
            var weight = l.Sum(x => Math.Max(1, x.Minutes));
            return weight <= 0 ? 0 : l.Sum(x => x.AvgFps * Math.Max(1, x.Minutes)) / weight;
        }
        var average = Avg(p);
        var summary = p.Count < 4
            ? $"{Plural(p.Count, "session")} so far. A few more and the trend shows."
            : Compare(Avg(p.TakeLast(Math.Min(5, p.Count / 2))), Avg(p.SkipLast(Math.Min(5, p.Count / 2)).TakeLast(5)),
                "Your last sessions ran {0} faster than the ones before.",
                "Your last sessions ran {0} slower than the ones before. Heat check and Game reports show what held it back.",
                "Steady: your last sessions ran about the same as the ones before.");

        string? since = null;
        // The latest change with sessions on both sides of it.
        foreach (var m in markers.OrderByDescending(m => m.When))
        {
            var before = p.Where(x => x.When < m.When).TakeLast(5).ToList();
            var after = p.Where(x => x.When >= m.When).Take(5).ToList();
            if (before.Count == 0 || after.Count == 0) continue;
            since = Compare(Avg(after), Avg(before),
                $"Since {m.Label} on {m.When.LocalDateTime:d MMMM}: {{0}} more frames a second.",
                $"Since {m.Label} on {m.When.LocalDateTime:d MMMM}: {{0}} fewer frames a second.",
                $"Since {m.Label} on {m.When.LocalDateTime:d MMMM}: about the same frame rate.");
            break;
        }
        return new(p.Count, Math.Round(average), p.Max(x => x.AvgFps), p.Min(x => x.LowFps), summary, since);
    }

    private static string Compare(double now, double then, string up, string down, string same)
    {
        if (then <= 0) return same;
        var change = (now - then) / then;
        return Math.Abs(change) < Noticeable ? same : string.Format(change > 0 ? up : down, $"{Math.Abs(change) * 100:0}%");
    }

    private static string Plural(int n, string word) => n == 1 ? $"One {word}" : $"{n} {word}s";
}
