using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

public sealed record HeatTile(string Label, string Value, string Detail);

/// <summary>
/// Heat check: live temperatures and speeds while the page is open, and heat alerts, which watch in the background
/// and send one note when the PC gets too hot (another only if it gets clearly worse), with what to do.
/// </summary>
public sealed class HeatViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly SettingsViewModel _settings;
    private readonly DispatcherTimer _timer = new();
    private Task<IHeatSensors>? _sensors;
    private bool _visible, _reading;
    private string _readError = "";

    public HeatViewModel(AppServices services, SettingsViewModel settings)
    {
        _services = services;
        _settings = settings;
        _timer.Tick += async (_, _) => await TickAsync();
        Refresh();
    }

    public ObservableCollection<HeatTile> Tiles { get; } = [];
    public ObservableCollection<string> Steps { get; } = [];

    public bool AlertsOn
    {
        get => _settings.Current.HeatAlerts;
        set { _settings.Save(_settings.Current with { HeatAlerts = value }); Raise(); Raise(nameof(AlertsText)); }
    }

    public string AlertsText => AlertsOn
        ? "On. Noctera keeps an eye on temperatures in the background and tells you once if your PC gets too hot, with what to do. You only hear again if it gets clearly worse."
        : "Off. Noctera won't tell you if your PC gets too hot.";

    private HeatAlert? Latest => _services.HeatWatch.Latest;
    public bool HasAlert => Latest is not null;
    public string AlertTitle => Latest?.Title ?? "";
    public string AlertWhen => Latest is { } a ? $"{Format.Ago(a.At)} · {a.Message}" : "";
    public bool AlertIsDanger => Latest?.Level == HeatLevel.Danger;
    public string ReadError { get => _readError; private set { Set(ref _readError, value); Raise(nameof(HasReadError)); } }
    public bool HasReadError => ReadError.Length > 0;

    /// <summary>Shows the latest heat note and its steps.</summary>
    public void Refresh()
    {
        Steps.Clear();
        var n = 0;
        foreach (var step in Latest?.Steps ?? []) Steps.Add($"{++n}.  {step}");
        Raise(nameof(HasAlert)); Raise(nameof(AlertTitle)); Raise(nameof(AlertWhen)); Raise(nameof(AlertIsDanger));
        Raise(nameof(AlertsOn)); Raise(nameof(AlertsText));
    }

    public void Open()
    {
        _visible = true;
        Refresh();
        _sensors ??= Task.Run(_services.HeatSensors);
        if (!_timer.IsEnabled) _ = StartTimerAsync();
    }

    public void Leave()
    {
        _visible = false;
        _timer.Stop();
    }

    private async Task StartTimerAsync()
    {
        var sensors = await _sensors!;
        _timer.Interval = sensors.Interval;
        if (_visible) _timer.Start();
        await TickAsync();
    }

    private async Task TickAsync()
    {
        if (_reading || _sensors is null) return;
        _reading = true;
        try
        {
            var sensors = await _sensors;
            var r = await Task.Run(sensors.Read);
            ReadError = "";
            if (_visible) Show(r, sensors.HasGpu);
        }
        catch (Exception e)
        {
            ReadError = "Could not read the sensors: " + e.Message;
        }
        finally { _reading = false; }
    }

    private void Show(HeatReading r, bool hasGpu)
    {
        var tiles = new List<HeatTile>();
        if (r.Gpu is { } g)
        {
            tiles.Add(new("GRAPHICS TEMPERATURE", g.TempC is { } t ? $"{t:0} °C" : "—",
                g.Limits.HasFlag(GpuLimit.Thermal) ? "Slowing down from heat" : g.FanPercent is { } f ? $"Fans {f:0}%" : ""));
            tiles.Add(new("GRAPHICS SPEED", g.ClockMhz is { } c ? $"{c:0} MHz" : "—",
                g.UsePercent is { } u ? $"{u:0}% busy" + (g.MaxClockMhz is { } m ? $" · up to {m:0}" : "") : ""));
            tiles.Add(new("GRAPHICS POWER", g.PowerW is { } w ? $"{w:0} W" : "—",
                g.PowerLimitW is { } l ? $"of {l:0} W" + (g.Limits.HasFlag(GpuLimit.PowerCap) ? " · at its limit" : "") : ""));
        }
        else
            tiles.Add(new("GRAPHICS", "—", hasGpu ? "NVIDIA's tool did not answer" : "Readings need an NVIDIA card"));
        tiles.Add(new("PROCESSOR SPEED", r.CpuMhz is { } mhz ? $"{mhz / 1000:0.0} GHz" : "—",
            r.CpuBaseMhz is { } b ? $"Rated {b / 1000:0.0} GHz base" + (r.CpuThermalLimit == true ? " · thermal limit" : "") : ""));
        tiles.Add(new("PROCESSOR LOAD", r.CpuUsePercent is { } cu ? $"{cu:0}%" : "—", "All cores"));

        if (Tiles.Count != tiles.Count) { Tiles.Clear(); foreach (var t in tiles) Tiles.Add(t); }
        else for (var i = 0; i < tiles.Count; i++) if (Tiles[i] != tiles[i]) Tiles[i] = tiles[i];
    }
}
