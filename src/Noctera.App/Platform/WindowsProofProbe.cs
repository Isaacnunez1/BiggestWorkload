using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.Xml.Linq;
using Noctera.Core.Hardware;
using Noctera.Core.Proof;

namespace Noctera.App.Platform;

/// <summary>Measures this PC. Reads Windows' own timings; the only program it starts is Blender, for the test render.</summary>
internal sealed class WindowsProofProbe : IProofProbe
{
    public Task<StartupTiming?> StartupAsync(CancellationToken ct) => Task.Run(() => FromBootLog() ?? FromProcessTimes(), ct);

    /// <summary>
    /// Windows times every start and writes it to the Diagnostics-Performance log (event 100):
    /// from power-on handover to a usable desktop. Some PCs only let administrators read it.
    /// </summary>
    private static StartupTiming? FromBootLog()
    {
        try
        {
            var query = new EventLogQuery("Microsoft-Windows-Diagnostics-Performance/Operational", PathType.LogName,
                "*[System[EventID=100]]") { ReverseDirection = true };
            using var reader = new EventLogReader(query);
            using var record = reader.ReadEvent();
            if (record is null) return null;
            var data = XDocument.Parse(record.ToXml()).Descendants()
                .Where(e => e.Name.LocalName == "Data")
                .ToDictionary(e => (string?)e.Attribute("Name") ?? "", e => e.Value);
            if (!data.TryGetValue("BootTime", out var ms) || !double.TryParse(ms, CultureInfo.InvariantCulture, out var bootMs)) return null;
            var started = data.TryGetValue("BootStartTime", out var s) && DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture, out var t)
                ? t.ToLocalTime() : record.TimeCreated ?? DateTime.Now;
            return bootMs is > 1000 and < 3_600_000 ? new StartupTiming(started, bootMs / 1000) : null;
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or System.Xml.XmlException)
        {
            return null;
        }
    }

    /// <summary>
    /// Fallback without access to the log: from Windows starting to the desktop (Explorer) starting.
    /// It misses the time before Windows loads, so it reads a little lower than the log.
    /// </summary>
    private static StartupTiming? FromProcessTimes()
    {
        var bootAt = DateTimeOffset.Now - TimeSpan.FromMilliseconds(Environment.TickCount64);
        DateTime? desktop = null;
        foreach (var p in Process.GetProcessesByName("explorer"))
            using (p)
            {
                try { desktop = desktop is null || p.StartTime < desktop ? p.StartTime : desktop; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
            }
        if (desktop is null) return null;
        var secs = (desktop.Value - bootAt.LocalDateTime).TotalSeconds;
        return secs is > 3 and < 600 ? new StartupTiming(bootAt, secs) : null;
    }

    public bool CanRenderIn(InstalledApp app) => app.Name == "Blender" && FindBlender(app) is not null;

    private static string? FindBlender(InstalledApp app)
    {
        if (app.ExePath is { } p && File.Exists(p)) return p;
        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        if (!Directory.Exists(root)) return null;
        return Directory.GetDirectories(root).OrderByDescending(d => d, StringComparer.OrdinalIgnoreCase)
            .Select(d => Path.Combine(d, "blender.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>
    /// A fixed scene (a smooth monkey head on a floor, Cycles on the processor, 64 samples, 960×540)
    /// rendered in Blender with factory settings, so add-ons and preferences never change the result.
    /// Nothing is saved: the image stays in memory and is thrown away.
    /// </summary>
    private const string Scene = """
        import bpy, time
        s = bpy.context.scene
        s.render.engine = 'CYCLES'
        s.cycles.device = 'CPU'
        s.cycles.samples = 64
        try:
            s.cycles.use_denoising = False
        except Exception:
            pass
        s.render.resolution_x, s.render.resolution_y, s.render.resolution_percentage = 960, 540, 100
        bpy.ops.mesh.primitive_monkey_add(location=(0, 0, 1.2))
        bpy.ops.object.shade_smooth()
        m = bpy.context.object.modifiers.new('smooth', 'SUBSURF')
        m.levels = m.render_levels = 2
        bpy.ops.mesh.primitive_plane_add(size=20)
        t = time.perf_counter()
        bpy.ops.render.render(write_still=False)
        print('NOCTERA_RENDER_SECONDS=%.3f' % (time.perf_counter() - t), flush=True)
        """;

    public async Task<double?> AppRenderSecondsAsync(InstalledApp app, CancellationToken ct)
    {
        if (FindBlender(app) is not { } exe) return null;
        var start = new ProcessStartInfo(exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var a in new[] { "-b", "--factory-startup", "-noaudio", "--python-expr", Scene }) start.ArgumentList.Add(a);

        using var blender = Process.Start(start);
        if (blender is null) return null;
        ProcessWatcher.Ignore(blender.Id);
        _ = blender.StandardError.ReadToEndAsync(ct); // keep the pipe drained
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromMinutes(5));
        double? seconds = null;
        try
        {
            while (await blender.StandardOutput.ReadLineAsync(timeout.Token) is { } line)
                if (line.StartsWith("NOCTERA_RENDER_SECONDS=") &&
                    double.TryParse(line["NOCTERA_RENDER_SECONDS=".Length..], CultureInfo.InvariantCulture, out var v))
                    seconds = v;
            await blender.WaitForExitAsync(timeout.Token);
        }
        catch (OperationCanceledException)
        {
            try { blender.Kill(entireProcessTree: true); } catch (InvalidOperationException) { }
            if (ct.IsCancellationRequested) throw;
            return null;
        }
        finally
        {
            // Kept hidden a little longer than it runs, so the watcher's next look can't catch it on the way out.
            var pid = blender.Id;
            _ = Task.Delay(TimeSpan.FromSeconds(10)).ContinueWith(_ => ProcessWatcher.Forget(pid), TaskScheduler.Default);
        }
        return seconds;
    }

    public Task<double> RunAsync(Func<double> benchmark, CancellationToken ct) => Task.Run(benchmark, ct);
}

/// <summary>Demo mode: believable numbers for a sample PC, a little better each time, and nothing run.</summary>
internal sealed class DemoProofProbe : IProofProbe
{
    private int _reading;
    private int _step;
    private static readonly double[][] Steps =
    [
        [38.4, 2.31, 41.2, 74.5], // as the sample PC arrives
        [31.6, 2.27, 55.8, 66.2], // after XMP, refresh rate and clean up
    ];

    private double Value(int metric) => Steps[Math.Min(_reading, Steps.Length - 1)][metric];

    public async Task<StartupTiming?> StartupAsync(CancellationToken ct)
    {
        await Task.Delay(500, ct);
        _step = 0;
        return new StartupTiming(DateTimeOffset.Now.AddHours(-_reading - 1), Value(0));
    }

    public bool CanRenderIn(InstalledApp app) => app.Name == "Blender";

    public async Task<double?> AppRenderSecondsAsync(InstalledApp app, CancellationToken ct)
    {
        await Task.Delay(1200, ct);
        var v = Value(3);
        _reading++;
        return v;
    }

    public async Task<double> RunAsync(Func<double> benchmark, CancellationToken ct)
    {
        await Task.Delay(900, ct);
        return Value(++_step);
    }
}
