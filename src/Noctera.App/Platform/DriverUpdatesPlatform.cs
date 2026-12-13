using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Runtime.InteropServices;
using Noctera.Core.Drivers;

namespace Noctera.App.Platform;

/// <summary>Driver updates from Windows Update: the same catalog Settings › Windows Update › Optional updates shows.</summary>
public interface IDriverUpdates
{
    Task<IReadOnlyList<DriverUpdate>> SearchAsync(CancellationToken ct = default);
    /// <summary>Installs the chosen drivers in an administrator copy of Noctera (one Windows prompt).</summary>
    Task<DriverInstallResult> InstallAsync(IReadOnlyList<string> ids);
}

public sealed class WindowsDriverUpdates : IDriverUpdates
{
    private const string Criteria = "IsInstalled=0 and Type='Driver' and IsHidden=0";

    public Task<IReadOnlyList<DriverUpdate>> SearchAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var updates = new List<DriverUpdate>();
        foreach (var u in Search(out _)) updates.Add(Read(u));
        return DriverUpdate.Ordered(updates);
    }, ct);

    /// <summary>The Windows Update Agent, through its scripting interface.</summary>
    private static List<dynamic> Search(out dynamic session)
    {
        var type = Type.GetTypeFromProgID("Microsoft.Update.Session") ?? throw new InvalidOperationException("Windows Update isn't available on this PC.");
        session = Activator.CreateInstance(type)!;
        session.ClientApplicationID = "Noctera";
        dynamic searcher = session.CreateUpdateSearcher();
        dynamic result = searcher.Search(Criteria);
        var list = new List<dynamic>();
        for (var i = 0; i < (int)result.Updates.Count; i++) list.Add(result.Updates.Item(i));
        return list;
    }

    private static DriverUpdate Read(dynamic u)
    {
        DateTime? date = null;
        try { date = (DateTime)u.DriverVerDate; } catch (Exception e) when (e is COMException or InvalidCastException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        string S(Func<string> get) { try { return get() ?? ""; } catch (Exception e) when (e is COMException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return ""; } }
        long bytes = 0;
        try { bytes = Convert.ToInt64(u.MaxDownloadSize); } catch (Exception e) when (e is COMException or InvalidCastException or OverflowException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
        return new DriverUpdate(S(() => (string)u.Identity.UpdateID), S(() => (string)u.Title), S(() => (string)u.DriverClass),
            S(() => (string)u.DriverManufacturer), S(() => (string)u.DriverModel), date, bytes);
    }

    public async Task<DriverInstallResult> InstallAsync(IReadOnlyList<string> ids)
    {
        var result = Path.Combine(Path.GetTempPath(), $"Noctera-drivers-{Guid.NewGuid():N}.json");
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Noctera's own file wasn't found.");
        try
        {
            using var p = Process.Start(new ProcessStartInfo(exe, $"--install-drivers {string.Join(",", ids)} --result \"{result}\"")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) return new() { Error = "Windows didn't start the installation." };
            // Large graphics drivers take several minutes to download and install.
            await p.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromMinutes(30)).Token);
            return File.Exists(result) ? DriverInstallResult.FromJson(await File.ReadAllTextAsync(result)) : new() { Error = "The installation ended without a result. Look in Settings › Windows Update › Update history." };
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return new() { Error = "Nothing changed: the administrator prompt was cancelled." }; }
        catch (OperationCanceledException) { return new() { Error = "Windows is still installing after 30 minutes. Look in Settings › Windows Update for how it's going." }; }
        catch (Exception e) when (e is Win32Exception or IOException or System.Text.Json.JsonException) { return new() { Error = "The installation couldn't run: " + e.Message }; }
        finally { try { File.Delete(result); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
    }

    /// <summary>
    /// "Noctera.exe --install-drivers id,id --result file", run as administrator: makes a system restore point,
    /// then downloads and installs only the chosen drivers, and writes what happened to the result file.
    /// </summary>
    public static int RunInstaller(string[] args)
    {
        var ids = (Arg(args, "--install-drivers") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var file = Arg(args, "--result");
        DriverInstallResult outcome;
        try
        {
            var chosen = Search(out var session).Where(u => ids.Contains((string)u.Identity.UpdateID)).ToList();
            if (chosen.Count == 0) outcome = new() { Error = "These drivers are no longer offered: Windows may have installed them already." };
            else
            {
                var restore = MakeRestorePoint();
                dynamic list = Activator.CreateInstance(Type.GetTypeFromProgID("Microsoft.Update.UpdateColl")!)!;
                foreach (var u in chosen)
                {
                    if (!(bool)u.EulaAccepted) u.AcceptEula();
                    list.Add(u);
                }
                dynamic downloader = session.CreateUpdateDownloader();
                downloader.Updates = list;
                downloader.Download();
                dynamic installer = session.CreateUpdateInstaller();
                installer.Updates = list;
                dynamic r = installer.Install();
                var installed = new List<string>();
                var failed = new List<string>();
                for (var i = 0; i < chosen.Count; i++)
                {
                    // 2 succeeded, 3 succeeded with errors; 4 failed, 5 aborted.
                    int code = r.GetUpdateResult(i).ResultCode;
                    (code is 2 or 3 ? installed : failed).Add((string)chosen[i].Title);
                }
                outcome = new() { Installed = installed, Failed = failed, RestartNeeded = (bool)r.RebootRequired, RestorePointMade = restore };
            }
        }
        catch (Exception e) when (e is COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            outcome = new() { Error = "Windows Update couldn't install them: " + e.Message };
        }
        if (file is not null) File.WriteAllText(file, outcome.ToJson());
        return outcome.Error is null ? 0 : 1;
    }

    /// <summary>A Windows system restore point marked as a driver install. Windows skips it if System Restore is off or one was made today.</summary>
    internal static bool MakeRestorePoint(string name = "Noctera: driver updates")
    {
        try
        {
            using var restore = new ManagementClass(@"\\.\root\default", "SystemRestore", null);
            // 10 = DEVICE_DRIVER_INSTALL, 100 = BEGIN_SYSTEM_CHANGE.
            var code = restore.InvokeMethod("CreateRestorePoint", [name, 10u, 100u]);
            return code is uint c && c == 0;
        }
        catch (Exception e) when (e is ManagementException or COMException or UnauthorizedAccessException) { return false; }
    }

    internal static string? Arg(string[] args, string name)
    {
        var i = Array.FindIndex(args, a => a.Equals(name, StringComparison.OrdinalIgnoreCase));
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}

/// <summary>Demo mode: two sample drivers; installing only pretends.</summary>
public sealed class DemoDriverUpdates : IDriverUpdates
{
    private readonly List<DriverUpdate> _offered =
    [
        new("demo-realtek", "Realtek Semiconductor Corp. - Net - 10.68.815.2024", "Net", "Realtek Semiconductor Corp.", "Realtek Gaming 2.5GbE Family Controller", new DateTime(2024, 8, 15), 4_200_000),
        new("demo-amd-chipset", "Advanced Micro Devices, Inc. - System - 6.10.17.152", "System", "Advanced Micro Devices, Inc.", "AMD SMBus", new DateTime(2024, 10, 17), 1_100_000),
        new("demo-bt", "Intel(R) Wireless Bluetooth(R) - Bluetooth - 23.60.5.10", "Bluetooth", "Intel Corporation", "Intel(R) Wireless Bluetooth(R)", new DateTime(2024, 7, 2), 12_800_000),
    ];

    public async Task<IReadOnlyList<DriverUpdate>> SearchAsync(CancellationToken ct = default)
    {
        await Task.Delay(1500, ct);
        return DriverUpdate.Ordered(_offered);
    }

    public async Task<DriverInstallResult> InstallAsync(IReadOnlyList<string> ids)
    {
        await Task.Delay(2000);
        var done = _offered.Where(u => ids.Contains(u.Id)).ToList();
        _offered.RemoveAll(done.Contains);
        return new() { Installed = done.Select(u => u.Title).ToList(), RestartNeeded = false, RestorePointMade = true };
    }
}
