using Noctera.Core.Hardware;

namespace Noctera.Core.Doctor;

/// <summary>
/// Flattens a <see cref="HardwareProfile"/> into named facts the rules can test, such as
/// <c>memory.configuredMts</c> or <c>display.maxHz</c>. Rules never see the profile itself,
/// so new rules can be written in rules.json without touching code.
/// </summary>
public static class Facts
{
    public sealed record Scope(string Name, string Key, IReadOnlyDictionary<string, object?> Values);

    public static IReadOnlyDictionary<string, object?> System(HardwareProfile p, DateTime today)
    {
        var gpu = p.PrimaryGpu;
        return new Dictionary<string, object?>
        {
            ["system.isLaptop"] = p.System.IsLaptop,
            ["system.onBattery"] = p.System.OnBattery,
            ["system.hasDiscreteGpu"] = p.Gpus.Any(g => g.IsDiscrete),
            ["cpu.name"] = p.Cpu.Name,
            ["cpu.cores"] = (double)p.Cpu.Cores,
            ["cpu.threads"] = (double)p.Cpu.Threads,
            ["memory.type"] = p.Memory.Type,
            ["memory.totalGb"] = p.Memory.TotalGb,
            ["memory.configuredMts"] = (double)p.Memory.ConfiguredMts,
            ["memory.reportedMaxMts"] = (double)p.Memory.ReportedMaxMts,
            ["memory.moduleCount"] = (double)p.Memory.ModuleCount,
            ["memory.slotCount"] = (double)p.Memory.SlotCount,
            ["gpu.name"] = gpu?.Name,
            ["gpu.vendor"] = gpu?.Vendor.ToString(),
            ["gpu.isDiscrete"] = gpu?.IsDiscrete,
            ["gpu.driverVersion"] = gpu?.DriverVersion,
            ["gpu.release"] = gpu is null ? null : gpu.Vendor == GpuVendor.Nvidia ? NvidiaDriver.Release(gpu.DriverVersion) ?? gpu.DriverVersion : gpu.DriverVersion,
            ["gpu.driverAgeDays"] = gpu?.DriverAgeDays(today) is int age ? (double)age : null,
            ["apps.has3d"] = p.Apps.Any(a => a.Category == AppCategory.ThreeD),
            ["apps.hasCreative"] = p.Apps.Any(a => a.Category is AppCategory.ThreeD or AppCategory.Design or AppCategory.Video),
            ["apps.hasGames"] = p.Apps.Any(a => a.Category == AppCategory.Gaming),
            ["windows.gameMode"] = p.System.GameMode,
            ["windows.gpuScheduling"] = p.System.GpuScheduling,
        };
    }

    public static IEnumerable<Scope> Scopes(string scope, HardwareProfile p, DateTime today)
    {
        var sys = System(p, today);
        switch (scope)
        {
            case "system":
                yield return new Scope("system", "system", sys);
                break;
            case "display":
                foreach (var d in p.Displays)
                    yield return new Scope("display", d.DeviceName, Merge(sys, new()
                    {
                        ["display.deviceName"] = d.DeviceName,
                        ["display.name"] = string.IsNullOrWhiteSpace(d.FriendlyName) ? "your display" : d.FriendlyName,
                        ["display.adapter"] = d.AdapterName,
                        ["display.adapterIsDiscrete"] = d.AdapterIsDiscrete,
                        ["display.isPrimary"] = d.IsPrimary,
                        ["display.width"] = (double)d.Width,
                        ["display.height"] = (double)d.Height,
                        ["display.currentHz"] = (double)d.CurrentHz,
                        ["display.maxHz"] = (double)d.MaxHz,
                        ["display.hzGain"] = (double)(d.MaxHz - d.CurrentHz),
                    }));
                break;
            case "drive":
                foreach (var d in p.Drives)
                    yield return new Scope("drive", d.Letter, Merge(sys, new()
                    {
                        ["drive.letter"] = d.Letter,
                        ["drive.isSystem"] = d.IsSystem,
                        ["drive.media"] = d.Media.ToString(),
                        ["drive.usedPercent"] = d.UsedPercent,
                        ["drive.freeGb"] = d.FreeGb,
                        ["drive.sizeGb"] = d.SizeGb,
                        ["drive.health"] = d.Health,
                        ["drive.label"] = string.IsNullOrWhiteSpace(d.Label) ? "" : $" ({d.Label})",
                    }));
                break;
            default:
                throw new ArgumentException($"Unknown rule scope '{scope}'.", nameof(scope));
        }
    }

    private static Dictionary<string, object?> Merge(IReadOnlyDictionary<string, object?> a, Dictionary<string, object?> b)
    {
        var merged = new Dictionary<string, object?>(a);
        foreach (var (k, v) in b) merged[k] = v;
        return merged;
    }
}

public static class NvidiaDriver
{
    /// <summary>
    /// The release number NVIDIA shows people, from the version Windows reports:
    /// 32.0.15.6094 → 560.94 (the last five digits).
    /// </summary>
    public static string? Release(string? windowsVersion)
    {
        if (string.IsNullOrWhiteSpace(windowsVersion)) return null;
        var digits = new string(windowsVersion.Replace(".", "").Where(char.IsDigit).ToArray());
        if (digits.Length < 5) return null;
        var last = digits[^5..];
        return $"{int.Parse(last[..3])}.{last[3..]}";
    }
}
