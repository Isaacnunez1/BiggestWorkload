using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text.Json;
using Noctera.Core.Sensors;

namespace Noctera.App.Platform;

public enum FpsAccess
{
    /// <summary>PresentMon.exe is not next to Noctera.exe (a developer build).</summary>
    Missing,
    /// <summary>Never turned on.</summary>
    Off,
    /// <summary>Turned on; Windows applies it at the next sign-in.</summary>
    SignOutNeeded,
    Ready,
}

/// <summary>
/// Frame rates come from Intel's PresentMon, which reads Windows' own graphics events (ETW). Windows lets only
/// administrators and members of the built-in "Performance Log Users" group read them. Turning measurement on adds
/// this Windows account to that group, once, behind one administrator prompt; Windows applies it at the next sign-in.
/// </summary>
public interface IFpsAccess
{
    FpsAccess Status { get; }
    /// <summary>Shows Windows' administrator prompt. Returns null on success, otherwise a sentence to show.</summary>
    string? TurnOn();
    string? TurnOff();
    /// <summary>Starts measuring a game. Null when it can't.</summary>
    IFpsMeter? Start(int pid);
}

public interface IFpsMeter : IDisposable
{
    /// <summary>What's been measured so far. Null until there's enough.</summary>
    FrameStats? Stats { get; }
    /// <summary>The frame rate right now, for the overlay.</summary>
    double? CurrentFps { get; }
    /// <summary>Set when PresentMon could not start or stopped, in plain words.</summary>
    string? Problem { get; }
    /// <summary>PresentMon is no longer running (it failed, or was stopped), so nothing more will arrive.</summary>
    bool Stopped { get; }
}

internal sealed class WindowsFpsAccess : IFpsAccess
{
    private static readonly SecurityIdentifier PerfLogUsers = new("S-1-5-32-559");
    private static readonly SecurityIdentifier Admins = new(WellKnownSidType.BuiltinAdministratorsSid, null);
    private readonly string _stateFile = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "frame-rates.json");

    public static string Tool => Path.Combine(AppContext.BaseDirectory, "PresentMon.exe");

    private sealed record State(bool TurnedOn);

    private bool TurnedOn
    {
        get
        {
            try { return File.Exists(_stateFile) && JsonSerializer.Deserialize<State>(File.ReadAllText(_stateFile))?.TurnedOn == true; }
            catch (Exception e) when (e is JsonException or IOException) { return false; }
        }
        set
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
            File.WriteAllText(_stateFile, JsonSerializer.Serialize(new State(value)));
        }
    }

    /// <summary>Whether this sign-in already carries the rights (the group, or running as administrator).</summary>
    private static bool HasRights()
    {
        using var id = WindowsIdentity.GetCurrent();
        var p = new WindowsPrincipal(id);
        return p.IsInRole(PerfLogUsers) || p.IsInRole(Admins);
    }

    public FpsAccess Status
    {
        get
        {
            if (!File.Exists(Tool)) return FpsAccess.Missing;
            if (HasRights()) return FpsAccess.Ready;
            return TurnedOn ? FpsAccess.SignOutNeeded : FpsAccess.Off;
        }
    }

    public string? TurnOn()
    {
        if (HasRights()) { TurnedOn = true; return null; }
        var problem = Group("/add");
        if (problem is null) TurnedOn = true;
        return problem;
    }

    public string? TurnOff()
    {
        var problem = Group("/delete");
        if (problem is null) TurnedOn = false;
        return problem;
    }

    /// <summary>Runs "net localgroup [Performance Log Users] [this account] /add" (or /delete) as administrator.</summary>
    private static string? Group(string verb)
    {
        try
        {
            // The group's name is translated on non-English Windows; its SID is not.
            var group = ((NTAccount)PerfLogUsers.Translate(typeof(NTAccount))).Value.Split('\\').Last();
            using var id = WindowsIdentity.GetCurrent();
            var net = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "net.exe");
            using var p = Process.Start(new ProcessStartInfo(net, $"localgroup \"{group}\" \"{id.Name}\" {verb}")
            {
                UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden,
            });
            if (p is null) return "Windows didn't start the change.";
            if (!p.WaitForExit(30000)) return "Windows took too long to make the change.";
            // 2 is also what net returns for "already a member" / "not a member": the result we wanted either way.
            return p.ExitCode is 0 or 2 ? null : $"Windows couldn't make the change (code {p.ExitCode}).";
        }
        catch (Win32Exception e) when (e.NativeErrorCode == 1223) { return "Nothing changed: the administrator prompt was cancelled."; }
        catch (Exception e) when (e is Win32Exception or IdentityNotMappedException or SystemException) { return "Windows couldn't make the change: " + e.Message; }
    }

    public IFpsMeter? Start(int pid) => Status == FpsAccess.Ready ? new PresentMonMeter(pid) : null;
}

/// <summary>Runs PresentMon for one game process and reads its frames as they arrive.</summary>
internal sealed class PresentMonMeter : IFpsMeter
{
    private const string Session = "NocteraFrameRate";
    private readonly Process? _process;
    private readonly PresentMonReader _reader = new();
    private readonly object _lock = new();
    private string? _problem;
    private int _logged;

    /// <summary>What PresentMon said on its error output in the latest game, for when the overlay shows no frame rate.</summary>
    public static string Log => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "frame-rate-tool.log");

    public PresentMonMeter(int pid)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Log)!);
            File.WriteAllText(Log, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} measuring process {pid}{Environment.NewLine}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        try
        {
            // No keyboard or mouse tracking, no GPU timing: frames only, for the least overhead.
            _process = Process.Start(new ProcessStartInfo(WindowsFpsAccess.Tool,
                $"--process_id {pid} --output_stdout --no_console_stats --no_track_input --no_track_gpu " +
                $"--session_name {Session} --stop_existing_session --terminate_on_proc_exit")
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true,
            });
            if (_process is null) { _problem = "The frame-rate tool didn't start."; return; }
            _process.OutputDataReceived += (_, e) => { if (e.Data is { } line) lock (_lock) _reader.Line(line); };
            _process.ErrorDataReceived += (_, e) =>
            {
                if (e.Data is not { } line || line.Length == 0) return;
                lock (_lock)
                    if (_logged++ < 200)
                        try { File.AppendAllText(Log, line + Environment.NewLine); }
                        catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
                if (line.Contains("access denied", StringComparison.OrdinalIgnoreCase)
                    || line.Contains("Performance Log Users", StringComparison.OrdinalIgnoreCase))
                    _problem = "Windows refused frame-rate measurement. Sign out and back in once after turning it on.";
                else if (line.StartsWith("error", StringComparison.OrdinalIgnoreCase))
                    _problem ??= "The frame-rate tool couldn't read this game.";
            };
            _process.BeginOutputReadLine();
            _process.BeginErrorReadLine();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            _problem = "The frame-rate tool didn't start: " + e.Message;
        }
    }

    public FrameStats? Stats { get { lock (_lock) return _reader.Build(); } }
    public double? CurrentFps { get { lock (_lock) return _reader.CurrentFps; } }
    public string? Problem => _problem ?? (Stopped && CurrentFps is null ? "The frame-rate tool stopped before any frames arrived." : null);

    public bool Stopped
    {
        get
        {
            try { return _process is null || _process.HasExited; }
            catch (InvalidOperationException) { return true; }
        }
    }

    public void Dispose()
    {
        if (_process is null) return;
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill();
                _process.WaitForExit(3000);
                // Killing PresentMon leaves Windows' trace session open; this closes it.
                using var stop = Process.Start(new ProcessStartInfo(WindowsFpsAccess.Tool, $"--session_name {Session} --terminate_existing_session")
                {
                    UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                });
                stop?.WaitForExit(5000);
            }
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException) { }
        _process.Dispose();
    }
}

/// <summary>Demo mode: measurement is on, and nothing runs.</summary>
internal sealed class DemoFpsAccess : IFpsAccess
{
    private FpsAccess _status = FpsAccess.Off;
    public FpsAccess Status => _status;
    public string? TurnOn() { _status = FpsAccess.SignOutNeeded; return null; }
    public string? TurnOff() { _status = FpsAccess.Off; return null; }
    public IFpsMeter? Start(int pid) => null;
}
