using System.Globalization;

namespace Noctera.Core.Sensors;

/// <summary>Why NVIDIA says the card is running below full speed right now.</summary>
[Flags]
public enum GpuLimit
{
    None = 0,
    Idle = 1,
    PowerCap = 2,       // at its power limit: normal under full load
    Thermal = 4,        // slowed down because it is hot
    PowerBrake = 8,     // the power supply or cable asked it to slow down
    Other = 16,
}

public sealed record GpuReading(double? TempC, double? ClockMhz, double? MaxClockMhz, double? PowerW, double? PowerLimitW, double? UsePercent, double? FanPercent, GpuLimit Limits);

/// <summary>
/// One moment. CPU speed is Windows' "% processor performance": 100 is the rated base clock,
/// so 180 on a 3 GHz chip means about 5.4 GHz. Temperatures for the CPU are not read: Windows
/// has no way to read them without installing a kernel driver.
/// </summary>
/// <param name="BusiestThreadPercent">How busy the single busiest processor thread was (0-100): the game's own busiest
/// thread when Windows lets us read it, otherwise the busiest logical processor. Games lean on one or two threads, so this,
/// not the all-core figure, shows whether the processor was holding a game back.</param>
public sealed record HeatReading(DateTime Time, double? CpuUsePercent, double? CpuPerformancePercent, double? CpuBaseMhz, bool? CpuThermalLimit, GpuReading? Gpu,
    double? BusiestThreadPercent = null)
{
    public double? CpuMhz => CpuPerformancePercent is { } p && CpuBaseMhz is { } b ? p / 100 * b : null;
}

public static class NvidiaSmi
{
    /// <summary>Fields asked of nvidia-smi, in order. Newer drivers call throttle reasons "event reasons".</summary>
    public static string Query(bool eventReasons)
    {
        var r = eventReasons ? "clocks_event_reasons" : "clocks_throttle_reasons";
        return "temperature.gpu,clocks.gr,clocks.max.gr,power.draw,power.limit,utilization.gpu,fan.speed," +
               $"{r}.gpu_idle,{r}.sw_power_cap,{r}.hw_slowdown,{r}.hw_thermal_slowdown,{r}.sw_thermal_slowdown,{r}.hw_power_brake_slowdown";
    }

    /// <summary>Parses the first line of <c>--format=csv,noheader,nounits</c> output; null if it is not that.</summary>
    public static GpuReading? Parse(string output)
    {
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault();
        if (line is null) return null;
        var f = line.Split(',').Select(s => s.Trim()).ToArray();
        if (f.Length < 13) return null;
        static double? N(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
        static bool A(string s) => s.Equals("Active", StringComparison.OrdinalIgnoreCase);
        if (N(f[0]) is null && N(f[1]) is null) return null;

        var limits = GpuLimit.None;
        if (A(f[7])) limits |= GpuLimit.Idle;
        if (A(f[8])) limits |= GpuLimit.PowerCap;
        if (A(f[10]) || A(f[11])) limits |= GpuLimit.Thermal;
        if (A(f[12])) limits |= GpuLimit.PowerBrake;
        if (A(f[9]) && !limits.HasFlag(GpuLimit.Thermal) && !limits.HasFlag(GpuLimit.PowerBrake)) limits |= GpuLimit.Other;
        return new GpuReading(N(f[0]), N(f[1]), N(f[2]), N(f[3]), N(f[4]), N(f[5]), N(f[6]), limits);
    }
}

public enum HeatTone { Good, Note, Warning }
public sealed record HeatVerdict(HeatTone Tone, string Title, string Detail);

public sealed record HeatSummary(
    TimeSpan Length, int Samples, double? GpuPeakC, double? GpuPeakW, double? GpuTopMhz,
    double? CpuTopMhz, double? CpuLoadedStartMhz, double? CpuLoadedEndMhz, IReadOnlyList<HeatVerdict> Verdicts);

/// <summary>Turns a recording into plain findings.</summary>
public static class HeatAnalyzer
{
    public const double LoadedCpu = 70;      // % use that counts as "working hard"
    public const double LoadedGpu = 60;
    public const double GpuHotC = 83;        // NVIDIA cards start pulling clocks back around here

    public static HeatSummary Summarise(IReadOnlyList<HeatReading> readings)
    {
        var verdicts = new List<HeatVerdict>();
        if (readings.Count == 0) return new HeatSummary(TimeSpan.Zero, 0, null, null, null, null, null, null, verdicts);
        var length = readings[^1].Time - readings[0].Time;

        // GPU
        var gpu = readings.Where(r => r.Gpu is not null).Select(r => r.Gpu!).ToList();
        var gpuLoaded = gpu.Where(g => g.UsePercent >= LoadedGpu).ToList();
        double? gpuPeak = gpu.Max(g => g.TempC), gpuW = gpu.Max(g => g.PowerW), gpuMhz = gpu.Max(g => g.ClockMhz);
        if (gpuLoaded.Count > 0)
        {
            var thermal = gpuLoaded.Count(g => g.Limits.HasFlag(GpuLimit.Thermal));
            var brake = gpuLoaded.Count(g => g.Limits.HasFlag(GpuLimit.PowerBrake));
            var cap = gpuLoaded.Count(g => g.Limits.HasFlag(GpuLimit.PowerCap));
            if (thermal > 0)
                verdicts.Add(new(HeatTone.Warning, $"The graphics card slowed itself down from heat {Share(thermal, gpuLoaded.Count)} of the time it was busy",
                    $"It reached {gpuPeak:0} °C. Clean dust from its fans, give the case more airflow, or set a more aggressive fan curve."));
            else if (gpuPeak >= GpuHotC)
                verdicts.Add(new(HeatTone.Note, $"The graphics card ran hot, up to {gpuPeak:0} °C",
                    "It did not slow down, but it is near the point where it would. More case airflow helps."));
            else
                verdicts.Add(new(HeatTone.Good, $"The graphics card stayed cool: {gpuPeak:0} °C at most",
                    "It never slowed down because of heat."));
            if (brake > 0)
                verdicts.Add(new(HeatTone.Warning, "The power supply asked the graphics card to slow down",
                    "This points at the power cable or power supply. Check the card's power connector is pushed fully in."));
            if (cap > gpuLoaded.Count / 2)
                verdicts.Add(new(HeatTone.Good, "The graphics card spent its full power budget",
                    $"Up to {gpuW:0} W. That is how it is meant to run under full load, not a problem."));
        }
        else if (gpu.Count > 0)
            verdicts.Add(new(HeatTone.Note, "The graphics card was never busy", $"It peaked at {gpuPeak:0} °C. Record while rendering or playing to test it under load."));

        // CPU: compare the first and last minutes spent working hard.
        var cpuLoaded = readings.Where(r => r.CpuUsePercent >= LoadedCpu && r.CpuMhz is not null).ToList();
        double? start = null, end = null;
        if (cpuLoaded.Count >= 10)
        {
            var window = Math.Max(5, cpuLoaded.Count / 6);
            start = cpuLoaded.Take(window).Average(r => r.CpuMhz!.Value);
            end = cpuLoaded.TakeLast(window).Average(r => r.CpuMhz!.Value);
            var drop = 1 - end.Value / start.Value;
            if (drop >= 0.12)
                verdicts.Add(new(HeatTone.Warning, $"The processor slowed from {start / 1000:0.0} to {end / 1000:0.0} GHz as it worked",
                    "That pattern usually means it is getting too hot. Check the CPU cooler is seated and its fans spin; on 13th and 14th gen Intel also keep the BIOS up to date."));
            else
                verdicts.Add(new(HeatTone.Good, $"The processor held its speed: about {end / 1000:0.0} GHz under load",
                    "No sign of slowing down from heat."));
        }
        else
            verdicts.Add(new(HeatTone.Note, "The processor was not busy for long enough to judge",
                "Record for a few minutes while rendering, simulating or compiling."));
        if (readings.Any(r => r.CpuThermalLimit == true))
            verdicts.Add(new(HeatTone.Warning, "Windows reported a thermal limit", "The motherboard told Windows to slow the processor down because of heat."));

        return new HeatSummary(length, readings.Count, gpuPeak, gpuW, gpuMhz, cpuLoaded.Count > 0 ? cpuLoaded.Max(r => r.CpuMhz) : null, start, end, verdicts);
    }

    private static string Share(int part, int whole) => part * 4 >= whole * 3 ? "most" : part * 2 >= whole ? "half" : part * 10 >= whole ? "some" : "a little";
}
