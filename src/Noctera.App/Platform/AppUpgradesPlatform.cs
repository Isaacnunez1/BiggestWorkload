using System.Diagnostics;
using System.IO;
using System.Text;
using Noctera.Core.Updates;

namespace Noctera.App.Platform;

/// <summary>
/// App updates through winget, the package manager built into Windows 10 and 11 (App Installer). Each app updates
/// from its publisher's own installer, quietly; Windows still asks first when an installer needs administrator rights.
/// </summary>
public sealed class WingetAppUpgrades : IAppUpgrades
{
    private static string? Find()
    {
        var local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "WindowsApps", "winget.exe");
        if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            try { var p = Path.Combine(dir.Trim(), "winget.exe"); if (File.Exists(p)) return p; }
            catch (ArgumentException) { }
        }
        return null;
    }

    public async Task<AppUpgradeList> ListAsync(CancellationToken cancel = default)
    {
        if (Find() is not { } winget) return AppUpgradeList.Missing;
        var (code, output) = await RunAsync(winget, "upgrade --accept-source-agreements --disable-interactivity", TimeSpan.FromMinutes(3), cancel);
        if (code is null) return new([], Error: "Windows took too long to answer. Try again in a moment.");
        var apps = WingetTable.Parse(output);
        if (apps.Count == 0 && code != 0 && WingetExit.Explain(code.Value) is { Ok: false } r && !output.Contains("No available upgrade", StringComparison.OrdinalIgnoreCase))
            return new([], Error: "Couldn't check for app updates: " + r.Message);
        return new(apps);
    }

    public async Task<AppUpgradeResult> UpgradeAsync(AppUpgrade app, CancellationToken cancel = default)
    {
        if (Find() is not { } winget) return new(false, "winget isn't on this PC.");
        var target = app.IdShortened ? $"--id \"{app.IdQuery}\"" : $"--id \"{app.Id}\" --exact";
        var source = app.Source is { Length: > 0 } s ? $" --source \"{s}\"" : "";
        var (code, _) = await RunAsync(winget,
            $"upgrade {target}{source} --silent --accept-package-agreements --accept-source-agreements --disable-interactivity",
            TimeSpan.FromMinutes(20), cancel);
        return code is { } c ? WingetExit.Explain(c) : new(false, "It took longer than 20 minutes, so Afina stopped waiting. It may still finish.");
    }

    private static async Task<(int? Code, string Output)> RunAsync(string exe, string args, TimeSpan limit, CancellationToken cancel)
    {
        var start = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        try
        {
            using var p = Process.Start(start);
            if (p is null) return (null, "");
            var read = p.StandardOutput.ReadToEndAsync(cancel);
            _ = p.StandardError.ReadToEndAsync(cancel);
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancel);
            timeout.CancelAfter(limit);
            try { await p.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { return (null, ""); }
            return (p.ExitCode, await read);
        }
        catch (System.ComponentModel.Win32Exception) { return (null, ""); }
    }
}

/// <summary>Sample apps for the demo: one is open, to show how a failed update reads.</summary>
public sealed class DemoAppUpgrades : IAppUpgrades
{
    private readonly HashSet<string> _done = [];

    private static readonly AppUpgrade[] Apps =
    [
        new("Discord", "Discord.Discord", "1.0.9163", "1.0.9175", "winget"),
        new("Google Chrome", "Google.Chrome", "126.0.6478.127", "127.0.6533.89", "winget"),
        new("Steam", "Valve.Steam", "2.10.91.91", "2.10.91.92", "winget"),
        new("7-Zip 23.01 (x64)", "7zip.7zip", "23.01", "24.07", "winget"),
        new("VLC media player", "VideoLAN.VLC", "3.0.20", "3.0.21", "winget"),
    ];

    public async Task<AppUpgradeList> ListAsync(CancellationToken cancel = default)
    {
        await Task.Delay(900, cancel);
        return new(Apps.Where(a => !_done.Contains(a.Id)).ToList());
    }

    public async Task<AppUpgradeResult> UpgradeAsync(AppUpgrade app, CancellationToken cancel = default)
    {
        await Task.Delay(500, cancel);
        if (app.Id == "Discord.Discord") return WingetExit.Explain(WingetExit.PackageInUse);
        _done.Add(app.Id);
        return WingetExit.Explain(0);
    }
}
