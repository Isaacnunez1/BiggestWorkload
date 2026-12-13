using Noctera.Core.Sensors;

namespace Noctera.App.Platform;

/// <summary>
/// Reads temperatures every 20 seconds in the background and raises <see cref="Alert"/> when <see cref="HeatWatch"/>
/// decides a note is worth sending. Nothing is read while heat alerts are off.
/// </summary>
public sealed class HeatWatchService : IDisposable
{
    private static readonly TimeSpan Every = TimeSpan.FromSeconds(20);
    private readonly Func<IHeatSensors> _factory;
    private readonly HeatWatch _watch = new();
    private IHeatSensors? _sensors;
    private Timer? _timer;
    private int _busy;

    public HeatWatchService(Func<IHeatSensors> sensors, bool demo)
    {
        _factory = sensors;
        if (demo)
        {
            // The sample PC shows what a note looks like, without a background reader.
            var hot = new HeatReading(DateTime.Now, 80, 150, 3000, false, new GpuReading(88, 1700, 2100, 210, 220, 98, 85, GpuLimit.Thermal));
            for (var i = 0; i < 3 && Latest is null; i++) Latest = _watch.Feed(hot, DateTimeOffset.Now.AddHours(-2).AddSeconds(20 * i));
        }
        Demo = demo;
    }

    private bool Demo { get; }

    /// <summary>Whether heat alerts are on; read before every reading.</summary>
    public Func<bool> Enabled { get; set; } = () => true;

    /// <summary>The latest note, kept for the Heat check page.</summary>
    public HeatAlert? Latest { get; private set; }

    /// <summary>Raised on a background thread.</summary>
    public event Action<HeatAlert>? Alert;

    public void Start()
    {
        if (Demo || _timer is not null) return;
        _timer = new Timer(_ => Tick(), null, TimeSpan.FromSeconds(30), Every);
    }

    private void Tick()
    {
        if (!Enabled() || Interlocked.Exchange(ref _busy, 1) == 1) return;
        try
        {
            _sensors ??= _factory();
            if (_watch.Feed(_sensors.Read(), DateTimeOffset.Now) is { } alert)
            {
                Latest = alert;
                Alert?.Invoke(alert);
            }
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception or System.IO.IOException or UnauthorizedAccessException) { }
        finally { Interlocked.Exchange(ref _busy, 0); }
    }

    public void Dispose()
    {
        _timer?.Dispose();
        (_sensors as IDisposable)?.Dispose();
    }
}
