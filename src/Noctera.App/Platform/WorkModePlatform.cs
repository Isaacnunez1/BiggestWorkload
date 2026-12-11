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
        foreach (var id in new[] { Ultimate, HighPerformance })
            if (plans.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase)) is { Id: not null } p) return p;
        return null;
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
}

/// <summary>
/// Looks at what is running every three seconds and hands it to Work modes and the Overview.
/// Reading the list of programs is light; each program's location is looked up once and remembered.
/// </summary>
public sealed class ProcessWatcher
{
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

    private static IReadOnlyList<RunningProcess> DemoList() =>
    [
        new(4242, "ZBrush.exe", @"C:\Program Files\Maxon ZBrush 2025\ZBrush.exe"),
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
                if (p.Id <= 4) continue;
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
