using System.IO;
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
                                      or System.Runtime.InteropServices.COMException
                                      or System.Security.SecurityException or IOException)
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
            GameMode = ReadDword(Microsoft.Win32.Registry.CurrentUser, @"Software\Microsoft\GameBar", "AutoGameModeEnabled") is { } gm ? gm != 0 : true,
            GpuScheduling = ReadDword(Microsoft.Win32.Registry.LocalMachine, @"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") switch
            {
                2 => true, 1 => false, _ => null,   // absent: Windows or the driver decides
            },
        };
    }

    private static int? ReadDword(Microsoft.Win32.RegistryKey hive, string path, string name)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            return key?.GetValue(name) is int v ? v : null;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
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
        var health = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            const string storage = @"root\Microsoft\Windows\Storage";
            var physical = Query("SELECT DeviceId, MediaType, BusType, HealthStatus FROM MSFT_PhysicalDisk", storage).ToList();
            var healthOf = physical.ToDictionary(d => Str(d, "DeviceId"), d => Num(d, "HealthStatus") switch
            {
                0 => "Healthy", 1 => "Warning", 2 => "Unhealthy", _ => "",
            });
            var disks = physical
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
                {
                    media[letter + ":"] = kind;
                    health[letter + ":"] = healthOf.GetValueOrDefault(Num(part, "DiskNumber").ToString()) ?? "";
                }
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
                Health = health.GetValueOrDefault(Str(d, "DeviceID")) ?? "",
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
        var exePaths = new List<string>();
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
                if (app?.GetValue("DisplayName") is not string name) continue;
                names.Add(name);
                // The icon is usually the program itself: "C:\...\Rhino.exe,0".
                if (app.GetValue("DisplayIcon") is string icon)
                    exePaths.Add(icon.Split(',')[0].Trim('"', ' '));
            }
        }

        var installed = AppCatalog.Recognise(names)
            .Select(a => a with { ExePath = exePaths.FirstOrDefault(p => AppCatalog.ByExe(p)?.Name == a.Name) })
            .ToList();
        return AppCatalog.Merge(installed, Safe(RunningPrograms, []), Safe(UsageRecord, []));
    }

    /// <summary>Names of the known apps open right now. Cheap enough to check every few seconds.</summary>
    internal static HashSet<string> RunningAppNames()
    {
        var names = new HashSet<string>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
            using (p)
                if (!ProcessWatcher.IsOwn(p.Id) && AppCatalog.ByExe(p.ProcessName + ".exe") is { } k) names.Add(k.Name);
        return names;
    }

    /// <summary>Program files of the known apps open right now.</summary>
    internal static IReadOnlyList<string> RunningPrograms()
    {
        var paths = new List<string>();
        foreach (var p in System.Diagnostics.Process.GetProcesses())
        {
            using (p)
            {
                var name = p.ProcessName + ".exe";
                if (ProcessWatcher.IsOwn(p.Id) || AppCatalog.ByExe(name) is null) continue;
                string path = name;
                try { path = p.MainModule?.FileName ?? name; }
                catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { }
                paths.Add(path);
            }
        }
        return paths;
    }

    /// <summary>
    /// Windows keeps a per-user record of programs started from the Start menu, taskbar and desktop
    /// (the "UserAssist" key): how often, for how long they were in front, and when last.
    /// Value names are the program paths, lightly scrambled (ROT13); folders appear as known-folder ids.
    /// </summary>
    private static IReadOnlyList<AppCatalog.Usage> UsageRecord()
    {
        const string userAssist = @"Software\Microsoft\Windows\CurrentVersion\Explorer\UserAssist";
        var found = new List<AppCatalog.Usage>();
        using var root = Registry.CurrentUser.OpenSubKey(userAssist);
        if (root is null) return found;
        foreach (var guid in root.GetSubKeyNames())
        {
            using var count = root.OpenSubKey(guid + @"\Count");
            if (count is null) continue;
            foreach (var valueName in count.GetValueNames())
            {
                var path = Rot13(valueName);
                if (AppCatalog.ByExe(path) is null) continue;
                if (count.GetValue(valueName) is not byte[] { Length: >= 68 } data) continue;
                var runs = BitConverter.ToInt32(data, 4);
                var focusMs = BitConverter.ToUInt32(data, 12);
                var fileTime = BitConverter.ToInt64(data, 60);
                DateTime? last = fileTime > 0 ? DateTime.FromFileTime(fileTime) : null;
                found.Add(new AppCatalog.Usage(ExpandKnownFolder(path), last, TimeSpan.FromMilliseconds(focusMs), Math.Max(runs, 0)));
            }
        }
        return found;
    }

    private static string Rot13(string s) => new(s.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
        >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
        _ => c,
    }).ToArray());

    /// <summary>Turns "{6D809377-...}\Rhino 8\System\Rhino.exe" into a real path where the id is a common one.</summary>
    private static string ExpandKnownFolder(string path)
    {
        var known = new Dictionary<string, Environment.SpecialFolder>(StringComparer.OrdinalIgnoreCase)
        {
            ["{6D809377-6AF0-444B-8957-A3773F02200E}"] = Environment.SpecialFolder.ProgramFiles,
            ["{7C5A40EF-A0FB-4BFC-874A-C0F2E0B9FA8E}"] = Environment.SpecialFolder.ProgramFilesX86,
            ["{F38BF404-1D43-42F2-9305-67DE0B28FC23}"] = Environment.SpecialFolder.Windows,
            ["{1AC14E77-02E7-4E5D-B744-2EB1AE5198B7}"] = Environment.SpecialFolder.System,
        };
        var cut = path.IndexOf('}');
        if (path.StartsWith('{') && cut > 0 && known.TryGetValue(path[..(cut + 1)], out var folder))
            return Environment.GetFolderPath(folder) + path[(cut + 1)..];
        return path;
    }
}
