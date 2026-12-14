using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>Power plans through Windows' own powercfg tool, and process priority. Neither needs administrator rights.</summary>
internal sealed partial class WindowsWorkModeSystem : IWorkModeSystem
{
    private const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    private const string HighPerformance = "8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c";

    public bool OnBattery => GetSystemPowerStatus(out var status) && status.ACLineStatus == 0;

    [StructLayout(LayoutKind.Sequential)]
    private struct SystemPowerStatus
    {
        public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
        public int BatteryLifeTime, BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus status);

    public (string Id, string Name)? ActivePowerPlan() => Plans(PowerCfg("/getactivescheme")).FirstOrDefault() is { Id: not null } p ? p : null;

    public (string Id, string Name)? FastPowerPlan()
    {
        var plans = Plans(PowerCfg("/list"));
        // Ultimate Performance gets a new id when it is added to a PC, so it is also known by its name.
        var ultimate = plans.FirstOrDefault(p => string.Equals(p.Id, Ultimate, StringComparison.OrdinalIgnoreCase)
                                                 || p.Name.Contains("Ultimate", StringComparison.OrdinalIgnoreCase));
        if (ultimate.Id is not null) return ultimate;
        var high = plans.FirstOrDefault(p => string.Equals(p.Id, HighPerformance, StringComparison.OrdinalIgnoreCase));
        return high.Id is not null ? high : null;
    }

    public bool SetPowerPlan(string id) =>
        GuidPattern().IsMatch(id) && PowerCfg("/setactive", id) is not null;

    private static List<(string Id, string Name)> Plans(string? output) =>
        output is null ? [] : PlanLine().Matches(output).Select(m => (m.Groups[1].Value, m.Groups[2].Value.Trim())).ToList();

    private static string? PowerCfg(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        try
        {
            using var p = Process.Start(start);
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            if (!p.WaitForExit(10_000)) { p.Kill(); return null; }
            return p.ExitCode == 0 ? output : null;
        }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    [GeneratedRegex(@"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})\s*\(([^)]*)\)")]
    private static partial Regex PlanLine();

    [GeneratedRegex(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$")]
    private static partial Regex GuidPattern();

    public ProcessPriority? GetPriority(int pid, string exeName)
    {
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!string.Equals(p.ProcessName + ".exe", exeName, StringComparison.OrdinalIgnoreCase)) return null;
            return p.PriorityClass switch
            {
                ProcessPriorityClass.Idle => ProcessPriority.Idle,
                ProcessPriorityClass.BelowNormal => ProcessPriority.BelowNormal,
                ProcessPriorityClass.Normal => ProcessPriority.Normal,
                ProcessPriorityClass.AboveNormal => ProcessPriority.AboveNormal,
                ProcessPriorityClass.High => ProcessPriority.High,
                ProcessPriorityClass.RealTime => ProcessPriority.RealTime,
                _ => null,
            };
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }

    // Efficiency mode, through the same Windows setting Task Manager uses (power throttling of execution speed).
    private const int ProcessPowerThrottling = 4;
    private const uint ThrottleExecutionSpeed = 0x1;
    private const uint QueryLimited = 0x1000, SetInformation = 0x0200;

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerThrottlingState { public uint Version, ControlMask, StateMask; }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessInformation(IntPtr process, int cls, ref PowerThrottlingState info, int size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(IntPtr process, int cls, ref PowerThrottlingState info, int size);

    public bool? GetEfficiencyMode(int pid, string exeName)
    {
        if (GetPriority(pid, exeName) is null) return null;
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var state = new PowerThrottlingState { Version = 1 };
            if (!GetProcessInformation(h, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>()))
                return false; // this Windows cannot report it; treat as off
            return (state.ControlMask & ThrottleExecutionSpeed) != 0 && (state.StateMask & ThrottleExecutionSpeed) != 0;
        }
        finally { CloseHandle(h); }
    }

    public bool SetEfficiencyMode(int pid, string exeName, bool on)
    {
        if (GetPriority(pid, exeName) is null) return false;
        var h = OpenProcess(SetInformation, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            // "Off" hands the decision back to Windows rather than forcing full speed.
            var state = new PowerThrottlingState { Version = 1, ControlMask = on ? ThrottleExecutionSpeed : 0, StateMask = on ? ThrottleExecutionSpeed : 0 };
            return SetProcessInformation(h, ProcessPowerThrottling, ref state, Marshal.SizeOf<PowerThrottlingState>());
        }
        finally { CloseHandle(h); }
    }

    public bool SetPriority(int pid, string exeName, ProcessPriority priority)
    {
        // Never above AboveNormal: High and RealTime can starve Windows itself.
        var cls = priority switch
        {
            ProcessPriority.BelowNormal => ProcessPriorityClass.BelowNormal,
            ProcessPriority.Normal => ProcessPriorityClass.Normal,
            ProcessPriority.AboveNormal => ProcessPriorityClass.AboveNormal,
            _ => (ProcessPriorityClass?)null,
        };
        if (cls is null) return false;
        try
        {
            using var p = Process.GetProcessById(pid);
            if (!string.Equals(p.ProcessName + ".exe", exeName, StringComparison.OrdinalIgnoreCase)) return false;
            p.PriorityClass = cls.Value;
            return true;
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>Demo mode: a pretend power plan and pretend priorities.</summary>
internal sealed class DemoWorkModeSystem : IWorkModeSystem
{
    private string _plan = "balanced";
    private readonly Dictionary<int, ProcessPriority> _priority = [];
    public bool OnBattery => false;
    public (string Id, string Name)? ActivePowerPlan() => (_plan, _plan == "high" ? "High performance" : "Balanced");
    public (string Id, string Name)? FastPowerPlan() => ("high", "High performance");
    public bool SetPowerPlan(string id) { _plan = id; return true; }
    public ProcessPriority? GetPriority(int pid, string exeName) => _priority.GetValueOrDefault(pid, ProcessPriority.Normal);
    public bool SetPriority(int pid, string exeName, ProcessPriority priority) { _priority[pid] = priority; return true; }
    private readonly HashSet<int> _efficient = [];
    public bool? GetEfficiencyMode(int pid, string exeName) => _efficient.Contains(pid);
    public bool SetEfficiencyMode(int pid, string exeName, bool on) { if (on) _efficient.Add(pid); else _efficient.Remove(pid); return true; }
}

/// <summary>Window titles and how busy each program is, to tell several copies of one app apart.</summary>
public interface IWindowInfo
{
    string? Title(int pid);
    /// <summary>How the program was started, with the file it opened if it was started from one.</summary>
    string? CommandLine(int pid);
    /// <summary>Total processor time the program has used so far, or null if it has exited.</summary>
    TimeSpan? CpuTime(int pid);
}

internal sealed class WindowsWindowInfo : IWindowInfo
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr hwnd, uint cmd);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);

    public string? Title(int pid)
    {
        string? best = null;
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd) || GetWindow(hwnd, 4 /* GW_OWNER */) != IntPtr.Zero) return true;
            GetWindowThreadProcessId(hwnd, out var owner);
            if (owner != pid) return true;
            var sb = new StringBuilder(512);
            if (GetWindowText(hwnd, sb, sb.Capacity) > 0 && (best is null || sb.Length > best.Length)) best = sb.ToString();
            return true;
        }, IntPtr.Zero);
        return best;
    }

    // Asking Windows is slow-ish and a program's command line never changes, so each is read once.
    private readonly Dictionary<int, string?> _commandLines = [];

    public string? CommandLine(int pid)
    {
        lock (_commandLines)
            if (_commandLines.TryGetValue(pid, out var known)) return known;
        string? line = null;
        try
        {
            using var s = new System.Management.ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (var o in s.Get()) using (o) line = o["CommandLine"] as string;
        }
        catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        lock (_commandLines) _commandLines[pid] = line;
        return line;
    }

    public TimeSpan? CpuTime(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.TotalProcessorTime; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
    }
}

internal sealed class DemoWindowInfo : IWindowInfo
{
    private static readonly Dictionary<int, (string Title, double Cores)> Windows = new()
    {
        [7101] = ("Pavilion facade.3dm (1.2 GB) - Rhino 8 Commercial - Perspective", 1.0),
        [7102] = ("Chair study.3dm (36 MB) - Rhino 8 Commercial - Top", 0.0),
        [7103] = ("Site model.3dm (410 MB) - Rhino 8 Commercial - Perspective", 3.6),
    };
    private readonly DateTime _start = DateTime.UtcNow;
    public string? Title(int pid) => Windows.TryGetValue(pid, out var w) ? w.Title : null;
    public string? CommandLine(int pid) => null;
    public TimeSpan? CpuTime(int pid) => Windows.TryGetValue(pid, out var w) ? (DateTime.UtcNow - _start) * w.Cores : null;
}

/// <summary>
/// Looks at what is running every three seconds and hands it to Work modes and the Overview.
/// Reading the list of programs is light; each program's location is looked up once and remembered.
/// </summary>
public sealed class ProcessWatcher
{
    private static readonly HashSet<int> OwnPids = [];

    /// <summary>
    /// Programs Noctera starts itself (Blender for a Before and after reading, nvidia-smi, PresentMon) are left out of
    /// what's running, so they never set off Work mode, its offer, or the Home card.
    /// </summary>
    public static void Ignore(int pid) { lock (OwnPids) OwnPids.Add(pid); }
    public static void Forget(int pid) { lock (OwnPids) OwnPids.Remove(pid); }
    public static bool IsOwn(int pid) { lock (OwnPids) return OwnPids.Contains(pid); }

    private readonly bool _demo;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    private readonly Dictionary<int, (string Exe, string? Path)> _paths = [];
    private bool _busy;

    internal ProcessWatcher(bool demo)
    {
        _demo = demo;
        _timer.Tick += async (_, _) => await TickAsync();
    }

    /// <summary>Runs on a background thread with each new list, before <see cref="Changed"/>.</summary>
    public Action<IReadOnlyList<RunningProcess>>? OnBackground { get; set; }
    /// <summary>Raised on the UI thread with each new list.</summary>
    public event Action<IReadOnlyList<RunningProcess>>? Changed;

    public void Start()
    {
        _timer.Start();
        _ = TickAsync();
    }

    public void Stop() => _timer.Stop();

    private async Task TickAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            var list = await Task.Run(() =>
            {
                var running = _demo ? DemoList() : Read();
                OnBackground?.Invoke(running);
                return running;
            });
            Changed?.Invoke(list);
        }
        catch (Exception e)
        {
            Debug.WriteLine($"Process watch failed: {e.Message}");
        }
        finally
        {
            _busy = false;
        }
    }

    /// <summary>The demo's Roblox, open beside Rhino.</summary>
    public const int DemoGamePid = 7201;

    private static IReadOnlyList<RunningProcess> DemoList() =>
    [
        new(7101, "Rhino.exe", @"C:\Program Files\Rhino 8\System\Rhino.exe"),
        new(7102, "Rhino.exe", @"C:\Program Files\Rhino 8\System\Rhino.exe"),
        new(7103, "Rhino.exe", @"C:\Program Files\Rhino 8\System\Rhino.exe"),
        // A game open beside Rhino, so the demo shows the "which goes first?" choice.
        new(DemoGamePid, "RobloxPlayerBeta.exe", @"C:\Users\Demo\AppData\Local\Roblox\Versions\version-demo\RobloxPlayerBeta.exe"),
        new(5151, "OneDrive.exe", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe"),
        new(5252, "Dropbox.exe", @"C:\Program Files (x86)\Dropbox\Client\Dropbox.exe"),
    ];

    private IReadOnlyList<RunningProcess> Read()
    {
        var list = new List<RunningProcess>();
        var seen = new HashSet<int>();
        foreach (var p in Process.GetProcesses())
            using (p)
            {
                if (p.Id <= 4 || IsOwn(p.Id)) continue;
                var exe = p.ProcessName + ".exe";
                seen.Add(p.Id);
                if (!_paths.TryGetValue(p.Id, out var known) || known.Exe != exe)
                    _paths[p.Id] = known = (exe, ImagePath(p.Id));
                list.Add(new RunningProcess(p.Id, exe, known.Path));
            }
        foreach (var gone in _paths.Keys.Where(id => !seen.Contains(id)).ToList()) _paths.Remove(gone);
        return list;
    }

    private static string? ImagePath(int pid)
    {
        var h = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (h == IntPtr.Zero) return null;
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);
}

/// <summary>
/// The program whose window fills the screen right now, as games do (true full screen or borderless).
/// The desktop itself does not count.
/// </summary>
internal static class FullScreen
{
    [StructLayout(LayoutKind.Sequential)] private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public Rect Monitor, Work; public uint Flags; }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int max);
    [DllImport("shell32.dll")] private static extern int SHQueryUserNotificationState(out int state);

    private static readonly HashSet<string> Desktop = ["Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd"];

    public static int? Pid()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            if (hwnd == IntPtr.Zero) return null;
            var cls = new StringBuilder(256);
            GetClassName(hwnd, cls, cls.Capacity);
            if (Desktop.Contains(cls.ToString())) return null;

            // Windows' own flag for a Direct3D game in exclusive full screen (3), or a window covering its whole monitor.
            var exclusive = SHQueryUserNotificationState(out var state) == 0 && state == 3;
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            var covers = GetWindowRect(hwnd, out var r) && GetMonitorInfo(MonitorFromWindow(hwnd, 2), ref info)
                         && r.Left <= info.Monitor.Left && r.Top <= info.Monitor.Top && r.Right >= info.Monitor.Right && r.Bottom >= info.Monitor.Bottom;
            if (!exclusive && !covers) return null;
            GetWindowThreadProcessId(hwnd, out var pid);
            return pid > 0 ? pid : null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; }
    }
}
