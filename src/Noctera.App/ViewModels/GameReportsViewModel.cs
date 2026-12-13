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
    public string When => $"{S.Started.LocalDateTime:ddd d MMM, HH:mm} · played {Format.Duration(S.Length)}";
    public string Headline => S.Headline;
    public string Explanation => S.Explanation;
    /// <summary>Good, Okay or Warning: colours the headline.</summary>
    public string Tone => S.Rating switch
    {
        GameRating.TooHot or GameRating.CpuLimited => "Warning",
        GameRating.Unknown => "Okay",
        _ => "Good",
    };

    public IReadOnlyList<GameReportFact> Facts
    {
        get
        {
            var facts = new List<GameReportFact>();
            if (S.GpuUseAvg is { } g) facts.Add(new("Graphics card", Effort(g), $"{g:0}% busy on average"));
            if (S.BusiestThreadAvg is { } c) facts.Add(new("Processor", Effort(c), $"busiest thread {c:0}% busy on average"));
            if (S.GpuTempPeak is { } t) facts.Add(new("Temperature", t switch { < 70 => "Cool", < 80 => "Warm", < 87 => "Hot", _ => "Very hot" }, $"{t:0} °C at its hottest"));
            return facts;
        }
    }

    private static string Effort(double percent) => percent switch
    {
        < 40 => "Light work",
        < 75 => "Moderate",
        < 90 => "Busy",
        _ => "Flat out",
    };
}

public sealed record GameReportFact(string Label, string Word, string Detail);
