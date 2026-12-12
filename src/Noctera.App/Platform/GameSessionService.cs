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
        var game = running.FirstOrDefault(GameDetector.IsGame) is { } g ? GameDetector.NameOf(g) : null;

        if (_rec is not null && _rec.Game != game)
        {
            var done = _rec.Finish(now);
            _rec = null;
            (_sensors as IDisposable)?.Dispose();
            _sensors = null;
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
        try { _rec.Add(_sensors.Read()); }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or IOException) { }
    }
}
