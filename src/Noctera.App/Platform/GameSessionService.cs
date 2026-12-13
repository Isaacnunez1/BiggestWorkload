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
    private FrameStats? _earlierFrames;   // from an earlier process of the same game (Roblox starts a new one per experience)

    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(2);

    public GameSessionService(Func<IHeatSensors> sensors, GameSessionStore store, IFpsAccess fps, bool demo)
    {
        Fps = fps;
        _sensorsFactory = sensors;
        _store = store;
        if (demo && _store.Load().Count == 0)
            _store.Add(new GameSession
            {
                Game = "Roblox", Started = DateTimeOffset.Now.AddHours(-3), Ended = DateTimeOffset.Now.AddHours(-3).AddMinutes(47), Readings = 900,
                GpuUseAvg = 58, GpuUsePeak = 81, GpuTempAvg = 61, GpuTempPeak = 67, GpuPowerAvg = 142, CpuUseAvg = 21, CpuUsePeak = 38,
                BusiestThreadAvg = 46, BusiestThreadPeak = 71,
                Frames = new FrameStats(178.6, 142.3, 2, 503_000, 2_816),
            });
    }

    public IFpsAccess Fps { get; }
    public string? Playing => _rec?.Game;
    /// <summary>The frame rate so far in the game being played, when it's being measured.</summary>
    public FrameStats? LiveFrames => Best(_fps?.Stats, _earlierFrames);

    private static FrameStats? Best(FrameStats? a, FrameStats? b) => (a?.Frames ?? 0) >= (b?.Frames ?? 0) ? a : b;
    public string? FpsProblem => _fps?.Problem;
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
        var proc = running.FirstOrDefault(GameDetector.IsGame);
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
                try { _store.Add(done); } catch (IOException) { }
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
        if (_fpsPid != proc!.Pid)
        {
            _earlierFrames = LiveFrames;
            StopFps();
            _fpsPid = proc.Pid;
            try { _fps = Fps.Start(proc.Pid); }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { _fps = null; }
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
