using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Games;
using Noctera.Core.Hardware;

namespace Noctera.App.ViewModels;

/// <summary>
/// Game settings: each supported game's own settings, matched to this PC. Nothing changes until Apply,
/// and every change can be undone.
/// </summary>
public sealed class GamesViewModel : ObservableObject
{
    private readonly AppServices services;
    private readonly Func<HardwareProfile?> profile;
    // While the page is open: notices a game closing (or starting), so Apply appears without leaving the page.
    private readonly System.Windows.Threading.DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    private string _powerTitle = "", _powerWhy = "";

    public GamesViewModel(AppServices services, Func<HardwareProfile?> profile)
    {
        this.services = services;
        this.profile = profile;
        _watch.Tick += (_, _) => { foreach (var g in Games) g.CheckRunning(); };
        services.Watcher.Changed += running => _ = WatchGamesAsync(running);
    }

    /// <summary>Match games automatically: each game once for this PC, after it closes. Off: only Apply changes anything.</summary>
    public bool MatchAutomatically
    {
        get => services.Games.Auto.Enabled;
        set
        {
            services.Games.SaveAuto(services.Games.Auto with { Enabled = value });
            Raise(nameof(MatchAutomatically));
            Raise(nameof(AutoText));
            if (value) _due = DateTime.UtcNow;
        }
    }

    public string AutoText => MatchAutomatically
        ? "Automatic. Each game is matched once, a few seconds after it closes. Settings you change in a game yourself are kept; a new graphics card or screen matches it again."
        : "Off. Nothing changes until you press Apply.";

    /// <summary>Raised after games were matched automatically, with their names, for a note by the clock.</summary>
    public event Action<IReadOnlyList<string>>? AutoMatched;

    private HashSet<string> _gamesRunning = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? _due = DateTime.UtcNow;   // once at start, then after a game closes
    private bool _matching;

    private async Task WatchGamesAsync(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        var exes = services.Games.Profiles.SelectMany(p => p.ExeNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = new HashSet<string>(running.Select(p => p.ExeName).Where(exes.Contains), StringComparer.OrdinalIgnoreCase);
        // A game closed: give it a few seconds to finish writing its own settings first.
        if (_gamesRunning.Any(e => !now.Contains(e))) _due = DateTime.UtcNow.AddSeconds(8);
        _gamesRunning = now;

        if (_matching || _due is not { } due || DateTime.UtcNow < due || !MatchAutomatically || profile() is not { } p) return;
        _due = null;
        _matching = true;
        try
        {
            var power = GamingPower.Of(p);
            var done = await Task.Run(() => services.Games.MatchAutomatically(power, now));
            if (done.Count == 0) return;
            foreach (var (_, point) in done) await services.Store.SaveAsync(point);
            AutoMatched?.Invoke(done.Select(d => d.Game.Name).ToList());
            if (_watch.IsEnabled) Open();
        }
        finally { _matching = false; }
    }

    public void Leave() => _watch.Stop();

    public ObservableCollection<GameItem> Games { get; } = [];
    /// <summary>Supported games not found on this PC.</summary>
    public string OtherGames { get; private set; } = "";
    public bool HasOtherGames => OtherGames.Length > 0;
    public bool NoGames => Games.Count == 0 && profile() is not null;
    public string PowerTitle { get => _powerTitle; private set => Set(ref _powerTitle, value); }
    public string PowerWhy { get => _powerWhy; private set => Set(ref _powerWhy, value); }

    public void Open()
    {
        Raise(nameof(MatchAutomatically));
        Raise(nameof(AutoText));
        if (profile() is not { } p) { PowerTitle = "Reading this PC…"; return; }
        var power = GamingPower.Of(p);
        PowerTitle = $"{power.TierName} for games · aiming for {power.TargetFps} frames a second";
        PowerWhy = $"{power.Why} Your screen is {power.Width}×{power.Height} at {power.RefreshHz} Hz, so frames beyond {power.TargetFps} would never be seen: the rest goes into how games look.";
        Games.Clear();
        // Games on this PC get a card; the others are named in one line, with how to get them listed.
        var items = services.Games.Profiles.Select(game => new GameItem(game, power, services, Open)).ToList();
        foreach (var item in items.Where(i => i.IsFound)) Games.Add(item);
        var others = items.Where(i => !i.IsFound).Select(i => i.Name).ToList();
        OtherGames = others.Count == 0 ? "" : string.Join(", ", others);
        Raise(nameof(OtherGames));
        Raise(nameof(HasOtherGames));
        Raise(nameof(NoGames));
        _watch.Start();
    }
}

public sealed record SettingRow(string Setting, string Before, string After, string Why, bool Changes);

public sealed class GameItem : ObservableObject
{
    private readonly IGameProfile _game;
    private readonly AppServices _services;
    private readonly Action _reload;
    private GamePlan? _plan;
    private string _read = "";
    private string _status = "";
    private string? _message;
    private bool _canApply;
    private bool? _wasRunning;
    private readonly GamingPower _power;

    public GameItem(IGameProfile game, GamingPower power, AppServices services, Action reload)
    {
        _game = game;
        _services = services;
        _reload = reload;
        _power = power;
        ApplyCommand = new AsyncCommand(ApplyAsync, () => _canApply);
        Load(power);
    }

    public string Name => _game.Name;
    public string Note => _game.Note;
    public string ApplyName => $"Apply {Name} settings";
    public ObservableCollection<SettingRow> Settings { get; } = [];
    public bool HasSettings => Settings.Count > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public bool IsFound { get; private set; }
    public bool CanApply { get => _canApply; private set { Set(ref _canApply, value); CommandManager.InvalidateRequerySuggested(); } }
    public ICommand ApplyCommand { get; }

    private void Load(GamingPower power)
    {
        var file = _game.FindFile(_services.Games.Places);
        IsFound = file is not null;
        if (file is null)
        {
            Status = $"Not found. Start {Name} once, so it creates its settings, then come back.";
            return;
        }
        try
        {
            _read = GameSettingsService.Read(file);
            _plan = _game.Plan(file, _read, power);
            foreach (var s in _plan.Settings) Settings.Add(new SettingRow(s.Setting, s.Before, s.After, s.Why, s.Changes));
            Raise(nameof(HasSettings));
            CheckRunning();
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
        {
            Status = $"Could not read {Name}'s settings: {e.Message}";
        }
    }

    /// <summary>Apply is offered only while the game is closed; checked every couple of seconds while the page is open.</summary>
    public void CheckRunning()
    {
        if (_plan is null || !_plan.HasChanges || _applied)
        {
            if (_plan is { HasChanges: false }) Status = "Already matched to this PC.";
            return;
        }
        var running = _services.Games.IsRunning(_game);
        if (running == _wasRunning) return;
        _wasRunning = running;
        if (running) { Status = $"Close {Name} to apply: it saves its own settings when it closes and would undo these."; CanApply = false; }
        else { Status = "Ready. Nothing changes until you apply."; CanApply = true; }
    }

    private bool _applied;

    private async Task ApplyAsync()
    {
        if (_plan is null) return;
        try
        {
            var point = _services.Games.Apply(_game, _plan, _read);
            await _services.Store.SaveAsync(point);
            _services.Games.SaveAuto(_services.Games.Auto.With(_game.Id, _power));
            _applied = true;
            CanApply = false;
            Message = $"Applied. Start {Name} to see it. To go back, use Backups › Undo changes.";
            Status = "Matched to this PC.";
        }
        catch (Exception e) when (e is InvalidOperationException or System.IO.IOException or UnauthorizedAccessException)
        {
            Message = e.Message;
        }
    }
}
