namespace Noctera.App.Platform;

/// <summary>
/// How a program was started. A Rhino opened by double-clicking a file has that file's path here, which tells Noctera
/// what it has open even when its window title doesn't. Read once per program: a command line never changes.
/// </summary>
public static class ProcessCommandLine
{
    private static readonly Dictionary<int, string?> Known = [];

    public static string? Get(int pid)
    {
        lock (Known)
            if (Known.TryGetValue(pid, out var known)) return known;
        string? line = null;
        try
        {
            using var s = new System.Management.ManagementObjectSearcher($"SELECT CommandLine FROM Win32_Process WHERE ProcessId = {pid}");
            foreach (var o in s.Get()) using (o) line = o["CommandLine"] as string;
        }
        catch (Exception e) when (e is System.Management.ManagementException or System.Runtime.InteropServices.COMException or UnauthorizedAccessException) { }
        lock (Known)
        {
            if (Known.Count > 500) Known.Clear(); // program ids are reused over a long session
            Known[pid] = line;
        }
        return line;
    }
}
