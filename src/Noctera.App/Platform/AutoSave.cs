using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Noctera.Core.Hardware;
using Noctera.Core.Recovery;
using Noctera.Core.Snapshots;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>
/// Looks at each open creative app every few seconds (how busy it is, how much memory it holds, whether its window
/// answers) and at the PC (free memory, heat), and hands that to <see cref="CrashGuard"/>. Runs on the watcher's thread.
/// </summary>
internal sealed class CrashSampler
{
    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatus
    {
        public uint Length, Load;
        public ulong TotalPhys, AvailPhys, TotalPage, AvailPage, TotalVirtual, AvailVirtual, AvailExtended;
    }
    [DllImport("kernel32.dll")] private static extern bool GlobalMemoryStatusEx(ref MemoryStatus status);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr hwnd);

    private readonly Dictionary<int, (DateTime At, TimeSpan Cpu)> _last = [];

    public static bool IsCreative(string exe) => AppCatalog.ByExe(exe) is { Category: not AppCategory.Gaming };

    public (IReadOnlyList<AppSample> Apps, SystemSample System) Sample(IReadOnlyList<RunningProcess> running, bool heat)
    {
        var now = DateTime.UtcNow;
        var apps = new List<AppSample>();
        var seen = new HashSet<int>();
        foreach (var r in running)
        {
            if (AppCatalog.ByExe(r.ExeName) is not { Category: not AppCategory.Gaming } app) continue;
            seen.Add(r.Pid);
            try
            {
                using var p = Process.GetProcessById(r.Pid);
                var cpu = p.TotalProcessorTime;
                var cores = _last.TryGetValue(r.Pid, out var l) && now > l.At ? (cpu - l.Cpu).TotalSeconds / (now - l.At).TotalSeconds : 0;
                _last[r.Pid] = (now, cpu);
                var window = p.MainWindowHandle;
                apps.Add(new AppSample(app.Name, Math.Max(0, cores), p.WorkingSet64, window != IntPtr.Zero && IsHungAppWindow(window)));
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { }
        }
        foreach (var gone in _last.Keys.Where(k => !seen.Contains(k)).ToList()) _last.Remove(gone);

        var m = new MemoryStatus { Length = (uint)Marshal.SizeOf<MemoryStatus>() };
        var system = GlobalMemoryStatusEx(ref m) ? new SystemSample((long)m.TotalPhys, (long)m.AvailPhys, heat) : new SystemSample(0, 0, heat);
        return (apps, system);
    }

    /// <summary>The automatic saves the app itself wrote since <paramref name="since"/>, newest first.</summary>
    public static IReadOnlyList<Autosave> AutosavesSince(string app, DateTime since)
    {
        var places = new RecoveryPlaces(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
        return Autosaves.Find(places, DateTime.Now, days: 1)
            .Where(a => string.Equals(a.App, app, StringComparison.OrdinalIgnoreCase) && a.SavedAt > since).ToList();
    }

    /// <summary>The newest automatic save the app itself left in the last hour (Rhino's AutoSave, ZBrush's QuickSave…).</summary>
    public static string? NewestAutosave(string app)
    {
        var places = new RecoveryPlaces(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
        return Autosaves.Find(places, DateTime.Now, days: 1)
            .FirstOrDefault(a => string.Equals(a.App, app, StringComparison.OrdinalIgnoreCase) && a.SavedAt > DateTime.Now.AddHours(-1))?.Path;
    }
}
