using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Management;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Noctera.Core.Drivers;
using Noctera.Core.Doctor;

namespace Noctera.App.Platform;

/// <summary>What NVIDIA has for this card compared with what's installed.</summary>
public sealed record NvidiaCheck(string? Installed, NvidiaRelease? Latest, string? Problem)
{
    public bool UpdateAvailable => Latest is not null && NvidiaCatalog.IsNewer(Latest.Version, Installed);
}

public sealed record NvidiaInstallResult(bool Ok, string Message, string? NowInstalled = null);

/// <summary>
/// NVIDIA graphics drivers straight from NVIDIA: finds this card in NVIDIA's catalog, compares the newest Game Ready
/// (or Studio) driver with the installed one, and installs it with one administrator prompt, after a restore point.
/// </summary>
public interface INvidiaDrivers
{
    /// <param name="isLaptop">This PC is a laptop: its card takes NVIDIA's notebook driver even when its name doesn't say "Laptop".</param>
    Task<NvidiaCheck> CheckAsync(string gpuName, string? installed, bool studio, bool isLaptop = false, CancellationToken ct = default);
    /// <param name="stage">What the installation is doing, with the time so far, every few seconds while NVIDIA's installer runs.</param>
    Task<NvidiaInstallResult> InstallAsync(NvidiaRelease release, IProgress<double>? progress, IProgress<string>? stage = null, CancellationToken ct = default);
}

public sealed class WindowsNvidiaDrivers : INvidiaDrivers
{
    private static readonly HttpClient Http = CreateClient();
    private static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");
    private static string CatalogFile => Path.Combine(Folder, "nvidia-catalog.xml");
    private static string SeriesFile => Path.Combine(Folder, "nvidia-series.xml");

    private static HttpClient CreateClient()
    {
        var h = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Noctera");
        return h;
    }

    private static async Task<IReadOnlyList<NvidiaProduct>> CatalogAsync(bool fresh, CancellationToken ct) =>
        NvidiaCatalog.ParseLookup(await CachedAsync(NvidiaCatalog.LookupUrl, CatalogFile, fresh, ct));

    /// <summary>Which series are for laptops. Without it (NVIDIA didn't answer), names alone decide.</summary>
    private static async Task<IReadOnlySet<int>?> NotebookSeriesAsync(bool fresh, CancellationToken ct)
    {
        try { return NvidiaCatalog.NotebookSeries(await CachedAsync(NvidiaCatalog.SeriesUrl, SeriesFile, fresh, ct)); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or System.Xml.XmlException or IOException) { return null; }
    }

    /// <summary>
    /// One of NVIDIA's lists, kept a week: NVIDIA adds cards a few times a year, so a copy a week old is fine,
    /// unless the card isn't in it (then <paramref name="fresh"/>).
    /// </summary>
    private static async Task<string> CachedAsync(string url, string file, bool fresh, CancellationToken ct)
    {
        if (!fresh && File.Exists(file) && DateTime.UtcNow - File.GetLastWriteTimeUtc(file) < TimeSpan.FromDays(7))
        {
            var cached = await File.ReadAllTextAsync(file, ct);
            try { if (NvidiaCatalog.ParseLookup(cached).Count > 0) return cached; }
            catch (System.Xml.XmlException) { }
        }
        var xml = await Http.GetStringAsync(url, ct);
        if (NvidiaCatalog.ParseLookup(xml).Count > 0)
        {
            Directory.CreateDirectory(Folder);
            await File.WriteAllTextAsync(file, xml, ct);
        }
        return xml;
    }

    public async Task<NvidiaCheck> CheckAsync(string gpuName, string? installed, bool studio, bool isLaptop = false, CancellationToken ct = default)
    {
        try
        {
            var notebooks = await NotebookSeriesAsync(false, ct);
            var product = NvidiaCatalog.Match(await CatalogAsync(false, ct), gpuName, isLaptop, notebooks)
                          ?? NvidiaCatalog.Match(await CatalogAsync(true, ct), gpuName, isLaptop, await NotebookSeriesAsync(true, ct) ?? notebooks);
            if (product is null) return new(installed, null, $"NVIDIA's catalog doesn't list a card called {gpuName}.");
            var json = await Http.GetStringAsync(NvidiaCatalog.DriverUrl(product, NvidiaCatalog.OsId(Environment.OSVersion.Version.Build), studio), ct);
            var latest = NvidiaCatalog.ParseDriver(json, studio);
            return latest is null
                ? new(installed, null, "NVIDIA's driver service had no driver for this card and Windows version.")
                : new(installed, latest, null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException or System.Xml.XmlException or IOException)
        {
            return new(installed, null, "NVIDIA's driver service didn't answer. Check the internet connection and try again.");
        }
    }

    public async Task<NvidiaInstallResult> InstallAsync(NvidiaRelease release, IProgress<double>? progress, IProgress<string>? stage = null, CancellationToken ct = default)
    {
        if (!NvidiaCatalog.IsTrustedDownload(release.Url))
            return new(false, "The download address isn't one of NVIDIA's own servers, so Noctera won't use it.");
        var dir = Path.Combine(Folder, "Drivers");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, Path.GetFileName(new Uri(release.Url).AbsolutePath));
        try
        {
            await DownloadAsync(release.Url, file, progress, ct);
            if (!SignedByNvidia(file))
            {
                File.Delete(file);
                return new(false, "The downloaded driver isn't signed by NVIDIA, so it was deleted and nothing was installed.");
            }
            var result = Path.Combine(Path.GetTempPath(), $"Noctera-nvidia-{Guid.NewGuid():N}.json");
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Noctera's own file wasn't found.");
            using var p = Process.Start(new ProcessStartInfo(exe, $"--install-nvidia \"{file}\" --version {release.Version} --result \"{result}\"")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) return new(false, "Windows didn't start the installation.");
            // The helper notes each stage in a file beside the result; show it with the time so far, so a long install doesn't look stuck.
            var started = DateTime.UtcNow;
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(30));
            var exited = p.WaitForExitAsync(limit.Token);
            while (!exited.IsCompleted)
            {
                await Task.WhenAny(exited, Task.Delay(2000, ct));
                if (exited.IsCompleted) break;
                string? now = null;
                try { if (File.Exists(result + ".stage")) now = (await File.ReadAllTextAsync(result + ".stage", ct)).Trim(); }
                catch (IOException) { }
                var minutes = (int)(DateTime.UtcNow - started).TotalMinutes;
                if (now is { Length: > 0 }) stage?.Report(minutes < 1 ? now : $"{now} Time so far: {minutes} min.");
            }
            await exited;
            try { File.Delete(result + ".stage"); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            var outcome = File.Exists(result)
                ? JsonSerializer.Deserialize<NvidiaInstallResult>(await File.ReadAllTextAsync(result, ct)) ?? new(false, "The installation ended without a result.")
                : new(false, "The installation ended without a result.");
            try { File.Delete(result); } catch (IOException) { }
            if (outcome.Ok) try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            return outcome;
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return new(false, "Nothing changed: the administrator prompt was cancelled. The download is kept, so trying again starts straight away."); }
        catch (OperationCanceledException) { return new(false, "Stopped. Nothing was installed."); }
        catch (Exception e) when (e is HttpRequestException or IOException or UnauthorizedAccessException or Win32Exception or InvalidOperationException)
        {
            return new(false, "The driver couldn't be downloaded or installed: " + e.Message);
        }
    }

    /// <summary>Downloads to a .part file first; a finished file of the right size is reused.</summary>
    private static async Task DownloadAsync(string url, string file, IProgress<double>? progress, CancellationToken ct)
    {
        using var response = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        var total = response.Content.Headers.ContentLength;
        if (File.Exists(file) && total is { } t && new FileInfo(file).Length == t) { progress?.Report(1); return; }
        var part = file + ".part";
        await using (var source = await response.Content.ReadAsStreamAsync(ct))
        await using (var target = File.Create(part))
        {
            var buffer = new byte[1 << 16];
            long done = 0;
            int read;
            var last = DateTime.MinValue;
            while ((read = await source.ReadAsync(buffer, ct)) > 0)
            {
                await target.WriteAsync(buffer.AsMemory(0, read), ct);
                done += read;
                if (total is > 0 && DateTime.UtcNow - last > TimeSpan.FromMilliseconds(250)) { last = DateTime.UtcNow; progress?.Report((double)done / total.Value); }
            }
        }
        File.Move(part, file, overwrite: true);
        progress?.Report(1);
    }

    /// <summary>Windows trusts the file's signature, and the signer is NVIDIA.</summary>
    internal static bool SignedByNvidia(string file)
    {
        try
        {
            if (!WinTrust.Verify(file)) return false;
#pragma warning disable SYSLIB0057
            using var cert = new X509Certificate2(X509Certificate.CreateFromSignedFile(file));
#pragma warning restore SYSLIB0057
            return cert.Subject.Contains("NVIDIA Corporation", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is System.Security.Cryptography.CryptographicException or IOException) { return false; }
    }

    /// <summary>
    /// "Noctera.exe --install-nvidia file --version 566.36 --result file", run as administrator: checks the signature
    /// again, makes a system restore point, runs NVIDIA's installer quietly (driver only, no restart), and checks which
    /// driver Windows reports afterwards.
    /// </summary>
    public static int RunInstaller(string[] args)
    {
        var file = WindowsDriverUpdates.Arg(args, "--install-nvidia");
        var version = WindowsDriverUpdates.Arg(args, "--version");
        var resultFile = WindowsDriverUpdates.Arg(args, "--result");
        NvidiaInstallResult outcome;
        if (file is null || !File.Exists(file) || !SignedByNvidia(file))
            outcome = new(false, "The driver file is missing or not signed by NVIDIA. Nothing was installed.");
        else
        {
            var stageFile = resultFile is null ? null : resultFile + ".stage";
            void Stage(string text)
            {
                Log(text);
                if (stageFile is null) return;
                try { File.WriteAllText(stageFile, text); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
            Log($"Installing NVIDIA driver {version} from {file}");
            Stage("Making a restore point first…");
            var restore = WindowsDriverUpdates.MakeRestorePoint("Noctera: NVIDIA driver " + version);
            Log(restore ? "Restore point made." : "No restore point (Windows refused or made one recently).");
            try
            {
                Stage("NVIDIA's installer is unpacking and installing the driver. It usually takes 5 to 10 minutes, and the screen goes black a few times while the driver switches.");
                // -s: quiet, the same choices as Express. -noreboot: Windows asks for a restart only if it needs one.
                // Going to an older driver (a newer Game Ready to the newest Studio) is a clean install, so nothing of the newer one is left mixed in.
                var before = InstalledRelease();
                var clean = before is not null && version is not null && NvidiaCatalog.IsNewer(before, version);
                Log($"Installed before: {before ?? "unknown"}.{(clean ? " Older driver: clean install." : "")}");
                using var p = Process.Start(new ProcessStartInfo(file, clean ? "-s -noreboot -clean" : "-s -noreboot") { UseShellExecute = false, CreateNoWindow = true });
                if (p is null) outcome = new(false, "NVIDIA's installer didn't start.");
                else
                {
                    var deadline = DateTime.UtcNow.AddMinutes(25);
                    var switched = false;
                    while (!p.WaitForExit(5000) && DateTime.UtcNow < deadline)
                        if (!switched && version is not null && InstalledRelease() == version)
                        {
                            switched = true;
                            Stage("The new driver is in. NVIDIA's installer is finishing up.");
                        }
                    Log(p.HasExited ? $"NVIDIA's installer exited with code {p.ExitCode}." : "NVIDIA's installer was still running after 25 minutes.");
                    var now = InstalledRelease();
                    var ok = version is not null && now == version;
                    var restoreText = restore ? " A restore point was made first." : "";
                    outcome = ok
                        ? new(true, $"NVIDIA driver {version} is installed.{restoreText} If anything looks wrong, Settings › System › Recovery › System Restore goes back.", now)
                        : p.HasExited && p.ExitCode == 0
                        ? new(true, $"NVIDIA's installer finished. Windows still reports {now ?? "the old driver"}: restart the PC to finish.{restoreText}", now)
                        : new(false, $"NVIDIA's installer stopped (code {(p.HasExited ? p.ExitCode : -1)}). Windows reports driver {now ?? "unknown"}.{restoreText}", now);
                }
            }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException)
            {
                outcome = new(false, "NVIDIA's installer couldn't run: " + e.Message);
            }
        }
        Log("Result: " + outcome.Message);
        if (resultFile is not null) File.WriteAllText(resultFile, JsonSerializer.Serialize(outcome));
        return outcome.Ok ? 0 : 1;
    }

    /// <summary>Each install's steps, in %LocalAppData%\Noctera\nvidia-install.log, so a slow or failed one can be looked into.</summary>
    private static void Log(string line)
    {
        try { File.AppendAllText(Path.Combine(Folder, "nvidia-install.log"), $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {line}{Environment.NewLine}"); }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>The NVIDIA driver Windows reports now, as NVIDIA numbers it (560.94).</summary>
    internal static string? InstalledRelease()
    {
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Name, DriverVersion FROM Win32_VideoController");
            foreach (var o in s.Get())
                using (o)
                    if (o["Name"]?.ToString()?.Contains("NVIDIA", StringComparison.OrdinalIgnoreCase) == true)
                        return NvidiaDriver.Release(o["DriverVersion"]?.ToString());
        }
        catch (Exception e) when (e is ManagementException or COMException) { }
        return null;
    }

    /// <summary>
    /// "Noctera.exe --nvidia-check "GeForce RTX 4070" --result file": CI asks NVIDIA's service for real, so a change on
    /// NVIDIA's side shows up in the build log rather than on someone's PC.
    /// </summary>
    public static int RunCheck(string[] args) =>
        // Off the UI thread: waiting on async work from it would block the very thread that work needs to finish.
        Task.Run(() => Check(args)).GetAwaiter().GetResult();

    private static async Task<int> Check(string[] args)
    {
        var name = WindowsDriverUpdates.Arg(args, "--nvidia-check") ?? "GeForce RTX 4070";
        var resultFile = WindowsDriverUpdates.Arg(args, "--result");
        // "--laptop": the card is in a laptop, so the answer must be NVIDIA's notebook driver.
        var laptop = args.Any(a => a.Equals("--laptop", StringComparison.OrdinalIgnoreCase))
                     || name.Contains("laptop", StringComparison.OrdinalIgnoreCase) || name.Contains("max-q", StringComparison.OrdinalIgnoreCase);
        var lines = new List<string>();
        foreach (var studio in new[] { false, true })
        {
            var c = await new WindowsNvidiaDrivers().CheckAsync(name, "100.00", studio, laptop);
            var right = c.Latest is not { } x || x.Url.Contains("notebook", StringComparison.OrdinalIgnoreCase) == laptop;
            lines.Add($"{name}{(laptop ? " (laptop)" : "")} {(studio ? "Studio" : "Game Ready")}: " + (c.Latest is { } l ? $"{l.Title} · {l.Released} · {l.Size} · {l.Url} · trusted={NvidiaCatalog.IsTrustedDownload(l.Url) && right}" : "none: " + c.Problem));
        }
        // "--download": fetch the Game Ready installer and check NVIDIA's signature the way an install does.
        var signed = true;
        if (args.Any(a => a.Equals("--download", StringComparison.OrdinalIgnoreCase)))
        {
            var c = await new WindowsNvidiaDrivers().CheckAsync(name, "100.00", false, laptop);
            if (c.Latest is { } l && NvidiaCatalog.IsTrustedDownload(l.Url))
            {
                var file = Path.Combine(Path.GetTempPath(), Path.GetFileName(new Uri(l.Url).AbsolutePath));
                try
                {
                    await DownloadAsync(l.Url, file, null, CancellationToken.None);
                    signed = SignedByNvidia(file);
                    lines.Add($"Downloaded {new System.IO.FileInfo(file).Length / 1_048_576} MB · WinVerifyTrust={WinTrust.Verify(file)} · signed by NVIDIA={signed}");
                }
                catch (Exception e) when (e is HttpRequestException or IOException) { signed = false; lines.Add("Download failed: " + e.Message); }
                finally { try { File.Delete(file); } catch (IOException) { } }
            }
        }
        if (resultFile is not null) File.WriteAllLines(resultFile, lines);
        return lines.Take(2).All(l => l.Contains("trusted=True")) && signed ? 0 : 1;
    }
}

/// <summary>WinVerifyTrust: whether Windows trusts a file's Authenticode signature (chain, expiry, revocation from cache).</summary>
internal static class WinTrust
{
    private static readonly Guid Action = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE"); // WINTRUST_ACTION_GENERIC_VERIFY_V2

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct FileInfo
    {
        public uint cbStruct;
        public string pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Data
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData, pSIPClientData;
        public uint dwUIChoice, fdwRevocationChecks, dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData, pwszURLReference;
        public uint dwProvFlags, dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, [MarshalAs(UnmanagedType.LPStruct)] Guid action, ref Data data);

    public static bool Verify(string path)
    {
        var info = new FileInfo { cbStruct = (uint)Marshal.SizeOf<FileInfo>(), pcwszFilePath = path };
        var pInfo = Marshal.AllocHGlobal(Marshal.SizeOf<FileInfo>());
        try
        {
            Marshal.StructureToPtr(info, pInfo, false);
            var data = new Data
            {
                cbStruct = (uint)Marshal.SizeOf<Data>(),
                dwUIChoice = 2,          // WTD_UI_NONE
                fdwRevocationChecks = 0, // WTD_REVOKE_NONE
                dwUnionChoice = 1,       // WTD_CHOICE_FILE
                pFile = pInfo,
                dwProvFlags = 0x1000,    // WTD_CACHE_ONLY_URL_RETRIEVAL
            };
            return WinVerifyTrust(IntPtr.Zero, Action, ref data) == 0;
        }
        finally
        {
            Marshal.DestroyStructure<FileInfo>(pInfo);
            Marshal.FreeHGlobal(pInfo);
        }
    }
}

/// <summary>Demo mode: a newer Game Ready driver for the sample RTX 4070, installed after a short wait.</summary>
public sealed class DemoNvidiaDrivers : INvidiaDrivers
{
    private string? _installed;

    public async Task<NvidiaCheck> CheckAsync(string gpuName, string? installed, bool studio, bool isLaptop = false, CancellationToken ct = default)
    {
        await Task.Delay(800, ct);
        var latest = new NvidiaRelease(studio ? "572.70" : "572.83", studio ? "NVIDIA Studio Driver" : "GeForce Game Ready Driver",
            "https://us.download.nvidia.com/Windows/572.83/572.83-desktop-win10-win11-64bit-international-dch-whql.exe", "Tue Mar 18, 2025", "862.42 MB", studio);
        return new(_installed ?? installed, latest, null);
    }

    public async Task<NvidiaInstallResult> InstallAsync(NvidiaRelease release, IProgress<double>? progress, IProgress<string>? stage = null, CancellationToken ct = default)
    {
        for (var i = 1; i <= 10; i++) { await Task.Delay(150, ct); progress?.Report(i / 10.0); }
        stage?.Report("NVIDIA's installer is unpacking and installing the driver. It usually takes 5 to 10 minutes, and the screen goes black a few times while the driver switches. Time so far: 3 min.");
        await Task.Delay(600, ct);
        _installed = release.Version;
        return new(true, $"NVIDIA driver {release.Version} is installed. A restore point was made first. If anything looks wrong, Settings › System › Recovery › System Restore goes back.", release.Version);
    }
}
