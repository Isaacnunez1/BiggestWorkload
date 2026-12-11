namespace Noctera.Core.Hardware;

/// <summary>Made-up machines for tests and for running the app with --demo. Never shown as real results.</summary>
public static class SampleProfiles
{
    /// <summary>The desktop from the design mockup: four things holding it back.</summary>
    public static HardwareProfile CreatorDesktop(DateTime today) => new()
    {
        System = new SystemInfo { OsName = "Windows 11 Pro", OsBuild = "26100", IsLaptop = false },
        Cpu = new CpuInfo { Name = "AMD Ryzen 7 7800X3D 8-Core Processor", Cores = 8, Threads = 16, MaxClockMhz = 4200 },
        Gpus =
        [
            new GpuInfo { Name = "NVIDIA GeForce RTX 4070", Vendor = GpuVendor.Nvidia, IsDiscrete = true, DriverVersion = "32.0.15.6094", DriverDate = today.AddDays(-214) },
            new GpuInfo { Name = "AMD Radeon(TM) Graphics", Vendor = GpuVendor.Amd, IsDiscrete = false, DriverVersion = "31.0.24027.1012", DriverDate = today.AddDays(-90) },
        ],
        Memory = new MemoryInfo { TotalBytes = 32L * 1024 * 1024 * 1024, Type = "DDR5", ConfiguredMts = 4800, ReportedMaxMts = 4800, ModuleCount = 2, SlotCount = 4 },
        Drives =
        [
            new DriveInfo { Letter = "C:", Label = "Windows", SizeBytes = 1000L * 1024 * 1024 * 1024, FreeBytes = 90L * 1024 * 1024 * 1024, IsSystem = true, Media = DriveMedia.Nvme },
            new DriveInfo { Letter = "D:", Label = "Projects", SizeBytes = 2000L * 1024 * 1024 * 1024, FreeBytes = 1100L * 1024 * 1024 * 1024, Media = DriveMedia.Ssd },
        ],
        Displays =
        [
            new DisplayInfo { DeviceName = @"\\.\DISPLAY1", FriendlyName = "your 27\" display", AdapterName = "NVIDIA GeForce RTX 4070", AdapterIsDiscrete = true, IsPrimary = true, Width = 2560, Height = 1440, CurrentHz = 60, MaxHz = 165 },
        ],
        Apps =
        [
            new InstalledApp("Blender", AppCategory.ThreeD) { LastUsed = today.AddDays(-2), TimeInFront = TimeSpan.FromHours(120), TimesOpened = 210 },
            new InstalledApp("Rhino", AppCategory.ThreeD) { IsRunning = true, LastUsed = today, TimeInFront = TimeSpan.FromHours(520), TimesOpened = 640 },
            new InstalledApp("ZBrush", AppCategory.ThreeD) { LastUsed = today.AddDays(-1), TimeInFront = TimeSpan.FromHours(340), TimesOpened = 380 },
            new InstalledApp("Steam", AppCategory.Gaming),
        ],
        ScannedAt = today,
    };

    /// <summary>A well set-up machine: the Doctor should find nothing.</summary>
    public static HardwareProfile HealthyDesktop(DateTime today) => CreatorDesktop(today) with
    {
        Gpus = [new GpuInfo { Name = "NVIDIA GeForce RTX 4070", Vendor = GpuVendor.Nvidia, IsDiscrete = true, DriverVersion = "32.0.15.6614", DriverDate = today.AddDays(-20) }],
        Memory = new MemoryInfo { TotalBytes = 32L * 1024 * 1024 * 1024, Type = "DDR5", ConfiguredMts = 6000, ReportedMaxMts = 4800, ModuleCount = 2, SlotCount = 4 },
        Drives = [new DriveInfo { Letter = "C:", SizeBytes = 1000L * 1024 * 1024 * 1024, FreeBytes = 500L * 1024 * 1024 * 1024, IsSystem = true, Media = DriveMedia.Nvme }],
        Displays = [new DisplayInfo { DeviceName = @"\\.\DISPLAY1", AdapterName = "NVIDIA GeForce RTX 4070", AdapterIsDiscrete = true, IsPrimary = true, Width = 2560, Height = 1440, CurrentHz = 165, MaxHz = 165 }],
    };
}
