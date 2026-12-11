using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using Noctera.Core.Doctor;
using Noctera.Core.Restore;
using Noctera.Core.Startup;

namespace Noctera.App.Platform;

public interface IStartupApps
{
    IReadOnlyList<StartupEntry> List();
    byte[]? ReadApproval(string key, string value);
    /// <summary>Writes Windows' on/off switch; null removes it (back to on). Throws UnauthorizedAccessException for all-users entries without administrator rights.</summary>
    void WriteApproval(string key, string value, byte[]? bytes);
    /// <summary>Memory the program is using now, or null if it is not running.</summary>
    long? RunningBytes(string? exePath);
}

internal sealed class WindowsStartupApps : IStartupApps
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string Run32Key = @"Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Run";

    public IReadOnlyList<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        AddRun(list, Registry.CurrentUser, RunKey, StartupScope.CurrentUser, "HKCU", "Run");
        AddRun(list, Registry.LocalMachine, RunKey, StartupScope.AllUsers, "HKLM", "Run");
        AddRun(list, Registry.LocalMachine, Run32Key, StartupScope.AllUsers, "HKLM", "Run32");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.Startup), StartupScope.CurrentUser, "HKCU");
        AddFolder(list, Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup), StartupScope.AllUsers, "HKLM");
        return list;
    }

    private void AddRun(List<StartupEntry> list, RegistryKey hive, string path, StartupScope scope, string hiveName, string approvalSub)
    {
        try
        {
            using var key = hive.OpenSubKey(path);
            if (key is null) return;
            foreach (var name in key.GetValueNames().Where(n => n.Length > 0))
            {
                var command = key.GetValue(name) as string;
                var exe = CommandLine.ExeOf(command);
                var approval = $@"{hiveName}\{StartupApproval.Root}\{approvalSub}";
                list.Add(Describe(new StartupEntry
                {
                    Id = $"{hiveName}:{approvalSub}:{name}", Name = name, Command = command, ExePath = exe, Scope = scope,
                    ApprovalKey = approval, ApprovalValue = name,
                    Enabled = StartupApproval.IsEnabled(ReadApproval(approval, name)),
                }));
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
    }

    private void AddFolder(List<StartupEntry> list, string folder, StartupScope scope, string hiveName)
    {
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder)) return;
        foreach (var file in Directory.GetFiles(folder).Where(f => !Path.GetFileName(f).Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
        {
            var name = Path.GetFileName(file);
            var exe = file.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? Shortcut.Target(file) : file;
            var approval = $@"{hiveName}\{StartupApproval.Root}\StartupFolder";
            list.Add(Describe(new StartupEntry
            {
                Id = $"{hiveName}:Folder:{name}", Name = Path.GetFileNameWithoutExtension(file), Command = file, ExePath = exe, Scope = scope,
                ApprovalKey = approval, ApprovalValue = name,
                Enabled = StartupApproval.IsEnabled(ReadApproval(approval, name)),
            }));
        }
    }

    private static StartupEntry Describe(StartupEntry e)
    {
        if (e.ExePath is null || !File.Exists(e.ExePath)) return e;
        try
        {
            var info = FileVersionInfo.GetVersionInfo(e.ExePath);
            var parts = new[] { info.FileDescription, info.CompanyName }.Where(s => !string.IsNullOrWhiteSpace(s)).Select(s => s!.Trim()).Distinct();
            return e with { Description = string.Join(" · ", parts) };
        }
        catch (FileNotFoundException) { return e; }
    }

    private static (RegistryKey Hive, string Path) Split(string key) =>
        key.StartsWith(@"HKLM\") ? (Registry.LocalMachine, key[5..]) : (Registry.CurrentUser, key[5..]);

    public byte[]? ReadApproval(string key, string value)
    {
        var (hive, path) = Split(key);
        try
        {
            using var k = hive.OpenSubKey(path);
            return k?.GetValue(value) as byte[];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    public void WriteApproval(string key, string value, byte[]? bytes)
    {
        var (hive, path) = Split(key);
        try
        {
            using var k = hive.CreateSubKey(path, writable: true);
            if (bytes is null) k.DeleteValue(value, throwOnMissingValue: false);
            else k.SetValue(value, bytes, RegistryValueKind.Binary);
        }
        catch (System.Security.SecurityException e) { throw new UnauthorizedAccessException(e.Message, e); }
    }

    public long? RunningBytes(string? exePath)
    {
        if (exePath is null) return null;
        var name = Path.GetFileNameWithoutExtension(exePath);
        long total = 0;
        var any = false;
        foreach (var p in Process.GetProcessesByName(name))
            using (p)
            {
                try { total += p.WorkingSet64; any = true; }
                catch (InvalidOperationException) { }
            }
        return any ? total : null;
    }
}

/// <summary>Demo mode: a typical gaming-and-creative PC's start-up list, changed in memory only.</summary>
internal sealed class SampleStartupApps : IStartupApps
{
    private readonly Dictionary<string, byte[]?> _approval = [];
    private static readonly StartupEntry[] Entries =
    [
        E("Steam", @"C:\Program Files (x86)\Steam\steam.exe", "Steam · Valve Corporation", StartupScope.CurrentUser, "HKCU", "Run"),
        E("Discord", @"C:\Users\you\AppData\Local\Discord\Update.exe", "Discord · Discord Inc.", StartupScope.CurrentUser, "HKCU", "Run"),
        E("Spotify", @"C:\Users\you\AppData\Roaming\Spotify\Spotify.exe", "Spotify · Spotify Ltd", StartupScope.CurrentUser, "HKCU", "Run"),
        E("EpicGamesLauncher", @"C:\Program Files (x86)\Epic Games\Launcher\Portal\Binaries\Win64\EpicGamesLauncher.exe", "Epic Games Launcher · Epic Games, Inc.", StartupScope.CurrentUser, "HKCU", "Run"),
        E("OneDrive", @"C:\Program Files\Microsoft OneDrive\OneDrive.exe", "Microsoft OneDrive · Microsoft Corporation", StartupScope.CurrentUser, "HKCU", "Run"),
        E("Noctera", @"C:\Users\you\AppData\Local\Programs\Noctera\Noctera.exe", "Noctera", StartupScope.CurrentUser, "HKCU", "Run"),
        E("Adobe Creative Cloud", @"C:\Program Files\Adobe\Adobe Creative Cloud\ACC\Creative Cloud.exe", "Creative Cloud · Adobe Inc.", StartupScope.AllUsers, "HKLM", "Run32"),
        E("SecurityHealth", @"C:\Windows\System32\SecurityHealthSystray.exe", "Windows Security notification icon · Microsoft Corporation", StartupScope.AllUsers, "HKLM", "Run"),
        E("RtkAudUService", @"C:\Windows\System32\RtkAudUService64.exe", "Realtek HD Audio Universal Service · Realtek Semiconductor", StartupScope.AllUsers, "HKLM", "Run"),
    ];

    private static StartupEntry E(string name, string exe, string description, StartupScope scope, string hive, string sub) => new()
    {
        Id = $"{hive}:{sub}:{name}", Name = name, ExePath = exe, Command = $"\"{exe}\"", Description = description, Scope = scope,
        ApprovalKey = $@"{hive}\{StartupApproval.Root}\{sub}", ApprovalValue = name,
    };

    public IReadOnlyList<StartupEntry> List() =>
        Entries.Select(e => e with { Enabled = StartupApproval.IsEnabled(ReadApproval(e.ApprovalKey, e.ApprovalValue)) }).ToList();

    public byte[]? ReadApproval(string key, string value) => _approval.GetValueOrDefault(key + "|" + value);

    public void WriteApproval(string key, string value, byte[]? bytes)
    {
        if (key.StartsWith("HKLM")) throw new UnauthorizedAccessException("Needs administrator rights.");
        _approval[key + "|" + value] = bytes;
    }

    public long? RunningBytes(string? exePath) => Path.GetFileName(exePath ?? "") switch
    {
        "steam.exe" => 412_000_000, "Update.exe" => 280_000_000, "Spotify.exe" => 236_000_000, "OneDrive.exe" => 118_000_000,
        "Noctera.exe" => 96_000_000, "Creative Cloud.exe" => 190_000_000, "EpicGamesLauncher.exe" => 164_000_000, _ => null,
    };
}

/// <summary>Turning a start-up app on or off, as a restore point that Restore points can undo.</summary>
internal sealed class StartupAppFix(IStartupApps apps) : IFixHandler
{
    public const string ActionName = "startup-app";
    public string Action => ActionName;

    public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
        throw new NotSupportedException("Start-up apps are changed from their own page.");

    public static RestorePoint Change(IStartupApps apps, StartupEntry entry, bool on)
    {
        var before = apps.ReadApproval(entry.ApprovalKey, entry.ApprovalValue);
        apps.WriteApproval(entry.ApprovalKey, entry.ApprovalValue, on ? StartupApproval.On() : StartupApproval.Off(DateTime.UtcNow));
        return new RestorePoint
        {
            Action = ActionName,
            Title = $"Start-up app: {entry.Name}",
            Change = on ? "Starts with Windows again" : "No longer starts with Windows",
            Previous = new Dictionary<string, string>
            {
                ["key"] = entry.ApprovalKey,
                ["value"] = entry.ApprovalValue,
                ["bytes"] = before is null ? "" : Convert.ToBase64String(before),
            },
        };
    }

    public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
    {
        var bytes = point.Previous["bytes"];
        apps.WriteApproval(point.Previous["key"], point.Previous["value"], bytes.Length == 0 ? null : Convert.FromBase64String(bytes));
        return Task.CompletedTask;
    }
}

internal static class Shortcut
{
    /// <summary>Where a .lnk points, or null if it cannot be read.</summary>
    public static string? Target(string lnk)
    {
        try
        {
            var shellType = Type.GetTypeFromProgID("WScript.Shell");
            if (shellType is null) return null;
            dynamic shell = Activator.CreateInstance(shellType)!;
            var target = (string)shell.CreateShortcut(lnk).TargetPath;
            return string.IsNullOrEmpty(target) ? null : target;
        }
        catch (Exception) { return null; } // a broken shortcut is just skipped
    }
}
