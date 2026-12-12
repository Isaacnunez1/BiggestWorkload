using System.Text.Json;

namespace Noctera.Core.Render;

/// <summary>How hard one app is working right now: shares of the whole processor and of the graphics card, 0 to 1.</summary>
public sealed record RenderSample(string App, double Cpu, double Gpu);

/// <summary>A render, from when the app started working flat out until it went quiet.</summary>
public sealed record RenderSession(string App, DateTimeOffset Started, DateTimeOffset? Ended = null, double PeakCpu = 0, double PeakGpu = 0)
{
    public TimeSpan Length(DateTimeOffset now) => (Ended ?? now) - Started;
    /// <summary>"CPU" or "GPU": which one did the work, for the history.</summary>
    public string UsedMost => PeakGpu > PeakCpu ? "graphics card" : "processor";
}

/// <summary>
/// Tells a render from ordinary work by how long the load lasts: a render app working flat out for
/// <see cref="StartAfter"/> is rendering; once it stays quiet for <see cref="EndAfter"/>, the render is done.
/// </summary>
public sealed class RenderDetector
{
    public static readonly string[] Apps =
        ["KeyShot", "Blender", "Rhino", "Cinema 4D", "3ds Max", "Maya", "Houdini", "Twinmotion", "Lumion", "Unreal Engine", "ZBrush", "Marvelous Designer"];

    public double BusyAt { get; init; } = 0.6;
    public double QuietAt { get; init; } = 0.15;
    public TimeSpan StartAfter { get; init; } = TimeSpan.FromSeconds(20);
    public TimeSpan EndAfter { get; init; } = TimeSpan.FromSeconds(20);

    private string? _busyApp;
    private DateTimeOffset? _busySince, _quietSince;
    private double _peakCpu, _peakGpu;

    public RenderSession? Current { get; private set; }

    /// <summary>Feeds the busiest render app's load (or null when none is open); returns a finished render, if one just ended.</summary>
    public RenderSession? Update(RenderSample? sample, DateTimeOffset now)
    {
        var busy = sample is not null && (sample.Cpu >= BusyAt || sample.Gpu >= BusyAt);
        var quiet = sample is null || (sample.Cpu < QuietAt && sample.Gpu < QuietAt);

        if (Current is { } render)
        {
            if (sample is not null && sample.App == render.App)
            {
                _peakCpu = Math.Max(_peakCpu, sample.Cpu);
                _peakGpu = Math.Max(_peakGpu, sample.Gpu);
            }
            // The app closing, or switching to another app, ends it at once; otherwise it has to stay quiet for a while.
            var gone = sample is null || sample.App != render.App;
            if (!quiet && !gone) { _quietSince = null; return null; }
            _quietSince ??= now;
            if (!gone && now - _quietSince < EndAfter) return null;
            var done = render with { Ended = _quietSince, PeakCpu = _peakCpu, PeakGpu = _peakGpu };
            Current = null;
            _quietSince = null;
            _busyApp = null;
            _busySince = null;
            return done;
        }

        if (!busy) { _busyApp = null; _busySince = null; return null; }
        if (_busyApp != sample!.App) { _busyApp = sample.App; _busySince = now; _peakCpu = _peakGpu = 0; }
        _peakCpu = Math.Max(_peakCpu, sample.Cpu);
        _peakGpu = Math.Max(_peakGpu, sample.Gpu);
        if (now - _busySince >= StartAfter) Current = new RenderSession(sample.App, _busySince!.Value);
        return null;
    }
}

public sealed record RenderWatchSettings
{
    public bool Enabled { get; init; } = true;
    /// <summary>Renders shorter than this finish without a note.</summary>
    public int NotifyAfterMinutes { get; init; } = 2;
}

public sealed class RenderWatchStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFolder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");

    private string SettingsFile => Path.Combine(folder, "render-watch.json");
    private string HistoryFile => Path.Combine(folder, "render-history.json");

    public RenderWatchSettings LoadSettings() => Read<RenderWatchSettings>(SettingsFile) ?? new();
    public void SaveSettings(RenderWatchSettings s) => Write(SettingsFile, s);
    public List<RenderSession> LoadHistory() => Read<List<RenderSession>>(HistoryFile) ?? [];

    /// <summary>Keeps the last 50 renders.</summary>
    public void Add(RenderSession s)
    {
        var all = LoadHistory();
        all.Insert(0, s);
        Write(HistoryFile, all.Take(50).ToList());
    }

    private static T? Read<T>(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<T>(File.ReadAllText(file), Json) : default; }
        catch (Exception e) when (e is JsonException or IOException) { return default; }
    }

    private static void Write<T>(string file, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(value, Json));
        File.Move(tmp, file, overwrite: true);
    }
}
