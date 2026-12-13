using System.IO;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>While a game runs, reads the graphics card and processor every few seconds; when it closes, keeps a summary.</summary>
public sealed class GameSessionService : IDisposable
{
    private readonly Func<IHeatSensors> _sensorsFactory;
    private readonly GameSessionStore _store;
    private IHeatSensors? _sensors;
    private GameSessionRecorder? _rec;
    private DateTimeOffset _lastRead;
    private GameThreadMeter? _threads;
    private IFpsMeter? _fps;
    private int _fpsPid;
    private DateTimeOffset _fpsTried;
    private FrameStats? _earlierFrames;   // from an earlier process of the same game (Roblox starts a new one per experience)

    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(2);

    public GameSessionService(Func<IHeatSensors> sensors, GameSessionStore store, IFpsAccess fps, bool demo, FpsHistoryStore fpsHistory)
    {
        Fps = fps;
        _sensorsFactory = sensors;
        _store = store;
        FpsHistory = fpsHistory;
        if (demo && _store.Load().Count == 0)
            _store.Add(new GameSession
            {
                Game = "Roblox", Started = DateTimeOffset.Now.AddHours(-10), Ended = DateTimeOffset.Now.AddHours(-10).AddMinutes(8 * 60 + 47), Readings = 15_800, // long enough to test "8 h 47 min" on narrow cards
                GpuUseAvg = 58, GpuUsePeak = 81, GpuTempAvg = 61, GpuTempPeak = 67, GpuPowerAvg = 142, CpuUseAvg = 21, CpuUsePeak = 38,
                BusiestThreadAvg = 46, BusiestThreadPeak = 71,
                Frames = new FrameStats(178.6, 142.3, 2, 5_647_000, 31_600),
            });
        if (demo && fpsHistory.Load().Count == 0) DemoFpsHistory(fpsHistory);
        // Sessions measured before FPS history existed.
        try { fpsHistory.Add(_store.Load()); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    public IFpsAccess Fps { get; }
    /// <summary>Every measured session, for the long view; game reports keep only the latest.</summary>
    public FpsHistoryStore FpsHistory { get; }

    /// <summary>Demo mode: a month of Roblox and Fortnite, with Fortnite's settings matched halfway through.</summary>
    private static void DemoFpsHistory(FpsHistoryStore store)
    {
        var start = DateTimeOffset.Now.Date.AddDays(-30).AddHours(19);
        var rnd = new Random(7);
        var sessions = new List<GameSession>();
        void Add(string game, int day, double fps, double low, int minutes)
        {
            var at = new DateTimeOffset(start.AddDays(day).AddMinutes(rnd.Next(0, 120)));
            sessions.Add(new GameSession { Game = game, Started = at, Ended = at.AddMinutes(minutes), Frames = new FrameStats(fps, low, 1, 1000, minutes * 60) });
        }
        for (var d = 0; d < 30; d += 2) Add("Roblox", d, 168 + rnd.Next(-9, 12), 128 + rnd.Next(-10, 10), 25 + rnd.Next(0, 60));
        for (var d = 1; d < 30; d += 3) Add("Fortnite", d, (d < 15 ? 96 : 141) + rnd.Next(-6, 7), (d < 15 ? 61 : 104) + rnd.Next(-6, 6), 30 + rnd.Next(0, 50));
        store.Add(sessions);
    }
    public string? Playing => _rec?.Game;
    /// <summary>The frame rate so far in the game being played, when it's being measured.</summary>
    public FrameStats? LiveFrames => Best(_fps?.Stats, _earlierFrames);

    private static FrameStats? Best(FrameStats? a, FrameStats? b) => (a?.Frames ?? 0) >= (b?.Frames ?? 0) ? a : b;
    public string? FpsProblem => _fps?.Problem ?? (_fps is null ? _lastProblem : null);
    private string? _lastProblem;

    /// <summary>
    /// Why the overlay has no frame rate to show, in a few words, or null while it simply waits for frames.
    /// </summary>
    public string? NoFpsReason => CurrentFps is not null || Playing is null ? null : Fps.Status switch
    {
        FpsAccess.Off => "Turn on frame rate in Game reports",
        FpsAccess.SignOutNeeded => "Sign out of Windows once to see FPS",
        FpsAccess.Missing => "Frame-rate tool missing: reinstall",
        _ when FpsProblem is not null => "Can't read FPS: see Game reports",
        _ => _fps is not null && DateTimeOffset.Now - _fpsTried > TimeSpan.FromSeconds(15) ? "No frames from the game yet" : null,
    };
    /// <summary>The frame rate right now, when it's being measured.</summary>
    public double? CurrentFps => _fps?.CurrentFps;
    /// <summary>The latest graphics card and processor reading in the game being played.</summary>
    public HeatReading? LastReading { get; private set; }
    public DateTimeOffset? Since => _rec?.Started;
    public IReadOnlyList<GameSession> History => _store.Load();

    /// <summary>Raised on a background thread: with a session that just ended, or null when one starts.</summary>
    public event Action<GameSession?>? Changed;

    public void Tick(IReadOnlyList<RunningProcess> running)
    {
        var now = DateTimeOffset.Now;
        // Stay with the process being measured while it runs, so two copies of a game never swap back and forth.
        var proc = running.FirstOrDefault(p => p.Pid == _fpsPid && _fpsPid != 0 && GameDetector.IsGame(p))
            ?? running.FirstOrDefault(GameDetector.IsGame);
        var game = proc is null ? null : GameDetector.NameOf(proc);

        if (_rec is not null && _rec.Game != game)
        {
            _rec.Frames = LiveFrames;
            StopFps();
            _earlierFrames = null;
            var done = _rec.Finish(now);
            _rec = null;
            (_sensors as IDisposable)?.Dispose();
            _sensors = null;
            _threads = null;
            LastReading = null;
            if (done.Length >= Shortest && done.Readings > 0)
            {
                try { _store.Add(done); FpsHistory.Add([done]); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Changed?.Invoke(done);
            }
            else Changed?.Invoke(null);
        }
        if (game is null) return;
        if (_rec is null)
        {
            _rec = new GameSessionRecorder(game, now);
            _sensors = _sensorsFactory();
            _lastRead = DateTimeOffset.MinValue;
            Changed?.Invoke(null);
        }
        // A new process, or no meter running yet (measurement turned on mid-game, or the tool stopped): try again,
        // at most every 20 seconds, keeping what was measured so far.
        var newProcess = _fpsPid != proc!.Pid;
        if (newProcess || (_fps is null || _fps.Stopped) && now - _fpsTried >= TimeSpan.FromSeconds(20))
        {
            _earlierFrames = LiveFrames;
            var problem = _fps?.Problem;
            StopFps();
            _fpsPid = proc.Pid;
            _fpsTried = now;
            try { _fps = Fps.Start(proc.Pid); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { _fps = null; }
            _lastProblem = newProcess ? null : problem;
        }
        if (now - _lastRead < TimeSpan.FromSeconds(3) || _sensors is null) return;
        _lastRead = now;
        if (_threads?.Pid != proc!.Pid) _threads = new GameThreadMeter(proc.Pid);
        try
        {
            var reading = _sensors.Read();
            if (_threads.Read() is { } busiest) reading = reading with { BusiestThreadPercent = busiest };
            _rec.Add(reading);
            LastReading = reading;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
    }

    private void StopFps()
    {
        var f = _fps;
        _fps = null;
        _fpsPid = 0;
        f?.Dispose();
    }

    /// <summary>On exit: stops PresentMon if a game is still being measured.</summary>
    public void Dispose() => StopFps();
}

/// <summary>
/// How busy the game's own busiest thread is, from how much processor time each of its threads used since the last look.
/// A game held back by the processor shows one thread near 100%, even on a 24-thread chip that looks mostly idle.
/// Returns null when Windows won't share it (some anti-cheat protected games); the busiest logical processor is used then.
/// </summary>
internal sealed class GameThreadMeter(int pid)
{
    private Dictionary<int, TimeSpan>? _last;
    private DateTime _lastAt;
    public int Pid { get; } = pid;

    public double? Read()
    {
        try
        {
            using var p = System.Diagnostics.Process.GetProcessById(Pid);
            var now = DateTime.UtcNow;
            var times = new Dictionary<int, TimeSpan>();
            foreach (System.Diagnostics.ProcessThread t in p.Threads)
            {
                try { times[t.Id] = t.TotalProcessorTime; }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
            }
            var last = _last; var lastAt = _lastAt;
            _last = times; _lastAt = now;
            if (last is null || times.Count == 0) return null;
            var seconds = (now - lastAt).TotalSeconds;
            if (seconds <= 0.5) return null;
            var busiest = times.Max(kv => last.TryGetValue(kv.Key, out var before) ? (kv.Value - before).TotalSeconds : 0);
            return Math.Round(Math.Clamp(busiest / seconds * 100, 0, 100), 1);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception or NotSupportedException) { return null; }
    }
}
