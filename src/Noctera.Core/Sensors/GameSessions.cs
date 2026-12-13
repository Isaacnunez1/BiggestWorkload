using System.Text.Json;

namespace Noctera.Core.Sensors;

/// <summary>
/// One play session, summed up from readings taken every few seconds: how hard the graphics card and processor worked,
/// how hot the card got, and whether anything held the game back. Frame rates are not measured: that needs administrator rights.
/// </summary>
public sealed record GameSession
{
    public string Game { get; init; } = "";
    public DateTimeOffset Started { get; init; }
    public DateTimeOffset Ended { get; init; }
    public int Readings { get; init; }
    public double? GpuUseAvg { get; init; }
    public double? GpuUsePeak { get; init; }
    public double? GpuTempAvg { get; init; }
    public double? GpuTempPeak { get; init; }
    public double? GpuPowerAvg { get; init; }
    public double? CpuUseAvg { get; init; }
    public double? CpuUsePeak { get; init; }
    /// <summary>Share of readings where the graphics card slowed itself for heat or power delivery.</summary>
    public double GpuHotShare { get; init; }
    public double CpuHotShare { get; init; }

    /// <summary>The game's busiest thread (or the busiest logical processor). Null in reports from before v0.1.36,
    /// whose processor figure counted turbo boost and read 100% on most PCs, so it is not shown.</summary>
    public double? BusiestThreadAvg { get; init; }
    public double? BusiestThreadPeak { get; init; }

    public TimeSpan Length => Ended - Started;

    public GameRating Rating
    {
        get
        {
            if (GpuHotShare >= 0.1 || CpuHotShare >= 0.1) return GameRating.TooHot;
            if (GpuUseAvg is not { } gpu) return GameRating.Unknown;
            if (gpu >= 90) return GameRating.GpuMaxed;
            if (BusiestThreadAvg >= 85 && gpu < 75) return GameRating.CpuLimited;
            if (gpu < 70) return GameRating.Headroom;
            return GameRating.Balanced;
        }
    }

    /// <summary>A few words anyone can read at a glance.</summary>
    public string Headline => Rating switch
    {
        GameRating.TooHot => "Ran too hot",
        GameRating.GpuMaxed => "Working at full power",
        GameRating.CpuLimited => "Held back by the processor",
        GameRating.Headroom => "Easy for your PC",
        GameRating.Balanced => "Running well",
        _ => "Not enough to go on",
    };

    /// <summary>What that means for the person playing, in one or two plain sentences.</summary>
    public string Explanation => Rating switch
    {
        GameRating.TooHot when GpuHotShare >= 0.1 => "The graphics card got hot and slowed itself down, so the game ran slower than it could. Clean its fans and check the case has airflow; Heat check shows it live.",
        GameRating.TooHot => "The processor got hot and slowed itself down, so the game ran slower than it could. Check the processor cooler.",
        GameRating.GpuMaxed => "The graphics card gave the game everything it had. That is normal and good. For more frames, lower the graphics settings.",
        GameRating.CpuLimited => "The graphics card was waiting on the processor. Lowering graphics settings won't add frames; turning view distance or player count down will. Raising graphics quality is nearly free.",
        GameRating.Headroom => "Your PC wasn't working hard: the game had power to spare. You could raise the graphics settings and still run smoothly.",
        GameRating.Balanced => "Your PC was busy but kept up comfortably. Nothing held the game back.",
        _ => "The graphics card couldn't be read on this PC, so there isn't enough to judge this session.",
    };
}

public enum GameRating { Unknown, Headroom, Balanced, GpuMaxed, CpuLimited, TooHot }

/// <summary>Collects readings while a game runs.</summary>
public sealed class GameSessionRecorder(string game, DateTimeOffset started)
{
    private readonly List<HeatReading> _readings = [];
    public string Game { get; } = game;
    public DateTimeOffset Started { get; } = started;

    public void Add(HeatReading r) => _readings.Add(r);

    public GameSession Finish(DateTimeOffset ended)
    {
        static double? Avg(IEnumerable<double?> v) { var l = v.OfType<double>().ToList(); return l.Count == 0 ? null : Math.Round(l.Average(), 1); }
        static double? Max(IEnumerable<double?> v) { var l = v.OfType<double>().ToList(); return l.Count == 0 ? null : Math.Round(l.Max(), 1); }
        var gpu = _readings.Select(r => r.Gpu).ToList();
        var n = Math.Max(1, _readings.Count);
        return new GameSession
        {
            Game = Game,
            Started = Started,
            Ended = ended,
            Readings = _readings.Count,
            GpuUseAvg = Avg(gpu.Select(g => g?.UsePercent)),
            GpuUsePeak = Max(gpu.Select(g => g?.UsePercent)),
            GpuTempAvg = Avg(gpu.Select(g => g?.TempC)),
            GpuTempPeak = Max(gpu.Select(g => g?.TempC)),
            GpuPowerAvg = Avg(gpu.Select(g => g?.PowerW)),
            CpuUseAvg = Avg(_readings.Select(r => r.CpuUsePercent)),
            CpuUsePeak = Max(_readings.Select(r => r.CpuUsePercent)),
            BusiestThreadAvg = Avg(_readings.Select(r => r.BusiestThreadPercent)),
            BusiestThreadPeak = Max(_readings.Select(r => r.BusiestThreadPercent)),
            GpuHotShare = (double)gpu.Count(g => g is not null && (g.Limits & (GpuLimit.Thermal | GpuLimit.PowerBrake)) != 0) / n,
            CpuHotShare = (double)_readings.Count(r => r.CpuThermalLimit == true) / n,
        };
    }
}

public sealed class GameSessionStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "game-sessions.json");

    public List<GameSession> Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<List<GameSession>>(File.ReadAllText(file), Json) ?? [] : []; }
        catch (Exception e) when (e is JsonException or IOException) { return []; }
    }

    /// <summary>Keeps the last 40 sessions.</summary>
    public void Add(GameSession s)
    {
        var all = Load();
        all.Insert(0, s);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(all.Take(40).ToList(), Json));
        File.Move(tmp, file, overwrite: true);
    }
}
