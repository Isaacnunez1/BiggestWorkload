using Noctera.Core.Hardware;

namespace Noctera.Core.Proof;

/// <summary>When Windows last started, and how many seconds it took to reach a usable desktop.</summary>
public sealed record StartupTiming(DateTimeOffset StartedAt, double Seconds);

/// <summary>The parts of a reading that need Windows or another program.</summary>
public interface IProofProbe
{
    /// <summary>How long the last start of Windows took, or null when Windows has no timing for it.</summary>
    Task<StartupTiming?> StartupAsync(CancellationToken ct);

    /// <summary>True when Noctera can render a test scene in this app (today: Blender).</summary>
    bool CanRenderIn(InstalledApp app);

    /// <summary>Renders the test scene in the app and returns seconds, or null if the app could not do it.</summary>
    Task<double?> AppRenderSecondsAsync(InstalledApp app, CancellationToken ct);

    /// <summary>Runs a processor or memory test. The real probe runs them as-is; the demo pretends.</summary>
    Task<double> RunAsync(Func<double> benchmark, CancellationToken ct);
}

/// <summary>Takes a full reading, step by step.</summary>
public sealed class ProofRunner(IProofProbe probe)
{
    /// <param name="startupApps">How many apps start with Windows, when known.</param>
    public async Task<ProofReading> TakeAsync(HardwareProfile pc, IProgress<string>? progress = null, CancellationToken ct = default, int? startupApps = null)
    {
        var values = new Dictionary<string, double>();
        var context = new Dictionary<string, string>();

        // Read straight off the PC: these are what fixes, Clean up and Start-up apps change most visibly.
        if ((pc.Displays.FirstOrDefault(x => x.IsPrimary) ?? pc.Displays.FirstOrDefault()) is { CurrentHz: > 0 } screen)
            values[ProofMetric.Refresh] = screen.CurrentHz;
        if (startupApps is { } n) values[ProofMetric.StartupApps] = n;
        if ((pc.SystemDrive ?? pc.Drives.FirstOrDefault()) is { SizeBytes: > 0 } c)
            values[ProofMetric.FreeSpace] = Math.Round(c.FreeBytes / 1024d / 1024 / 1024, 1);

        progress?.Report("Reading start-up time");
        if (await probe.StartupAsync(ct) is { } boot)
        {
            values[ProofMetric.Startup] = Math.Round(boot.Seconds, 1);
            context["bootAt"] = boot.StartedAt.ToString("o");
        }

        progress?.Report("Rendering on the processor");
        values[ProofMetric.CpuRender] = Math.Round(await probe.RunAsync(() => Benchmarks.CpuRender(ct: ct), ct), 2);

        progress?.Report("Measuring memory speed");
        values[ProofMetric.Memory] = Math.Round(await probe.RunAsync(() => Benchmarks.MemoryCopy(ct: ct), ct), 1);

        var app = pc.Apps.Where(a => a.Category == AppCategory.ThreeD && probe.CanRenderIn(a))
            .OrderByDescending(a => a == pc.MainCreativeApp).FirstOrDefault();
        if (app is not null)
        {
            progress?.Report($"Rendering a test scene in {app.Name}");
            if (await probe.AppRenderSecondsAsync(app, ct) is { } secs)
            {
                values[ProofMetric.AppRender] = Math.Round(secs, 1);
                context["app"] = app.Name;
            }
        }

        if (pc.Memory.ConfiguredMts > 0) context["memoryMts"] = pc.Memory.ConfiguredMts.ToString();
        if ((pc.Displays.FirstOrDefault(x => x.IsPrimary) ?? pc.Displays.FirstOrDefault()) is { CurrentHz: > 0 } d)
            context["displayHz"] = d.CurrentHz.ToString();
        if (pc.MainCreativeApp is { } main) context["mainApp"] = main.Name;

        return new ProofReading { Values = values, Context = context };
    }
}
