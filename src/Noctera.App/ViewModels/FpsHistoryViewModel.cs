using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using Noctera.App.Platform;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

/// <summary>
/// FPS history: each game's frame rate across every measured session, with the changes that may have moved it
/// (its settings matched by Game settings), so a difference can be seen rather than taken on trust.
/// </summary>
public sealed class FpsHistoryViewModel : ObservableObject
{
    public const double ChartWidth = 640, ChartHeight = 150;
    private readonly AppServices _services;
    private List<FpsPoint> _all = [];
    private List<FpsMarker> _demoMarkers = [];
    private string? _game;

    public FpsHistoryViewModel(AppServices services)
    {
        _services = services;
        services.Sessions.Changed += s => { if (s is not null) Application.Current?.Dispatcher.BeginInvoke(() => _ = LoadAsync()); };
        if (services.IsDemo)
            _demoMarkers = [new FpsMarker(new DateTimeOffset(DateTime.Today.AddDays(-15)), "Game settings matched Fortnite")];
    }

    public ObservableCollection<FpsGameChip> Games { get; } = [];
    public bool HasHistory => _all.Count > 0;
    public bool NoHistory => !HasHistory;
    public string NoHistoryText => _services.Sessions.Fps.Status == FpsAccess.Ready
        ? "Nothing measured yet. Play a game for a few minutes and its frame rate shows up here, session by session."
        : "Turn on frame-rate measurement in Game reports, then play: each game's frame rate shows up here, session by session.";

    public string Title { get; private set; } = "";
    public string Stats { get; private set; } = "";
    public string Summary { get; private set; } = "";
    public string? SinceChange { get; private set; }
    public bool HasSinceChange => SinceChange is not null;
    public PointCollection AvgLine { get; private set; } = [];
    public PointCollection LowLine { get; private set; } = [];
    public ObservableCollection<FpsChartDot> Dots { get; } = [];
    public ObservableCollection<FpsChartMarker> Markers { get; } = [];
    public string TopLabel { get; private set; } = "";
    public string BottomLabel { get; private set; } = "";
    public string FirstDate { get; private set; } = "";
    public string LastDate { get; private set; } = "";

    public async Task LoadAsync()
    {
        _all = await Task.Run(() => _services.Sessions.FpsHistory.Load());
        var games = _all.GroupBy(p => p.Game).OrderByDescending(g => g.Max(p => p.When)).Select(g => g.Key).ToList();
        if (_game is null || !games.Contains(_game)) _game = games.FirstOrDefault();
        Games.Clear();
        foreach (var g in games) Games.Add(new FpsGameChip(g, g == _game, () => Select(g)));
        Raise(nameof(HasHistory)); Raise(nameof(NoHistory)); Raise(nameof(NoHistoryText));
        await ShowAsync();
    }

    private void Select(string game)
    {
        _game = game;
        foreach (var c in Games) c.IsSelected = c.Name == game;
        _ = ShowAsync();
    }

    private async Task ShowAsync()
    {
        if (_game is not { } game) return;
        var points = _all.Where(p => p.Game == game).OrderBy(p => p.When).TakeLast(60).ToList();
        var markers = (await GameSettingsChangesAsync(game)).Concat(_demoMarkers.Where(m => m.Label.EndsWith(game, StringComparison.Ordinal)))
            .Select(m => m with { Label = "Game settings matched it" }).ToList();
        var trend = FpsTrend.Of(points, markers);

        Title = game;
        Stats = $"{trend.Average:0} FPS on average · best session {trend.Best:0} · lowest dip {trend.LowestDip:0} · {trend.Sessions} {(trend.Sessions == 1 ? "session" : "sessions")}";
        Summary = trend.Summary;
        SinceChange = trend.SinceChange;
        Draw(points, markers);
        foreach (var name in new[] { nameof(Title), nameof(Stats), nameof(Summary), nameof(SinceChange), nameof(HasSinceChange), nameof(AvgLine), nameof(LowLine),
                     nameof(TopLabel), nameof(BottomLabel), nameof(FirstDate), nameof(LastDate) })
            Raise(name);
    }

    /// <summary>When Game settings changed this game's settings (and the change was not undone).</summary>
    private async Task<IReadOnlyList<FpsMarker>> GameSettingsChangesAsync(string game)
    {
        try
        {
            var points = await _services.Store.ListAsync();
            var matched = points.Where(p => p.Action == GameSettingsService.Action && p.UndoneAt is null && p.Title == $"{game} settings")
                .Select(p => new FpsMarker(p.CreatedAt, Enum.TryParse<Noctera.Core.Games.RobloxBoostLevel>(p.Previous.GetValueOrDefault("level"), out var l)
                    ? $"Game settings: {Noctera.Core.Games.RobloxBoost.NameOf(l)}" : "Game settings matched it"));
            // Roblox's extra boost: each level change, under its name.
            var boost = game == "Roblox"
                ? points.Where(p => p.Action == RobloxBoostService.Action && p.UndoneAt is null)
                    .Select(p => new FpsMarker(p.CreatedAt, p.Title.Replace("Roblox extra boost: ", "Extra boost: ")))
                : [];
            return matched.Concat(boost).OrderBy(m => m.When).ToList();
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Sessions are spaced evenly left to right; the frame rate scale runs from a little under the lowest dip to a little over the best.</summary>
    private void Draw(List<FpsPoint> points, List<FpsMarker> markers)
    {
        Dots.Clear();
        Markers.Clear();
        if (points.Count == 0) { AvgLine = []; LowLine = []; return; }
        var top = Math.Ceiling(points.Max(p => p.AvgFps) * 1.08 / 10) * 10;
        var bottom = Math.Max(0, Math.Floor(points.Min(p => p.LowFps) * 0.9 / 10) * 10);
        double X(int i) => points.Count == 1 ? ChartWidth / 2 : i * ChartWidth / (points.Count - 1);
        double Y(double fps) => ChartHeight - (fps - bottom) / Math.Max(1, top - bottom) * ChartHeight;

        AvgLine = new PointCollection(points.Select((p, i) => new Point(X(i), Y(p.AvgFps))));
        LowLine = new PointCollection(points.Select((p, i) => new Point(X(i), Y(p.LowFps))));
        AvgLine.Freeze(); LowLine.Freeze();
        for (var i = 0; i < points.Count; i++)
        {
            var p = points[i];
            Dots.Add(new FpsChartDot(X(i) - 3.5, Y(p.AvgFps) - 3.5,
                $"{p.When.LocalDateTime:d MMM} · {p.AvgFps:0} FPS, dipped to {p.LowFps:0} · {Format.Duration(TimeSpan.FromMinutes(p.Minutes))}"));
        }
        foreach (var m in markers)
        {
            var after = points.FindIndex(p => p.When >= m.When);
            if (after <= 0) continue; // before the first session or after the last: nothing to compare
            Markers.Add(new FpsChartMarker((X(after - 1) + X(after)) / 2, $"{m.Label} · {m.When.LocalDateTime:d MMM}"));
        }
        TopLabel = $"{top:0} FPS";
        BottomLabel = $"{bottom:0} FPS";
        FirstDate = points[0].When.LocalDateTime.ToString("d MMM");
        LastDate = points[^1].When.LocalDateTime.ToString("d MMM");
    }
}

public sealed class FpsGameChip(string name, bool selected, Action select) : ObservableObject
{
    private bool _selected = selected;
    public string Name { get; } = name;
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public System.Windows.Input.ICommand SelectCommand { get; } = new RelayCommand(_ => select());
    public string SelectName => $"FPS history for {name}";
}

public sealed record FpsChartDot(double Left, double Top, string Tip);
public sealed record FpsChartMarker(double Left, string Label);
