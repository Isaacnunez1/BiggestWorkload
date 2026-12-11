using System.Management;
using Microsoft.Win32;
using Noctera.Core.Hardware;
using DriveInfo = Noctera.Core.Hardware.DriveInfo;

namespace Noctera.App.Platform;

/// <summary>
/// Reads the PC through Windows' own system information (WMI), the registry and the display API.
/// Read-only: scanning never changes anything. Each part is read on its own, so one failing
/// query leaves that part blank instead of failing the whole scan.
/// </summary>
internal sealed class WmiHardwareScanner : IHardwareScanner
{
    public Task<HardwareProfile> ScanAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var gpus = Safe(ReadGpus, []);
        return new HardwareProfile
        {
            System = Safe(ReadSystem, new SystemInfo()),
            Cpu = Safe(ReadCpu, new CpuInfo()),
            Gpus = gpus,
            Memory = Safe(ReadMemory, new MemoryInfo()),
            Drives = Safe(ReadDrives, []),
            Displays = Safe(() => ReadDisplays(), []),
            Apps = Safe(ReadApps, []),
            ScannedAt = DateTimeOffset.Now,
        };
    }, ct);

    private static T Safe<T>(Func<T> read, T fallback)
    {
        try { return read(); }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or InvalidOperationException
                                      or System.Runtime.InteropServices.COMException)
        {
            System.Diagnostics.Debug.WriteLine($"Scan step failed: {e.Message}");
            return fallback;
        }
    }

    private static IEnumerable<ManagementBaseObject> Query(string wql, string scope = @"root\cimv2")
    {
        using var searcher = new ManagementObjectSearcher(scope, wql);
        foreach (var o in searcher.Get()) yield return o;
    }

    private static string Str(ManagementBaseObject o, string p) => o[p]?.ToString()?.Trim() ?? "";
    private static long Num(ManagementBaseObject o, string p) => o[p] is { } v ? Convert.ToInt64(v) : 0;

    private static SystemInfo ReadSystem()
    {
        var os = Query("SELECT Caption, BuildNumber FROM Win32_OperatingSystem").FirstOrDefault();
        var cs = Query("SELECT Manufacturer, Model FROM Win32_ComputerSystem").FirstOrDefault();
        ushort[] laptopChassis = [8, 9, 10, 11, 12, 14, 18, 21, 30, 31, 32];
        var isLaptop = Query("SELECT ChassisTypes FROM Win32_SystemEnclosure")
            .Any(e => e["ChassisTypes"] is ushort[] types && types.Any(laptopChassis.Contains));
        var batteries = Query("SELECT BatteryStatus FROM Win32_Battery").ToList();
        return new SystemInfo
        {
            OsName = os is null ? "" : Str(os, "Caption").Replace("Microsoft ", ""),
            OsBuild = os is null ? "" : Str(os, "BuildNumber"),
            Manufacturer = cs is null ? "" : Str(cs, "Manufacturer"),
            Model = cs is null ? "" : Str(cs, "Model"),
            IsLaptop = isLaptop || batteries.Count > 0,
            OnBattery = batteries.Any(b => Num(b, "BatteryStatus") == 1),
        };
    }

    private static CpuInfo ReadCpu()
    {
        var cpu = Query("SELECT Name, NumberOfCores, NumberOfLogicalProcessors, MaxClockSpeed FROM Win32_Processor").First();
        return new CpuInfo
        {
            Name = Str(cpu, "Name"),
            Cores = (int)Num(cpu, "NumberOfCores"),
            Threads = (int)Num(cpu, "NumberOfLogicalProcessors"),
            MaxClockMhz = (int)Num(cpu, "MaxClockSpeed"),
        };
    }

    private static IReadOnlyList<GpuInfo> ReadGpus() =>
        Query("SELECT Name, DriverVersion, DriverDate FROM Win32_VideoController")
            .Select(g =>
            {
                var name = Str(g, "Name");
                DateTime? date = null;
                var raw = Str(g, "DriverDate");
                if (raw.Length > 0)
                {
                    try { date = ManagementDateTimeConverter.ToDateTime(raw); }
                    catch (ArgumentOutOfRangeException) { }
                }
                return new GpuInfo
                {
                    Name = name,
                    Vendor = GpuClassifier.Vendor(name),
                    IsDiscrete = GpuClassifier.IsDiscrete(name),
                    DriverVersion = Str(g, "DriverVersion"),
                    DriverDate = date,
                };
            })
            .Where(g => g.Name.Length > 0)
            .ToList();

    private static MemoryInfo ReadMemory()
    {
        var sticks = Query("SELECT Capacity, Speed, ConfiguredClockSpeed, SMBIOSMemoryType FROM Win32_PhysicalMemory").ToList();
        var slots = Query("SELECT MemoryDevices FROM Win32_PhysicalMemoryArray").Sum(a => Num(a, "MemoryDevices"));
        var type = sticks.Select(s => Num(s, "SMBIOSMemoryType")).FirstOrDefault() switch
        {
            26 => "DDR4",
            34 => "DDR5",
            24 => "DDR3",
            _ => "",
        };
        return new MemoryInfo
        {
            TotalBytes = sticks.Sum(s => Num(s, "Capacity")),
            Type = type,
            ConfiguredMts = sticks.Select(s => (int)Num(s, "ConfiguredClockSpeed")).DefaultIfEmpty().Min(),
            ReportedMaxMts = sticks.Select(s => (int)Num(s, "Speed")).DefaultIfEmpty().Min(),
            ModuleCount = sticks.Count,
            SlotCount = (int)slots,
        };
    }

    private static IReadOnlyList<DriveInfo> ReadDrives()
    {
        var systemDrive = Environment.GetEnvironmentVariable("SystemDrive") ?? "C:";

        // Which physical disk each drive letter lives on, and what kind of disk that is.
        var media = new Dictionary<string, DriveMedia>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string storage = @"root\Microsoft\Windows\Storage";
            var disks = Query("SELECT DeviceId, MediaType, BusType FROM MSFT_PhysicalDisk", storage)
                .ToDictionary(d => Str(d, "DeviceId"), d => (Num(d, "BusType"), Num(d, "MediaType")) switch
                {
                    (17, _) => DriveMedia.Nvme,
                    (_, 4) => DriveMedia.Ssd,
                    (_, 3) => DriveMedia.Hdd,
                    _ => DriveMedia.Unknown,
                });
            foreach (var part in Query("SELECT DriveLetter, DiskNumber FROM MSFT_Partition", storage))
            {
                var letter = part["DriveLetter"] is char c && c != '\0' ? c.ToString() : "";
                if (letter.Length > 0 && disks.TryGetValue(Num(part, "DiskNumber").ToString(), out var kind))
                    media[letter + ":"] = kind;
            }
        }
        catch (ManagementException)
        {
            // Older or locked-down systems: media type stays unknown.
        }

        return Query("SELECT DeviceID, VolumeName, Size, FreeSpace FROM Win32_LogicalDisk WHERE DriveType = 3")
            .Select(d => new DriveInfo
            {
                Letter = Str(d, "DeviceID"),
                Label = Str(d, "VolumeName"),
                SizeBytes = Num(d, "Size"),
                FreeBytes = Num(d, "FreeSpace"),
                IsSystem = string.Equals(Str(d, "DeviceID"), systemDrive, StringComparison.OrdinalIgnoreCase),
                Media = media.GetValueOrDefault(Str(d, "DeviceID")),
            })
            .Where(d => d.SizeBytes > 0)
            .OrderByDescending(d => d.IsSystem).ThenBy(d => d.Letter)
            .ToList();
    }

    private static IReadOnlyList<DisplayInfo> ReadDisplays()
    {
        var displays = DisplayModes.List();
        var number = 0;
        return displays
            .OrderByDescending(d => d.IsPrimary)
            .Select(d =>
            {
                number++;
                return new DisplayInfo
                {
                    DeviceName = d.DeviceName,
                    FriendlyName = displays.Count == 1 ? "your display" : d.IsPrimary ? "your main display" : $"display {number}",
                    AdapterName = d.AdapterName,
                    AdapterIsDiscrete = GpuClassifier.IsDiscrete(d.AdapterName),
                    IsPrimary = d.IsPrimary,
                    Width = d.Width,
                    Height = d.Height,
                    CurrentHz = d.CurrentHz,
                    MaxHz = d.MaxHz,
                };
            })
            .ToList();
    }

    private static IReadOnlyList<InstalledApp> ReadApps()
    {
        const string uninstall = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
        var names = new List<string>();
        foreach (var (hive, view) in new[]
                 {
                     (RegistryHive.LocalMachine, RegistryView.Registry64),
                     (RegistryHive.LocalMachine, RegistryView.Registry32),
                     (RegistryHive.CurrentUser, RegistryView.Default),
                 })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(uninstall);
            if (key is null) continue;
            foreach (var sub in key.GetSubKeyNames())
            {
                using var app = key.OpenSubKey(sub);
                if (app?.GetValue("DisplayName") is string name) names.Add(name);
            }
        }
        return AppCatalog.Recognise(names);
    }
}
