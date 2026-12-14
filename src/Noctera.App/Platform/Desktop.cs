using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using Microsoft.Win32;
using Noctera.Core.Updates;

namespace Noctera.App.Platform;

/// <summary>Where Noctera is installed, and starting it with Windows.</summary>
internal static class Install
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string RunValue = "Noctera";

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "Noctera.exe");

    /// <summary>
    /// True when this copy was put there by the installer: Program Files\Noctera, or AppData\Local\Programs\Noctera
    /// for copies installed before Noctera ran with administrator rights.
    /// </summary>
    public static bool IsInstalled => IsInProgramFiles || ExePath.StartsWith(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "Noctera") + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    /// <summary>In Program Files, which only administrators can change: the only copy the administrator task starts.</summary>
    public static bool IsInProgramFiles => ExePath.StartsWith(
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Noctera") + Path.DirectorySeparatorChar,
        StringComparison.OrdinalIgnoreCase);

    public static bool StartsWithWindows
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(RunValue) is string;
        }
        set
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey);
            if (value) key.SetValue(RunValue, $"\"{ExePath}\" --background");
            else key.DeleteValue(RunValue, throwOnMissingValue: false);
        }
    }
}

/// <summary>Only one Noctera runs at a time; opening it again brings the running one to the front.</summary>
internal sealed class SingleInstance : IDisposable
{
    // The installer looks for this name to close Noctera before updating it.
    public const string MutexName = "NocteraRunning";
    private const string ShowEventName = "NocteraShowWindow";
    private const string QuitEventName = "NocteraQuit";

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _show;
    private readonly EventWaitHandle _quit;
    private readonly RegisteredWaitHandle _showWait;
    private readonly RegisteredWaitHandle _quitWait;

    private SingleInstance(Mutex mutex, EventWaitHandle show, EventWaitHandle quit, Action onShow, Action onQuit)
    {
        _mutex = mutex;
        _show = show;
        _quit = quit;
        _showWait = ThreadPool.RegisterWaitForSingleObject(show, (_, _) => onShow(), null, Timeout.Infinite, executeOnlyOnce: false);
        _quitWait = ThreadPool.RegisterWaitForSingleObject(quit, (_, _) => onQuit(), null, Timeout.Infinite, executeOnlyOnce: true);
    }

    /// <summary>The single instance, or null after telling the one already running to show itself.</summary>
    public static SingleInstance? Claim(Action onShow, Action onQuit)
    {
        Mutex mutex;
        EventWaitHandle show, quit;
        // A copy running with administrator rights can't be reached from one without them: leave it be.
        try { mutex = new Mutex(false, MutexName); }
        catch (UnauthorizedAccessException) { return null; }
        bool first;
        try { first = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { first = true; } // the last copy was ended abruptly
        try
        {
            show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName);
        }
        catch (UnauthorizedAccessException)
        {
            if (first) mutex.ReleaseMutex();
            mutex.Dispose();
            return null;
        }
        if (first) return new SingleInstance(mutex, show, quit, onShow, onQuit);
        show.Set();
        show.Dispose();
        quit.Dispose();
        mutex.Dispose();
        return null;
    }

    /// <summary>
    /// "Noctera.exe --quit": asks a running copy to close properly (ending any work mode) and waits
    /// up to 20 seconds for it. The installer uses this before updating or uninstalling.
    /// </summary>
    public static void QuitRunning()
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(QuitEventName, out var quit)) return;
            using (quit) quit.Set();
            using var mutex = new Mutex(false, MutexName);
            try { if (mutex.WaitOne(TimeSpan.FromSeconds(20))) mutex.ReleaseMutex(); }
            catch (AbandonedMutexException) { }
        }
        catch (UnauthorizedAccessException) { } // a copy with administrator rights: the installer, itself one, reaches it
    }

    public void Dispose()
    {
        _showWait.Unregister(null);
        _quitWait.Unregister(null);
        _show.Dispose();
        _quit.Dispose();
        try { _mutex.ReleaseMutex(); } catch (ApplicationException) { }
        _mutex.Dispose();
    }
}

/// <summary>Checks the release feed for a newer Noctera, downloads its installer and runs it.</summary>
internal static class Updater
{
    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromMinutes(5),
        DefaultRequestHeaders = { { "User-Agent", "Noctera-updater" }, { "Accept", "application/vnd.github+json" } },
    };

    public static async Task<AvailableUpdate?> CheckAsync(CancellationToken ct = default)
    {
        using var response = await Http.GetAsync(UpdateCheck.LatestReleaseApi, ct);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null; // no release yet
        response.EnsureSuccessStatusCode();
        return UpdateCheck.FromRelease(await response.Content.ReadAsStringAsync(ct), AppInfo.Version);
    }

    /// <summary>Downloads the installer and checks it is exactly the file GitHub lists before it is run.</summary>
    public static async Task<string> DownloadAsync(AvailableUpdate update, IProgress<double>? progress, CancellationToken ct = default)
    {
        var folder = Path.Combine(Path.GetTempPath(), "Noctera-update");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Path.GetFileName(update.InstallerName));

        using (var response = await Http.GetAsync(update.InstallerUrl, HttpCompletionOption.ResponseHeadersRead, ct))
        {
            response.EnsureSuccessStatusCode();
            var total = response.Content.Headers.ContentLength ?? update.Size;
            await using var from = await response.Content.ReadAsStreamAsync(ct);
            await using var to = File.Create(file);
            var buffer = new byte[81920];
            long done = 0;
            int n;
            while ((n = await from.ReadAsync(buffer, ct)) > 0)
            {
                await to.WriteAsync(buffer.AsMemory(0, n), ct);
                done += n;
                if (total > 0) progress?.Report((double)done / total);
            }
        }

        var size = new FileInfo(file).Length;
        if (update.Size > 0 && size != update.Size)
            throw new InvalidDataException("The download was incomplete. Try again.");
        if (update.Sha256 is { } expected)
        {
            await using var s = File.OpenRead(file);
            var actual = Convert.ToHexString(await SHA256.HashDataAsync(s, ct)).ToLowerInvariant();
            if (actual != expected) { File.Delete(file); throw new InvalidDataException("The download did not match the release. It was deleted."); }
        }
        return file;
    }

    /// <summary>
    /// Runs the installer. For an installed copy it runs quietly (a small progress window only),
    /// updates Noctera in place and opens it again; a copy that was never installed gets the full wizard.
    /// </summary>
    /// <param name="unseen">No progress window at all (an automatic update as Noctera starts).</param>
    /// <param name="reopenInTray">Open Noctera again in the tray rather than as a window.</param>
    public static void RunInstaller(string file, bool silent, bool unseen = false, bool reopenInTray = false)
    {
        var start = new ProcessStartInfo(file) { UseShellExecute = true };
        if (silent) foreach (var a in new[] { unseen ? "/VERYSILENT" : "/SILENT", "/SUPPRESSMSGBOXES", "/NORESTART" }) start.ArgumentList.Add(a);
        if (silent && reopenInTray) start.ArgumentList.Add("/REOPEN=background");
        Process.Start(start);
    }
}
