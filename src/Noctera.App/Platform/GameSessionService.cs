using System.IO;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;

namespace Noctera.App.Platform;

/// <summary>While a game runs, reads the graphics card and processor every few seconds; when it closes, keeps a summary.</summary>
public sealed class GameSessionService
{
    private readonly Func<IHeatSensors> _sensorsFactory;
    private readonly GameSessionStore _store;
    private IHeatSensors? _sensors;
    private GameSessionRecorder? _rec;
    private DateTimeOffset _lastRead;
    private GameThreadMeter? _threads;

    public static readonly TimeSpan Shortest = TimeSpan.FromMinutes(2);

    public GameSessionService(Func<IHeatSensors> sensors, GameSessionStore store, bool demo)
    {
        _sensorsFactory = sensors;
        _store = store;
        if (demo && _store.Load().Count == 0)
            _store.Add(new GameSession
            {
                Game = "Roblox", Started = DateTimeOffset.Now.AddHours(-3), Ended = DateTimeOffset.Now.AddHours(-3).AddMinutes(47), Readings = 900,
                GpuUseAvg = 58, GpuUsePeak = 81, GpuTempAvg = 61, GpuTempPeak = 67, GpuPowerAvg = 142, CpuUseAvg = 21, CpuUsePeak = 38,
                BusiestThreadAvg = 46, BusiestThreadPeak = 71,
            });
    }

    public string? Playing => _rec?.Game;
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
            var done = _rec.Finish(now);
            _rec = null;
            (_sensors as IDisposable)?.Dispose();
            _sensors = null;
            _threads = null;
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
        if (now - _lastRead < TimeSpan.FromSeconds(3) || _sensors is null) return;
        _lastRead = now;
        if (_threads?.Pid != proc!.Pid) _threads = new GameThreadMeter(proc.Pid);
        try
        {
            var reading = _sensors.Read();
            if (_threads.Read() is { } busiest) reading = reading with { BusiestThreadPercent = busiest };
            _rec.Add(reading);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
    }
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
