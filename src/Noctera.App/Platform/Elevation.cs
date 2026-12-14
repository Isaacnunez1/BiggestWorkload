using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;

namespace Noctera.App.Platform;

/// <summary>
/// Noctera runs with administrator rights without asking each time. The installer (which Windows asks about once)
/// registers a task, "\Noctera\Noctera", that starts Noctera.exe with the highest rights this Windows account has.
/// Opened any other way (Start menu, sign-in, an update), Noctera hands its arguments to that task and steps aside,
/// so every change it makes (an all-users start-up app, a driver, a restore point) just works.
/// Only the installed copy, in Program Files (which only administrators can change), is started this way.
/// </summary>
internal static class Elevation
{
    public const string TaskName = @"\Noctera\Noctera";
    private const string FromTask = "--from-task";
    private static string LaunchFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "launch-args.json");

    public static bool IsElevated
    {
        get
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    /// <summary>The arguments to act on: for a copy the task started, the ones the copy that stepped aside was given.</summary>
    public static string[] Args(string[] args)
    {
        if (!args.Contains(FromTask, StringComparer.OrdinalIgnoreCase)) return args;
        try
        {
            if (File.Exists(LaunchFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(LaunchFile) < TimeSpan.FromMinutes(1))
            {
                var saved = JsonSerializer.Deserialize<string[]>(File.ReadAllText(LaunchFile)) ?? [];
                File.Delete(LaunchFile);
                return saved;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        return [];
    }

    /// <summary>
    /// Starts the installed Noctera again through the task, with administrator rights and these arguments.
    /// False when this copy already has them, isn't the installed one, or the task isn't there (then this copy carries on).
    /// </summary>
    public static bool Relaunch(string[] args)
    {
        if (IsElevated || !Install.IsInProgramFiles) return false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LaunchFile)!);
            File.WriteAllText(LaunchFile, JsonSerializer.Serialize(args));
            return SchTasks("/Run", "/TN", TaskName) == 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>"Noctera.exe --register-elevation", run by the installer as administrator: makes (or replaces) the task.</summary>
    public static int Register()
    {
        using var id = WindowsIdentity.GetCurrent();
        var xml = TaskXml(id.Name, Install.ExePath);
        var file = Path.Combine(Path.GetTempPath(), $"Noctera-task-{Guid.NewGuid():N}.xml");
        try
        {
            File.WriteAllText(file, xml, System.Text.Encoding.Unicode);
            return SchTasks("/Create", "/TN", TaskName, "/XML", file, "/F");
        }
        finally { try { File.Delete(file); } catch (IOException) { } }
    }

    /// <summary>"Noctera.exe --unregister-elevation", run by the uninstaller.</summary>
    public static int Unregister() => SchTasks("/Delete", "/TN", TaskName, "/F");

    /// <summary>
    /// Started only on demand (no trigger), with this account's highest rights, at normal priority, never stopped
    /// for time or battery. Several may start at once (opening it twice): Noctera itself keeps to one window.
    /// </summary>
    internal static string TaskXml(string user, string exe) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Author>Noctera</Author>
            <Description>Opens Noctera with administrator rights, so it can change settings for this PC without asking each time. Removed when Noctera is uninstalled.</Description>
          </RegistrationInfo>
          <Principals>
            <Principal id="Author">
              <UserId>{System.Security.SecurityElement.Escape(user)}</UserId>
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>Parallel</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <AllowHardTerminate>true</AllowHardTerminate>
            <StartWhenAvailable>false</StartWhenAvailable>
            <RunOnlyIfNetworkAvailable>false</RunOnlyIfNetworkAvailable>
            <IdleSettings><StopOnIdleEnd>false</StopOnIdleEnd><RestartOnIdle>false</RestartOnIdle></IdleSettings>
            <AllowStartOnDemand>true</AllowStartOnDemand>
            <Enabled>true</Enabled>
            <Hidden>false</Hidden>
            <RunOnlyIfIdle>false</RunOnlyIfIdle>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <Priority>4</Priority>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{System.Security.SecurityElement.Escape(exe)}</Command>
              <Arguments>{FromTask}</Arguments>
              <WorkingDirectory>{System.Security.SecurityElement.Escape(Path.GetDirectoryName(exe) ?? "")}</WorkingDirectory>
            </Exec>
          </Actions>
        </Task>
        """;

    private static int SchTasks(params string[] args)
    {
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "schtasks.exe"))
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) start.ArgumentList.Add(a);
        using var p = Process.Start(start);
        if (p is null) return -1;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        return p.WaitForExit(15000) ? p.ExitCode : -1;
    }
}
