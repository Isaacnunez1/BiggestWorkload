using System.Diagnostics;
using System.IO;
using Noctera.Core.Sensors;

namespace Noctera.App.Platform;

public interface IHeatSensors
{
    TimeSpan Interval { get; }
    bool HasGpu { get; }
    /// <summary>Takes one reading. Slow (nvidia-smi): call off the UI thread.</summary>
    HeatReading Read();
}

/// <summary>
/// Reads what Windows and NVIDIA's own tool give without a driver or administrator rights:
/// processor load and speed from Windows' performance counters, the motherboard's thermal-limit
/// flag, and the graphics card's temperature, clocks, power and slowdown reasons from nvidia-smi.
/// </summary>
internal sealed class WindowsHeatSensors : IHeatSensors, IDisposable
{
    private readonly PerformanceCounter? _use, _perf, _base;
    private readonly List<PerformanceCounter> _passive = [];
    private readonly List<PerformanceCounter> _cores = [];
    private readonly string? _smi;
    private bool? _eventReasons;  // which field names this driver understands: newer "event", older "throttle"
    private readonly object _lock = new();

    public WindowsHeatSensors()
    {
        _use = Counter("Processor Information", "% Processor Utility", "_Total") ?? Counter("Processor Information", "% Processor Time", "_Total");
        _perf = Counter("Processor Information", "% Processor Performance", "_Total");
        _base = Counter("Processor Information", "Processor Frequency", "_Total");
        try
        {
            var cat = new PerformanceCounterCategory("Thermal Zone Information");
            foreach (var instance in cat.GetInstanceNames())
                if (Counter("Thermal Zone Information", "% Passive Limit", instance) is { } c) _passive.Add(c);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }
        try
        {
            // One counter per logical processor ("0,0", "0,1", ...). Plain "% Processor Time" stays within 0-100;
            // "% Processor Utility" counts turbo boost too, so it sits pinned at 100 on a boosting chip.
            var cat = new PerformanceCounterCategory("Processor Information");
            foreach (var instance in cat.GetInstanceNames().Where(i => !i.Contains("_Total")))
                if (Counter("Processor Information", "% Processor Time", instance) is { } c) _cores.Add(c);
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { }

        var system = Environment.GetFolderPath(Environment.SpecialFolder.System);
        var programs = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        _smi = new[] { Path.Combine(system, "nvidia-smi.exe"), Path.Combine(programs, "NVIDIA Corporation", "NVSMI", "nvidia-smi.exe") }.FirstOrDefault(File.Exists);
    }

    public TimeSpan Interval => TimeSpan.FromSeconds(2);
    public bool HasGpu => _smi is not null;

    private static PerformanceCounter? Counter(string category, string name, string instance)
    {
        try
        {
            var c = new PerformanceCounter(category, name, instance, readOnly: true);
            c.NextValue(); // the first value of a rate counter is always 0
            return c;
        }
        catch (Exception e) when (e is InvalidOperationException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or FormatException) { return null; }
    }

    private static double? Next(PerformanceCounter? c)
    {
        try { return c?.NextValue(); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    public HeatReading Read()
    {
        lock (_lock)
        {
            var use = Next(_use);
            var perf = Next(_perf);
            var baseMhz = Next(_base);
            bool? limited = _passive.Count == 0 ? null : _passive.Any(c => Next(c) is > 0 and < 100);
            var cores = _cores.Select(Next).OfType<double>().ToList();
            double? busiest = cores.Count == 0 ? null : Math.Clamp(cores.Max(), 0, 100);
            return new HeatReading(DateTime.Now, use is null ? null : Math.Min(100, use.Value), perf, baseMhz is > 0 ? baseMhz : null, limited, ReadGpu(), busiest);
        }
    }

    private GpuReading? ReadGpu()
    {
        if (_smi is null) return null;
        if (_eventReasons is null)
        {
            if (Smi(NvidiaSmi.Query(true)) is { } a) { _eventReasons = true; return a; }
            if (Smi(NvidiaSmi.Query(false)) is { } b) { _eventReasons = false; return b; }
            return null;
        }
        return Smi(NvidiaSmi.Query(_eventReasons.Value));
    }

    private GpuReading? Smi(string query)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(_smi!, $"--query-gpu={query} --format=csv,noheader,nounits")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(4000)) { try { p.Kill(); } catch (InvalidOperationException) { } return null; }
            return NvidiaSmi.Parse(output.Result);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return null; }
    }

    public void Dispose()
    {
        _use?.Dispose(); _perf?.Dispose(); _base?.Dispose();
        foreach (var c in _passive) c.Dispose();
        foreach (var c in _cores) c.Dispose();
    }
}

/// <summary>Demo mode: a render that warms the PC up, faster than real time.</summary>
internal sealed class DemoHeatSensors : IHeatSensors
{
    private int _tick;
    public TimeSpan Interval => TimeSpan.FromMilliseconds(500);
    public bool HasGpu => true;

    public HeatReading Read()
    {
        var t = _tick++;
        var warm = Math.Min(1, t / 30.0);
        var gpu = new GpuReading(48 + 30 * warm + (t % 3), 2520 + 210 * (1 - warm) - (t % 4) * 15, 3105, 180 + 255 * warm, 450, 40 + 58 * warm, 35 + 40 * warm,
            warm > 0.6 ? GpuLimit.PowerCap : GpuLimit.None);
        return new HeatReading(DateTime.Now, 92 + t % 5, 182 - 6 * warm - t % 3, 3000, false, gpu, 96 + t % 4);
    }
}
