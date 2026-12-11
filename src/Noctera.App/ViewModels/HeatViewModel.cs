using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

public sealed record HeatTile(string Label, string Value, string Detail);
public sealed record HeatVerdictItem(string Title, string Detail, bool IsWarning, bool IsGood);

/// <summary>
/// Live temperatures and speeds, and a recording you start before a render or a game:
/// when it stops, it says whether anything slowed down from heat.
/// </summary>
public sealed class HeatViewModel : ObservableObject
{
    private const int MaxSamples = 3600; // two hours at one reading every 2 s
    private readonly AppServices _services;
    private readonly DispatcherTimer _timer = new();
    private readonly List<HeatReading> _recording = [];
    private Task<IHeatSensors>? _sensors;
    private bool _visible, _recordingOn, _reading, _hasSummary;
    private string _recordText = "";
    private string _summaryTitle = "";

    public HeatViewModel(AppServices services)
    {
        _services = services;
        _timer.Tick += async (_, _) => await TickAsync();
        RecordCommand = new RelayCommand(Record);
        StopCommand = new RelayCommand(Stop, () => IsRecording);
    }

    public ObservableCollection<HeatTile> Tiles { get; } = [];
    public ObservableCollection<HeatVerdictItem> Verdicts { get; } = [];
    public ICommand RecordCommand { get; }
    public ICommand StopCommand { get; }

    public bool IsRecording { get => _recordingOn; private set { Set(ref _recordingOn, value); Raise(nameof(IsNotRecording)); CommandManager.InvalidateRequerySuggested(); } }
    public bool IsNotRecording => !IsRecording;
    public string RecordText { get => _recordText; private set => Set(ref _recordText, value); }
    public bool HasSummary { get => _hasSummary; private set => Set(ref _hasSummary, value); }
    public string SummaryTitle { get => _summaryTitle; private set => Set(ref _summaryTitle, value); }

    public void Open()
    {
        _visible = true;
        Start();
    }

    public void Leave()
    {
        _visible = false;
        if (!IsRecording) _timer.Stop();
    }

    private void Start()
    {
        _sensors ??= Task.Run(_services.HeatSensors);
        if (_timer.IsEnabled) return;
        _ = StartTimerAsync();
    }

    private async Task StartTimerAsync()
    {
        var sensors = await _sensors!;
        _timer.Interval = sensors.Interval;
        if (_visible || IsRecording) _timer.Start();
        await TickAsync();
    }

    private void Record()
    {
        _recording.Clear();
        HasSummary = false;
        Verdicts.Clear();
        IsRecording = true;
        RecordText = "Recording. Start your render, simulation or game now; come back and stop when it is done.";
        Start();
    }

    private void Stop()
    {
        IsRecording = false;
        if (!_visible) _timer.Stop();
        var summary = HeatAnalyzer.Summarise(_recording);
        Verdicts.Clear();
        foreach (var v in summary.Verdicts) Verdicts.Add(new HeatVerdictItem(v.Title, v.Detail, v.Tone == HeatTone.Warning, v.Tone == HeatTone.Good));
        var minutes = summary.Length.TotalMinutes;
        SummaryTitle = summary.Samples == 0 ? "Nothing was recorded"
            : $"{(minutes < 1 ? $"{summary.Length.TotalSeconds:0} seconds" : $"{minutes:0} minutes")} recorded" +
              (Verdicts.Any(v => v.IsWarning) ? " · something slowed down" : " · nothing slowed down from heat");
        HasSummary = true;
        RecordText = "";
    }

    private async Task TickAsync()
    {
        if (_reading || _sensors is null) return;
        _reading = true;
        try
        {
            var sensors = await _sensors;
            var r = await Task.Run(sensors.Read);
            if (IsRecording)
            {
                _recording.Add(r);
                if (_recording.Count >= MaxSamples) Stop();
                else RecordText = $"Recording · {(r.Time - _recording[0].Time):mm\\:ss}. Start your render, simulation or game now; come back and stop when it is done.";
            }
            if (_visible) Show(r, sensors.HasGpu);
        }
        catch (Exception e)
        {
            RecordText = "Could not read the sensors: " + e.Message;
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
