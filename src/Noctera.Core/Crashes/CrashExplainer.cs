namespace Noctera.Core.Crashes;

/// <summary>What usually lies behind a crash, in broad strokes.</summary>
public enum CrashCause { Driver, Graphics, Memory, Hardware, Storage, Windows, Power, App, AddOn, Unknown }

/// <summary>A crash said plainly: what happened, what most often causes it, and what to try, in order.</summary>
public sealed record CrashExplanation(string Title, string WhatHappened, string LikelyCause, CrashCause Cause, IReadOnlyList<string> Steps, string Technical);

/// <summary>A known blue-screen code.</summary>
public sealed record BugCheckInfo(string Name, string WhatHappened, string LikelyCause, CrashCause Cause, string[] Steps);

/// <summary>
/// Windows stop codes. Each is described by what Microsoft documents it to mean, and the causes listed are the common ones,
/// never certainties: a stop code says where Windows stopped, not always who was at fault. The dump file says more.
/// </summary>
public static class BugCheck
{
    /// <summary>Codes 0x1000000A, 0x1000007E… are the same stops as 0x0A, 0x7E… (the high bit only marks how they were raised).</summary>
    public static uint Normalize(uint code) => (code & 0xF0000000) == 0x10000000 ? code & 0x0FFFFFFF : code;

    private const string UpdateDrivers = "Update the drivers for your graphics card, chipset, network and storage (Drivers in Health covers graphics).";
    private const string UndoOverclock = "If anything is overclocked (CPU, memory XMP/EXPO, graphics card), set it back to stock and see if the crashes stop.";
    private const string MemoryTest = "Test the memory: search Start for Windows Memory Diagnostic and let it run on restart.";
    private const string CheckHeat = "Check temperatures under load (Heat check in Health). Clean dust from fans and filters.";
    private const string SystemFiles = "Repair Windows files: open Terminal as administrator and run sfc /scannow, then DISM /Online /Cleanup-Image /RestoreHealth.";
    private const string DriveHealth = "Check the drive's health (Storage shows it) and back up anything important.";
    private const string BiosUpdate = "Update the motherboard's BIOS from its maker's website.";
    private const string RecentChange = "If it started after a new driver, app or Windows update, undo that change.";
    private const string SleepDrivers = "Update chipset, Wi-Fi, USB and graphics drivers; these take part in sleep and wake.";

    private static readonly Dictionary<uint, BugCheckInfo> Known = new()
    {
        [0x0A] = new("IRQL_NOT_LESS_OR_EQUAL", "A driver touched memory it wasn't allowed to at that moment.", "Usually a faulty or outdated driver, sometimes unstable memory.", CrashCause.Driver, [UpdateDrivers, RecentChange, MemoryTest]),
        [0xD1] = new("DRIVER_IRQL_NOT_LESS_OR_EQUAL", "A driver touched memory it wasn't allowed to at that moment.", "Almost always a driver; network and graphics drivers are the usual ones.", CrashCause.Driver, [UpdateDrivers, RecentChange]),
        [0x1A] = new("MEMORY_MANAGEMENT", "Windows found its memory bookkeeping damaged.", "Most often unstable memory: a failing stick or an XMP/EXPO profile that is too fast for this PC. Sometimes a driver.", CrashCause.Memory, [MemoryTest, UndoOverclock, UpdateDrivers]),
        [0x19] = new("BAD_POOL_HEADER", "A block of Windows' memory was damaged.", "Usually a driver writing where it shouldn't, sometimes unstable memory.", CrashCause.Driver, [UpdateDrivers, MemoryTest]),
        [0xC2] = new("BAD_POOL_CALLER", "A driver asked for memory in a way Windows doesn't allow.", "A faulty driver.", CrashCause.Driver, [UpdateDrivers, RecentChange]),
        [0x1E] = new("KMODE_EXCEPTION_NOT_HANDLED", "A driver ran into an error it didn't handle.", "Usually a faulty driver, sometimes unstable hardware.", CrashCause.Driver, [UpdateDrivers, RecentChange, UndoOverclock]),
        [0x3B] = new("SYSTEM_SERVICE_EXCEPTION", "Part of Windows or a driver hit an error while working for an app.", "Usually a driver (graphics and antivirus most often), sometimes damaged Windows files.", CrashCause.Driver, [UpdateDrivers, SystemFiles, RecentChange]),
        [0x50] = new("PAGE_FAULT_IN_NONPAGED_AREA", "Windows or a driver read memory that wasn't there.", "A faulty driver or unstable memory; antivirus drivers are a frequent cause.", CrashCause.Driver, [UpdateDrivers, MemoryTest, RecentChange]),
        [0x7E] = new("SYSTEM_THREAD_EXCEPTION_NOT_HANDLED", "A Windows or driver task ran into an error it didn't handle.", "Usually a faulty or outdated driver.", CrashCause.Driver, [UpdateDrivers, RecentChange]),
        [0x8E] = new("KERNEL_MODE_EXCEPTION_NOT_HANDLED", "A driver ran into an error it didn't handle.", "A faulty driver or unstable memory.", CrashCause.Driver, [UpdateDrivers, MemoryTest]),
        [0x7F] = new("UNEXPECTED_KERNEL_MODE_TRAP", "The processor raised an error Windows couldn't recover from.", "Most often hardware: overclocking, overheating or failing memory.", CrashCause.Hardware, [UndoOverclock, CheckHeat, MemoryTest]),
        [0x9C] = new("MACHINE_CHECK_EXCEPTION", "The processor reported a hardware error.", "Hardware: overclocking, voltage, heat, or a failing part.", CrashCause.Hardware, [UndoOverclock, CheckHeat, BiosUpdate]),
        [0x124] = new("WHEA_UNCORRECTABLE_ERROR", "The hardware itself reported an error it couldn't correct.", "Hardware: most often an overclock or undervolt that isn't stable, heat, or power; sometimes a failing part.", CrashCause.Hardware, [UndoOverclock, CheckHeat, BiosUpdate, MemoryTest]),
        [0x101] = new("CLOCK_WATCHDOG_TIMEOUT", "One of the processor's cores stopped answering.", "Usually the processor's settings: overclock, undervolt or an outdated BIOS. Rarely a failing processor.", CrashCause.Hardware, [UndoOverclock, BiosUpdate, CheckHeat]),
        [0x9F] = new("DRIVER_POWER_STATE_FAILURE", "A driver didn't finish going to sleep or waking up in time.", "A driver that handles sleep badly; Wi-Fi, USB, graphics and chipset drivers are the usual ones.", CrashCause.Driver, [SleepDrivers, RecentChange]),
        [0xA0] = new("INTERNAL_POWER_ERROR", "Windows' power management ran into an error.", "Usually a driver or the BIOS's power settings.", CrashCause.Power, [SleepDrivers, BiosUpdate]),
        [0x116] = new("VIDEO_TDR_FAILURE", "The graphics driver stopped responding and couldn't be restarted.", "The graphics driver, a graphics card overclock, or heat; rarely a failing card or not enough power to it.", CrashCause.Graphics, ["Update or clean-install the graphics driver (Drivers in Health).", "If the graphics card is overclocked, set it back to stock.", CheckHeat]),
        [0x117] = new("VIDEO_TDR_TIMEOUT_DETECTED", "The graphics driver stopped responding.", "The graphics driver, a graphics card overclock, or heat.", CrashCause.Graphics, ["Update or clean-install the graphics driver (Drivers in Health).", "If the graphics card is overclocked, set it back to stock.", CheckHeat]),
        [0x119] = new("VIDEO_SCHEDULER_INTERNAL_ERROR", "Windows' graphics scheduler found something wrong.", "Usually the graphics driver.", CrashCause.Graphics, ["Update or clean-install the graphics driver (Drivers in Health).", SystemFiles]),
        [0x10E] = new("VIDEO_MEMORY_MANAGEMENT_INTERNAL", "The graphics driver's memory bookkeeping went wrong.", "Usually the graphics driver.", CrashCause.Graphics, ["Update or clean-install the graphics driver (Drivers in Health).", RecentChange]),
        [0x113] = new("VIDEO_DXGKRNL_FATAL_ERROR", "Windows' graphics core ran into an error.", "Usually the graphics driver.", CrashCause.Graphics, ["Update or clean-install the graphics driver (Drivers in Health).", SystemFiles]),
        [0x133] = new("DPC_WATCHDOG_VIOLATION", "A driver kept the processor busy for too long.", "Usually a driver; storage (SSD) drivers and firmware are common, and so are audio and network drivers.", CrashCause.Driver, [UpdateDrivers, "Update the SSD's firmware with its maker's tool.", RecentChange]),
        [0x139] = new("KERNEL_SECURITY_CHECK_FAILURE", "Windows found its own data damaged and stopped to stay safe.", "Usually a driver, sometimes unstable memory or damaged Windows files.", CrashCause.Driver, [UpdateDrivers, MemoryTest, SystemFiles]),
        [0x13A] = new("KERNEL_MODE_HEAP_CORRUPTION", "Windows found a block of its memory damaged.", "Usually a driver, sometimes unstable memory.", CrashCause.Driver, [UpdateDrivers, MemoryTest]),
        [0x109] = new("CRITICAL_STRUCTURE_CORRUPTION", "Windows found its core code or data changed.", "A driver, unstable memory, or software that patches Windows (some cheat tools and old antivirus).", CrashCause.Driver, [MemoryTest, UpdateDrivers, RecentChange]),
        [0xEF] = new("CRITICAL_PROCESS_DIED", "A part of Windows it can't run without stopped.", "Damaged Windows files, a failing drive, or a driver.", CrashCause.Windows, [SystemFiles, DriveHealth, RecentChange]),
        [0xC000021A] = new("STATUS_SYSTEM_PROCESS_TERMINATED", "A part of Windows it can't run without stopped.", "Damaged Windows files, or a recent update or driver.", CrashCause.Windows, [SystemFiles, RecentChange]),
        [0x7A] = new("KERNEL_DATA_INPAGE_ERROR", "Windows couldn't read back data it had stored on the drive.", "The drive or its cable or connection; sometimes memory.", CrashCause.Storage, [DriveHealth, "Reseat or replace the drive's cable (or reseat an M.2 drive).", MemoryTest]),
        [0x77] = new("KERNEL_STACK_INPAGE_ERROR", "Windows couldn't read back data it had stored on the drive.", "The drive or its connection; sometimes memory.", CrashCause.Storage, [DriveHealth, MemoryTest]),
        [0x154] = new("UNEXPECTED_STORE_EXCEPTION", "Windows' memory store ran into a read error.", "Usually the drive, sometimes a driver or antivirus.", CrashCause.Storage, [DriveHealth, UpdateDrivers]),
        [0x7B] = new("INACCESSIBLE_BOOT_DEVICE", "Windows couldn't reach the drive it starts from.", "A storage driver or a changed storage setting in the BIOS (such as AHCI/RAID), or the drive.", CrashCause.Storage, ["Undo any recent change to storage settings in the BIOS.", DriveHealth]),
        [0xF7] = new("DRIVER_OVERRAN_STACK_BUFFER", "A driver wrote past the end of its memory.", "A faulty driver.", CrashCause.Driver, [UpdateDrivers, RecentChange]),
        [0x18B] = new("SECURE_KERNEL_ERROR", "Windows' secure core ran into an error.", "Usually a driver or the BIOS.", CrashCause.Driver, [UpdateDrivers, BiosUpdate]),
        [0x1E0] = new("ILLEGAL_IOMMU_PAGE_FAULT", "A device tried to reach memory it wasn't given.", "Usually a graphics or other device driver.", CrashCause.Driver, [UpdateDrivers, BiosUpdate]),
    };

    public static BugCheckInfo? Find(uint code) => Known.GetValueOrDefault(Normalize(code));
}

/// <summary>
/// Says a crash plainly. Blue screens by their stop code; app crashes by their exception code and the file the crash was in,
/// which often points at the real cause (a graphics driver, an overlay) rather than the app that closed.
/// </summary>
public static class CrashExplainer
{
    /// <summary>Files that belong to a graphics driver, by their start.</summary>
    private static readonly (string Prefix, string Vendor)[] GraphicsFiles =
    [
        ("nvwgf2um", "NVIDIA"), ("nvd3dum", "NVIDIA"), ("nvoglv", "NVIDIA"), ("nvlddmkm", "NVIDIA"), ("nvcuda", "NVIDIA"), ("nvgpucomp", "NVIDIA"), ("nvapi", "NVIDIA"),
        ("atiumd", "AMD"), ("atidxx", "AMD"), ("amdxx", "AMD"), ("aticfx", "AMD"), ("atio6axx", "AMD"), ("amdxc", "AMD"), ("amdvlk", "AMD"),
        ("igd10", "Intel"), ("igd12", "Intel"), ("igdumd", "Intel"), ("igxelpicd", "Intel"), ("igvk", "Intel"), ("ig9icd", "Intel"),
    ];

    /// <summary>Overlays and add-ons that load into games and are a known source of crashes there.</summary>
    private static readonly (string File, string Name)[] AddOns =
    [
        ("gameoverlayrenderer", "Steam overlay"), ("discordhook", "Discord overlay"), ("rtsshooks", "RivaTuner (MSI Afterburner)"),
        ("graphics-hook", "OBS game capture"), ("nahimicosd", "Nahimic overlay"), ("ssaudioosd", "SteelSeries Sonar overlay"),
        ("overlay64", "overlay64"), ("medal", "Medal"), ("reshade", "ReShade"), ("dxgi_reshade", "ReShade"), ("eossdk", "Epic Online Services"),
        ("nvspcap", "NVIDIA ShadowPlay"), ("action_x64", "Mirillis Action!"), ("bdcam", "Bandicam"),
    ];

    private static readonly Dictionary<uint, (string Name, string Meaning)> Exceptions = new()
    {
        [0xC0000005] = ("access violation", "The app tried to use memory it doesn't own."),
        [0xC0000409] = ("fail-fast", "The app noticed something was wrong and stopped itself on purpose to stay safe."),
        [0xC0000374] = ("heap corruption", "The app's memory was found damaged."),
        [0xC00000FD] = ("stack overflow", "The app ran out of room for its own work, usually a bug in it."),
        [0xC000001D] = ("illegal instruction", "The app ran an instruction this processor couldn't run."),
        [0xC0000006] = ("in-page error", "The app's files couldn't be read from the drive."),
        [0xC0000142] = ("start-up failure", "A part the app needs failed to load as it started."),
        [0xC0000135] = ("missing file", "A file the app needs wasn't found."),
        [0xC0000417] = ("invalid parameter", "The app passed bad data to Windows and stopped."),
        [0x80131623] = (".NET fail-fast", "The app stopped itself on purpose after an error it couldn't recover from."),
        [0xE0434352] = (".NET exception", "The app hit an error in its own code that it didn't handle."),
        [0xE06D7363] = ("C++ exception", "The app hit an error in its own code that it didn't handle."),
        [0x80000003] = ("breakpoint", "The app stopped at a check its makers left in."),
        [0x40000015] = ("fatal exit", "The app ended itself after an error."),
        [0xC0000094] = ("divide by zero", "The app tried to divide by zero, a bug in it."),
        [0xC000041D] = ("unhandled callback error", "The app hit an error while Windows was calling into it."),
    };

    public static string? GraphicsVendor(string? module) =>
        module is null ? null : GraphicsFiles.FirstOrDefault(g => module.StartsWith(g.Prefix, StringComparison.OrdinalIgnoreCase)).Vendor;

    public static string? AddOn(string? module) =>
        module is null ? null : AddOns.FirstOrDefault(a => module.StartsWith(a.File, StringComparison.OrdinalIgnoreCase)).Name;

    public static string AppName(string? exe) =>
        string.IsNullOrWhiteSpace(exe) ? "An app" : exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe[..^4] : exe;

    public static CrashExplanation Explain(CrashEvent e) => e.Kind switch
    {
        CrashKind.BlueScreen => BlueScreen(e),
        CrashKind.SuddenShutdown => new("The PC shut off suddenly",
            "Windows didn't shut down cleanly and there was no blue screen: the power was cut, the PC froze and was reset, or it was held off with the power button.",
            "If nobody turned it off: power (a loose cable, a power strip, or a power supply that can't keep up under load), heat, or a hard freeze.",
            CrashCause.Power,
            ["If it happens under load (games, renders), check temperatures in Heat check and whether the power supply is strong enough for the graphics card.",
             "Plug the PC straight into the wall, not a power strip, to rule that out.",
             "If the PC froze before, note what was running; Afina keeps this list so you can spot a pattern."],
            "Kernel-Power 41, no stop code"),
        CrashKind.GraphicsReset => new("The graphics driver reset",
            "The graphics driver stopped responding for a moment and Windows restarted it. The screen may have flickered or gone black, and a game may have closed.",
            "The graphics driver, a graphics card overclock, or heat. Now and then it happens once; several in a few days is worth fixing.",
            CrashCause.Graphics,
            ["Update or clean-install the graphics driver (Drivers in Health).", "If the graphics card is overclocked, set it back to stock.", "Check the graphics card's temperature in Heat check."],
            "Display 4101" + (e.Driver is { } dr ? " · " + dr : "")),
        CrashKind.AppHang => new($"{AppName(e.App)} stopped responding",
            $"{AppName(e.App)} froze and was closed, by you or by Windows.",
            "Usually the app itself waiting on something (a slow drive, the network, a big file). If it happens often, the app's own update or support is the place to look.",
            CrashCause.App,
            ["Update the app (App updates in Health).", "If it hangs while saving or opening files, check the drive in Storage."],
            "Application Hang 1002" + (e.AppVersion is { } v ? " · version " + v : "")),
        _ => AppCrash(e),
    };

    private static CrashExplanation BlueScreen(CrashEvent e)
    {
        var code = e.Code ?? 0;
        var hex = $"0x{code:X8}";
        var tech = (BugCheck.Find(code) is { } k ? $"{k.Name} · {hex}" : hex) + (e.DumpPath is { } p ? " · dump: " + p : "");
        if (BugCheck.Find(code) is { } info)
            return new($"Blue screen: {info.Name}", info.WhatHappened, info.LikelyCause, info.Cause, info.Steps, tech);
        return new("Blue screen",
            "Windows stopped to protect itself after an error it couldn't recover from.",
            "This stop code is uncommon; it is worth searching for along with the dump file. Drivers are the most common cause of blue screens in general.",
            CrashCause.Unknown,
            ["Update the drivers for your graphics card, chipset, network and storage (Drivers in Health covers graphics).",
             "If it started after a new driver, app or Windows update, undo that change."],
            tech);
    }

    private static CrashExplanation AppCrash(CrashEvent e)
    {
        var app = AppName(e.App);
        var title = $"{app} crashed";
        var code = e.Code is { } c ? Exceptions.GetValueOrDefault(c) : default;
        var what = code.Meaning ?? $"{app} closed because of an error.";
        var tech = string.Join(" · ", new[]
        {
            e.Code is { } x ? $"0x{x:X8}" + (code.Name is { } n ? $" ({n})" : "") : null,
            e.Module is { } m && !m.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? "in " + m : null,
            e.AppVersion is { } v ? "version " + v : null,
        }.Where(s => s is not null));

        if (GraphicsVendor(e.Module) is { } vendor)
            return new(title, what,
                $"It happened inside the {vendor} graphics driver. That driver, or a graphics card overclock, is the likely cause; the app itself may be fine.",
                CrashCause.Graphics,
                [$"Update or clean-install the {vendor} graphics driver (Drivers in Health).", "If the graphics card is overclocked, set it back to stock.", "If it began with a new driver, go back to the one before."],
                tech);
        if (AddOn(e.Module) is { } addOn)
            return new(title, what,
                $"It happened inside an add-on that loads into the app: {addOn}. That, not the app itself, is the likely cause.",
                CrashCause.AddOn,
                [$"Turn off {addOn} for {app} and see if the crashes stop.", $"Update {addOn}.", "Update the app (App updates in Health)."],
                tech);
        if (e.Code == 0xC000001D)
            return new(title, what, "An unstable processor overclock or undervolt, or an app built for newer processors.", CrashCause.Hardware,
                ["If the processor is overclocked or undervolted, set it back to stock.", "Update the app (App updates in Health)."], tech);
        if (e.Code == 0xC0000006)
            return new(title, what, "The drive (or a network drive the app ran from) couldn't be read.", CrashCause.Storage,
                ["Check the drive's health (Storage shows it).", "If the app runs from a network or USB drive, copy it to the PC."], tech);
        return new(title, what,
            "Most often a bug in the app or one of its add-ons or mods. If many different apps crash like this, look at the PC instead: memory or an overclock.",
            CrashCause.App,
            ["Update the app (App updates in Health).", "Turn off its mods, add-ons and overlays, then add them back one by one.", "If the app has a repair or verify-files option (Steam, Epic, Battle.net), run it."],
            tech);
    }
}

/// <summary>Something that only shows across several crashes, which points at a cause better than any one of them.</summary>
public sealed record CrashPattern(string Title, string Text, IReadOnlyList<string> Steps);

public static class CrashPatterns
{
    /// <summary>Patterns, most telling first. Only crashes from the window given count.</summary>
    public static IReadOnlyList<CrashPattern> Find(IReadOnlyList<CrashEvent> events)
    {
        var found = new List<CrashPattern>();
        var blue = events.Where(e => e.Kind == CrashKind.BlueScreen).ToList();
        var codes = blue.Where(e => e.Code is not null).GroupBy(e => BugCheck.Normalize(e.Code!.Value)).ToList();

        if (codes.Count >= 3)
            found.Add(new("Different blue screens each time",
                $"{blue.Count} blue screens with {codes.Count} different stop codes. When the code keeps changing, the cause is usually the hardware (memory, an overclock, heat or power) rather than one driver.",
                ["If anything is overclocked (CPU, memory XMP/EXPO, graphics card), set it back to stock and see if the crashes stop.",
                 "Test the memory: search Start for Windows Memory Diagnostic and let it run on restart.",
                 "Check temperatures under load (Heat check in Health). Clean dust from fans and filters."]));
        foreach (var g in codes.Where(g => g.Count() >= 2).OrderByDescending(g => g.Count()))
        {
            var name = BugCheck.Find(g.Key)?.Name ?? $"0x{g.Key:X8}";
            found.Add(new($"The same blue screen {g.Count()} times",
                $"{name} keeps coming back, so it has one cause to find. The steps for it are below, most likely first.",
                BugCheck.Find(g.Key)?.Steps ?? []));
        }

        var graphics = events.Count(e => e.Kind == CrashKind.GraphicsReset
                                          || e.Kind == CrashKind.AppCrash && CrashExplainer.GraphicsVendor(e.Module) is not null
                                          || e.Kind == CrashKind.BlueScreen && e.Code is { } c && BugCheck.Find(c)?.Cause == CrashCause.Graphics);
        if (graphics >= 3)
            found.Add(new("The graphics driver is behind several crashes",
                $"{graphics} crashes and resets came from the graphics driver. Fixing the driver should stop most of them.",
                ["Clean-install the graphics driver (Drivers in Health); a clean install clears old settings too.",
                 "If the graphics card is overclocked, set it back to stock.",
                 "Check the graphics card's temperature in Heat check."]));

        foreach (var g in events.Where(e => e.Kind == CrashKind.AppCrash && CrashExplainer.AddOn(e.Module) is not null)
                     .GroupBy(e => CrashExplainer.AddOn(e.Module)!).Where(g => g.Count() >= 2))
            found.Add(new($"An overlay is in {g.Count()} crashes",
                $"{g.Count()} crashes happened inside {g.Key}. Turning it off is the quickest test.",
                [$"Turn off {g.Key} and see if the crashes stop."]));

        var apps = events.Where(e => e.Kind == CrashKind.AppCrash).ToList();
        var memoryLike = apps.Where(e => e.Code is 0xC0000005 or 0xC0000374 && CrashExplainer.GraphicsVendor(e.Module) is null && CrashExplainer.AddOn(e.Module) is null)
            .Select(e => e.App?.ToLowerInvariant()).Distinct().Count();
        if (memoryLike >= 4)
            found.Add(new("Many different apps crash",
                $"{memoryLike} different apps crashed with memory errors. One app crashing is usually that app; many at once usually means the PC: memory or an overclock.",
                ["Test the memory: search Start for Windows Memory Diagnostic and let it run on restart.",
                 "If memory runs an XMP/EXPO profile, try it off (or one step slower) for a few days."]));

        foreach (var g in apps.Concat(events.Where(e => e.Kind == CrashKind.AppHang))
                     .GroupBy(e => CrashExplainer.AppName(e.App)).Where(g => g.Count() >= 3).OrderByDescending(g => g.Count()))
            found.Add(new($"{g.Key} crashed {g.Count()} times",
                "One app crashing again and again is most often that app, its mods or its add-ons, and not the PC.",
                ["Update the app (App updates in Health).", "If it has a repair or verify-files option (Steam, Epic, Battle.net), run it.", "Turn off its mods and overlays, then add them back one by one."]));

        var sudden = events.Count(e => e.Kind == CrashKind.SuddenShutdown);
        if (sudden >= 2)
            found.Add(new($"The PC shut off suddenly {sudden} times",
                "More than once without a blue screen points at power or heat more than at software.",
                ["Plug the PC straight into the wall, not a power strip, to rule that out.",
                 "Check temperatures under load (Heat check in Health).",
                 "If it happens in games, the power supply may be too weak for the graphics card at full load."]));
        return found;
    }
}
