using System.Collections.ObjectModel;
using System.Windows;
using Noctera.App.Platform;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

/// <summary>Game reports: a summary of each play session longer than two minutes.</summary>
public sealed class GameReportsViewModel : ObservableObject
{
    private readonly GameSessionService _service;

    private readonly SettingsViewModel _settings;

    public GameReportsViewModel(GameSessionService service, SettingsViewModel settings)
    {
        _service = service;
        _settings = settings;
        CornerCommand = new RelayCommand(p =>
        {
            _settings.Save(_settings.Current with { OverlayCorner = p as string ?? "TopLeft" });
            RaiseCorners();
            PreviewOverlay?.Invoke();
        });
        SizeCommand = new RelayCommand(p =>
        {
            _settings.Save(_settings.Current with { OverlaySize = p as string ?? "Medium" });
            Raise(nameof(IsSmall)); Raise(nameof(IsMedium)); Raise(nameof(IsLarge));
            PreviewOverlay?.Invoke();
        });
        service.Changed += _ => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        TurnOnCommand = new RelayCommand(_ => Change(on: true));
        TurnOffCommand = new RelayCommand(_ => Change(on: false));
        Refresh();
    }

    /// <summary>Shows the overlay for a few seconds; set by the app.</summary>
    public Action? PreviewOverlay { get; set; }
    public System.Windows.Input.ICommand CornerCommand { get; }
    public System.Windows.Input.ICommand SizeCommand { get; }
    public bool IsSmall => _settings.Current.OverlaySize == "Small";
    public bool IsMedium => _settings.Current.OverlaySize is not ("Small" or "Large");
    public bool IsLarge => _settings.Current.OverlaySize == "Large";

    public bool OverlayOn
    {
        get => _settings.Current.FpsOverlay;
        set
        {
            _settings.Save(_settings.Current with { FpsOverlay = value });
            Raise();
            Raise(nameof(OverlayText));
            if (value) PreviewOverlay?.Invoke();
        }
    }

    public string OverlayText => OverlayOn
        ? "On. While you play, a small badge in the corner shows your frame rate and the graphics card's temperature. It can't be clicked, so it never gets in the way."
        : "Off. Turn it on to see your frame rate and graphics card temperature in a corner of the screen while you play.";

    public bool IsTopLeft => _settings.Current.OverlayCorner == "TopLeft";
    public bool IsTopRight => _settings.Current.OverlayCorner == "TopRight";
    public bool IsBottomLeft => _settings.Current.OverlayCorner == "BottomLeft";
    public bool IsBottomRight => _settings.Current.OverlayCorner == "BottomRight";

    private void RaiseCorners()
    {
        Raise(nameof(IsTopLeft)); Raise(nameof(IsTopRight)); Raise(nameof(IsBottomLeft)); Raise(nameof(IsBottomRight));
    }

    public RelayCommand TurnOnCommand { get; }
    public RelayCommand TurnOffCommand { get; }

    private string? _fpsMessage;
    private FpsAccess Access => _service.Fps.Status;

    /// <summary>The frame-rate card's status line.</summary>
    public string FpsStatus => _fpsMessage ?? Access switch
    {
        FpsAccess.Ready => "On. Each report shows the frame rate you actually got, how low it dipped, and any stutters.",
        FpsAccess.SignOutNeeded => "Almost there: sign out of Windows and back in (or restart) once, and measuring starts with your next game.",
        FpsAccess.Missing => "The frame-rate tool isn't included in this copy of Noctera. Install the latest version to use it.",
        _ => "See the frame rate you actually got in each game, how low it dipped and whether it stuttered. Turning it on shows one Windows administrator prompt, then you sign out and back in once.",
    };
    public bool CanTurnOn => Access is FpsAccess.Off;
    public bool CanTurnOff => Access is FpsAccess.Ready or FpsAccess.SignOutNeeded;

    private void Change(bool on)
    {
        // The administrator prompt blocks while it's open; that's fine on the UI thread, as Windows owns the prompt.
        var problem = on ? _service.Fps.TurnOn() : _service.Fps.TurnOff();
        _fpsMessage = problem ?? (on ? null : "Off. Your Windows account no longer has frame-rate rights; that takes effect at your next sign-in.");
        Raise(nameof(FpsStatus)); Raise(nameof(CanTurnOn)); Raise(nameof(CanTurnOff));
    }

    public ObservableCollection<GameReportItem> Sessions { get; } = [];
    public bool HasSessions => Sessions.Count > 0;
    public string Now => _service.Playing is { } g
        ? $"Recording {g} now, since {_service.Since:HH:mm}{LiveFps}. The report appears here when it closes."
        : Sessions.Count == 0 ? "Play a game for more than two minutes and its report appears here." : "";
    public bool HasNow => Now.Length > 0;
    private string LiveFps => _service.LiveFrames is { } f ? $" · {f.AvgFps:0} FPS so far" : _service.FpsProblem is { } p ? $". {p.TrimEnd('.')}" : "";

    public void Refresh()
    {
        Sessions.Clear();
        // Similar PCs: on the newest report of each game that was compared.
        var similar = _settings.Current.SimilarFps ?? [];
        var shown = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var s in _service.History.Take(20))
            Sessions.Add(new GameReportItem(s, shown.Add(s.Game) && s.Frames is { AvgFps: > 0 } f && similar.TryGetValue(s.Game, out var c)
                ? Noctera.Core.Stats.SimilarCompare.Line(f.AvgFps, c) : null));
        _fpsMessage = null;
        Raise(nameof(HasSessions)); Raise(nameof(Now)); Raise(nameof(HasNow));
        Raise(nameof(FpsStatus)); Raise(nameof(CanTurnOn)); Raise(nameof(CanTurnOff));
    }
}

public sealed record GameReportItem(GameSession S, string? Similar = null)
{
    public bool HasSimilar => Similar is not null;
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
            if (S.Frames is { } f)
            {
                facts.Add(new("Frame rate", $"{f.AvgFps:0} FPS", $"dipped to {f.LowFps:0} FPS at its lowest"));
                facts.Add(new("Smoothness", f.Smoothness, f.Stutters switch { 0 => "no noticeable stutters", 1 => "1 noticeable stutter", var n => $"{n} noticeable stutters" }));
            }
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
