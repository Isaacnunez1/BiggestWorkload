using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Noctera.Core.Hardware;
using Noctera.Core.Snapshots;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>
/// Finds the project files open in creative apps right now: from each app's window titles, matched to full paths through
/// the files Windows, Rhino and Blender list as opened lately and the saves Noctera has seen. Reads titles and file dates only.
/// </summary>
internal sealed class OpenFileScanner
{
    private delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, StringBuilder text, int max);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);

    private (DateTime At, List<(string Path, DateTime Written)> Files) _recent = (DateTime.MinValue, []);

    /// <param name="seen">Project files Noctera saw being saved lately.</param>
    /// <param name="exact">Files an app reported itself (the Rhino plug-in's open models): used as they are.</param>
    public IReadOnlyList<OpenFile> Scan(IReadOnlyList<RunningProcess> running, IEnumerable<string> seen, IReadOnlyList<OpenFile> exact)
    {
        var apps = new Dictionary<int, string>();
        foreach (var p in running)
            if (AppCatalog.ByExe(p.ExeName) is { Category: not AppCategory.Gaming } app) apps[p.Pid] = app.Name;
        if (apps.Count == 0) return exact;

        var windows = new List<AppWindow>();
        EnumWindows((hwnd, _) =>
        {
            if (!IsWindowVisible(hwnd)) return true;
            GetWindowThreadProcessId(hwnd, out var pid);
            if (!apps.TryGetValue((int)pid, out var name)) return true;
            var sb = new StringBuilder(1024);
            if (GetWindowText(hwnd, sb, sb.Capacity) > 0) windows.Add(new AppWindow(name, sb.ToString()));
            return true;
        }, IntPtr.Zero);

        var known = Known().Concat(Dated(seen)).ToList();
        var found = OpenFiles.Find(windows, known).ToList();
        // A program started from a file (double-clicked in Explorer) names it in its command line: certain, title or not.
        foreach (var (pid, app) in apps)
            if (ProcessCommandLine.Get(pid) is { } line)
                foreach (var f in OpenFiles.Named(line).Where(OpenFiles.IsFull))
                    if (!found.Any(o => o.Path is not null && o.Path.Equals(f, StringComparison.OrdinalIgnoreCase)) && Exists(f))
                    {
                        found.RemoveAll(o => o.Path is null && o.Name.Equals(OpenFiles.FileName(f), StringComparison.OrdinalIgnoreCase));
                        found.Add(new OpenFile(OpenFiles.FileName(f), f, app));
                    }
        // The plug-in's own list first; a title naming the same file adds nothing.
        return exact.Concat(found.Where(f => !exact.Any(e => Same(e, f))))
            .Where(f => f.Path is null || !f.Path.Contains(@"\Noctera\Snapshots\", StringComparison.OrdinalIgnoreCase))
            .ToList();
    }

    private static bool Exists(string path)
    {
        try { return File.Exists(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { return false; }
    }

    private static bool Same(OpenFile a, OpenFile b) =>
        a.Path is not null && b.Path is not null ? a.Path.Equals(b.Path, StringComparison.OrdinalIgnoreCase)
            : a.Name.Equals(b.Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>Project files opened lately, with when each was written. Read at most once a minute.</summary>
    private List<(string Path, DateTime Written)> Known()
    {
        if (DateTime.Now - _recent.At < TimeSpan.FromMinutes(1)) return _recent.Files;
        var files = Dated(SnapshotService.RecentProjectFiles().Distinct(StringComparer.OrdinalIgnoreCase).Take(300)).ToList();
        _recent = (DateTime.Now, files);
        return files;
    }

    private static IEnumerable<(string Path, DateTime Written)> Dated(IEnumerable<string> paths)
    {
        foreach (var p in paths)
        {
            DateTime written;
            try
            {
                if (!SnapshotRules.IsProjectFile(p) || !File.Exists(p)) continue;
                written = File.GetLastWriteTime(p);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { continue; }
            yield return (p, written);
        }
    }
}
