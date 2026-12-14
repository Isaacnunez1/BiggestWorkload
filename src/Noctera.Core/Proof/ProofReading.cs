namespace Noctera.Core.Proof;

/// <summary>One set of measurements taken on this PC at one moment.</summary>
public sealed record ProofReading
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DateTimeOffset TakenAt { get; init; } = DateTimeOffset.Now;
    /// <summary>Measured values keyed by <see cref="ProofMetric.Id"/>. A metric that could not be measured is absent.</summary>
    public Dictionary<string, double> Values { get; init; } = [];
    /// <summary>What the PC looked like at the time (memory speed, refresh rate, app used), for explaining changes.</summary>
    public Dictionary<string, string> Context { get; init; } = [];

    public double? this[string metricId] => Values.TryGetValue(metricId, out var v) ? v : null;
}

/// <summary>Something Proof measures, and which way is better.</summary>
public sealed record ProofMetric(string Id, string Name, string Unit, bool HigherIsBetter, string Explanation)
{
    public const string Startup = "startup";
    public const string CpuRender = "cpu-render";
    public const string Memory = "memory";
    public const string AppRender = "app-render";
    public const string Refresh = "refresh";
    public const string StartupApps = "startup-apps";
    public const string FreeSpace = "free-space";

    public static readonly IReadOnlyList<ProofMetric> All =
    [
        new(Startup, "Start-up", "s", false, "From switching on to the desktop, as Windows timed the last start."),
        new(CpuRender, "Processor render", "s", false, "Noctera renders a 4K marble image on every core. Best of three."),
        new(Memory, "Memory speed", "GB/s", true, "How fast the processor can copy through memory. Best of five."),
        new(AppRender, "App render", "s", false, "A fixed scene rendered in your own 3D app, on the processor."),
        new(Refresh, "Screen refresh", "Hz", true, "How many times a second your main screen redraws. Higher feels smoother."),
        new(StartupApps, "Apps at start-up", "apps", false, "Programs that start with Windows and run in the background. Fewer means a quicker, lighter PC."),
        new(FreeSpace, "Free space on C:", "GB", true, "Room left on the Windows drive. A nearly full drive slows Windows down."),
    ];

    public static ProofMetric Get(string id) => All.First(m => m.Id == id);

    public string FormatValue(double v) => Unit switch
    {
        "GB/s" => $"{v:0.0} GB/s",
        "Hz" => $"{v:0} Hz",
        "apps" => v == 1 ? "1 app" : $"{v:0} apps",
        "GB" => v >= 1000 ? $"{v / 1024:0.00} TB" : $"{v:0} GB",
        _ => v >= 100 ? $"{v:0} s" : $"{v:0.0} s",
    };
}

public enum ProofTrend { Same, Better, Worse }

/// <summary>How one metric moved between two readings.</summary>
public sealed record ProofChange(ProofMetric Metric, double Before, double After)
{
    /// <summary>Differences smaller than this are treated as normal run-to-run noise.</summary>
    public const double NoisePercent = 3;

    /// <summary>Improvement in percent: positive is better, whichever way the metric runs.</summary>
    public double PercentBetter =>
        Before == 0 ? 0 : (Metric.HigherIsBetter ? After - Before : Before - After) / Before * 100;

    public ProofTrend Trend => PercentBetter >= NoisePercent ? ProofTrend.Better
        : PercentBetter <= -NoisePercent ? ProofTrend.Worse
        : ProofTrend.Same;
}

public static class ProofComparison
{
    /// <summary>Metrics measured in both readings, in the standard order.</summary>
    public static IReadOnlyList<ProofChange> Compare(ProofReading before, ProofReading after) =>
        ProofMetric.All
            .Where(m => before[m.Id] is not null && after[m.Id] is not null)
            .Where(m => m.Id != ProofMetric.AppRender ||
                        before.Context.GetValueOrDefault("app") == after.Context.GetValueOrDefault("app"))
            .Select(m => new ProofChange(m, before[m.Id]!.Value, after[m.Id]!.Value))
            .ToList();
}
