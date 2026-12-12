using System.Collections.ObjectModel;
using System.Windows;
using Noctera.App.Platform;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

/// <summary>Game reports: a summary of each play session longer than two minutes.</summary>
public sealed class GameReportsViewModel : ObservableObject
{
    private readonly GameSessionService _service;

    public GameReportsViewModel(GameSessionService service)
    {
        _service = service;
        service.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        Refresh();
    }

    public ObservableCollection<GameReportItem> Sessions { get; } = [];
    public bool HasSessions => Sessions.Count > 0;
    public string Now => _service.Playing is { } g
        ? $"Recording {g} now, since {_service.Since:HH:mm}. The report appears here when it closes."
        : Sessions.Count == 0 ? "Play a game for more than two minutes and its report appears here." : "";
    public bool HasNow => Now.Length > 0;

    public void Refresh()
    {
        Sessions.Clear();
        foreach (var s in _service.History.Take(20)) Sessions.Add(new GameReportItem(s));
        Raise(nameof(HasSessions)); Raise(nameof(Now)); Raise(nameof(HasNow));
    }
}

public sealed record GameReportItem(GameSession S)
{
    public string Title => S.Game;
    public string When => $"{S.Started.LocalDateTime:ddd d MMM, HH:mm} · {Format.Duration(S.Length)}";
    public string Verdict => S.Verdict;

    public string Numbers
    {
        get
        {
            var parts = new List<string>();
            if (S.GpuUseAvg is { } g) parts.Add($"Graphics card {g:0}% average, {S.GpuUsePeak:0}% peak");
            if (S.GpuTempPeak is { } t) parts.Add($"{S.GpuTempAvg:0} °C average, {t:0} °C peak");
            if (S.GpuPowerAvg is { } w) parts.Add($"{w:0} W");
            if (S.CpuUseAvg is { } c) parts.Add($"Processor {c:0}% average, {S.CpuUsePeak:0}% peak");
            return string.Join(" · ", parts);
        }
    }
}
