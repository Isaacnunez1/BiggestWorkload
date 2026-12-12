using System.Text.Json;

namespace Noctera.Core.Sensors;

/// <summary>
/// One play session, summed up from readings taken every few seconds: how hard the graphics card and processor worked,
/// how hot the card got, and whether anything slowed it down. Frame rates are not measured: that needs administrator rights.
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

    public TimeSpan Length => Ended - Started;

    /// <summary>What set the pace, in plain words.</summary>
    public string Verdict
    {
        get
        {
            if (GpuHotShare >= 0.1) return "The graphics card slowed itself down because it got hot. Check its fans and airflow; Heat check shows it live.";
            if (CpuHotShare >= 0.1) return "The processor slowed itself down because it got hot. Check the processor cooler.";
            if (GpuUseAvg is not { } gpu) return "Graphics card load could not be read on this PC, so only the processor is shown.";
            if (gpu >= 90) return "The graphics card set the pace, working flat out. That is ideal: the game gets everything it has.";
            if (CpuUsePeak >= 85 && gpu < 75) return "The processor set the pace: the graphics card was waiting for it. Higher graphics settings would cost little here.";
            if (gpu < 70) return "Both had room to spare, so the frame cap set the pace. The game was smooth with headroom left.";
            return "A balanced session: neither part was the clear limit.";
        }
    }
}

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
