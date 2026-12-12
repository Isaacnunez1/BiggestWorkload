namespace Noctera.Core.Hardware;

/// <summary>Everything the scanner learned about one PC. Plain data, no Windows types.</summary>
public sealed record HardwareProfile
{
    public required SystemInfo System { get; init; }
    public required CpuInfo Cpu { get; init; }
    public required IReadOnlyList<GpuInfo> Gpus { get; init; }
    public required MemoryInfo Memory { get; init; }
    public required IReadOnlyList<DriveInfo> Drives { get; init; }
    public required IReadOnlyList<DisplayInfo> Displays { get; init; }
    public IReadOnlyList<InstalledApp> Apps { get; init; } = [];
    public DateTimeOffset ScannedAt { get; init; } = DateTimeOffset.Now;

    public GpuInfo? PrimaryGpu =>
        Gpus.FirstOrDefault(g => g.IsDiscrete) ?? Gpus.FirstOrDefault();

    public DriveInfo? SystemDrive => Drives.FirstOrDefault(d => d.IsSystem);

    /// <summary>The creative app this person works in: the one open now, else the one used most lately.</summary>
    public InstalledApp? MainCreativeApp => AppCatalog.MainCreativeApp(Apps, ScannedAt.LocalDateTime);
}

public sealed record SystemInfo
{
    public string OsName { get; init; } = "";
    public string OsBuild { get; init; } = "";
    public bool IsLaptop { get; init; }
    public bool OnBattery { get; init; }
    public string Manufacturer { get; init; } = "";
    public string Model { get; init; } = "";
    /// <summary>Windows Game Mode (Settings › Gaming). Null when it could not be read.</summary>
    public bool? GameMode { get; init; }
    /// <summary>Hardware-accelerated GPU scheduling (Settings › Display › Graphics). Null when Windows does not offer it.</summary>
    public bool? GpuScheduling { get; init; }
}

public sealed record CpuInfo
{
    public string Name { get; init; } = "";
    public int Cores { get; init; }
    public int Threads { get; init; }
    public int MaxClockMhz { get; init; }
}

public sealed record GpuInfo
{
    public string Name { get; init; } = "";
    public GpuVendor Vendor { get; init; }
    public bool IsDiscrete { get; init; }
    public string DriverVersion { get; init; } = "";
    public DateTime? DriverDate { get; init; }

    public int? DriverAgeDays(DateTime today) =>
        DriverDate is { } d ? (int)Math.Max(0, (today.Date - d.Date).TotalDays) : null;
}

public enum GpuVendor { Unknown, Nvidia, Amd, Intel }

public sealed record MemoryInfo
{
    public long TotalBytes { get; init; }
    /// <summary>"DDR4", "DDR5", or "" when Windows does not say.</summary>
    public string Type { get; init; } = "";
    /// <summary>Speed the memory is actually running at, in MT/s.</summary>
    public int ConfiguredMts { get; init; }
    /// <summary>Highest speed the modules report (JEDEC; XMP/EXPO profiles are not visible to Windows).</summary>
    public int ReportedMaxMts { get; init; }
    public int ModuleCount { get; init; }
    public int SlotCount { get; init; }

    public double TotalGb => Math.Round(TotalBytes / 1024d / 1024 / 1024);
}

public sealed record DriveInfo
{
    /// <summary>Drive letter with colon, e.g. "C:".</summary>
    public string Letter { get; init; } = "";
    public string Label { get; init; } = "";
    public long SizeBytes { get; init; }
    public long FreeBytes { get; init; }
    public bool IsSystem { get; init; }
    public DriveMedia Media { get; init; }
    /// <summary>What the drive reports about itself: Healthy, Warning or Unhealthy; empty when unknown.</summary>
    public string Health { get; init; } = "";

    public double UsedPercent => SizeBytes <= 0 ? 0 : Math.Round(100d * (SizeBytes - FreeBytes) / SizeBytes);
    public double FreeGb => Math.Round(FreeBytes / 1024d / 1024 / 1024, 1);
    public double SizeGb => Math.Round(SizeBytes / 1024d / 1024 / 1024);
}

public enum DriveMedia { Unknown, Hdd, Ssd, Nvme }

public sealed record DisplayInfo
{
    /// <summary>Windows device name, e.g. \\.\DISPLAY1. Needed to change its mode.</summary>
    public string DeviceName { get; init; } = "";
    public string FriendlyName { get; init; } = "";
    /// <summary>The graphics adapter the display is plugged into.</summary>
    public string AdapterName { get; init; } = "";
    public bool AdapterIsDiscrete { get; init; }
    public bool IsPrimary { get; init; }
    public int Width { get; init; }
    public int Height { get; init; }
    public int CurrentHz { get; init; }
    /// <summary>Highest refresh rate Windows offers at the current resolution.</summary>
    public int MaxHz { get; init; }
}

/// <summary>A creative app or game launcher found on this PC, and how it is used.</summary>
public sealed record InstalledApp(string Name, AppCategory Category)
{
    /// <summary>Full path to the app's program file, when Windows says where it is.</summary>
    public string? ExePath { get; init; }
    /// <summary>Open right now.</summary>
    public bool IsRunning { get; init; }
    /// <summary>When it was last started from the Start menu, taskbar or desktop, as Windows records it.</summary>
    public DateTime? LastUsed { get; init; }
    /// <summary>Total time it has been the window in front, as Windows records it.</summary>
    public TimeSpan TimeInFront { get; init; }
    public int TimesOpened { get; init; }
}

public enum AppCategory { ThreeD, Design, Video, Gaming }
