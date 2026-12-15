using System.Collections.ObjectModel;
using System.IO;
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
    /// <summary>Raised when matched games' settings no longer match this PC, with how many settings moved.</summary>
    public event Action<IReadOnlyList<(IGameProfile Game, int Settings)>>? Drifted;

    /// <summary>Puts a game's settings back to what this PC wants, with a restore point. False when it couldn't.</summary>
    public async Task<bool> PutBackAsync(IGameProfile game)
    {
        if (profile() is not { } p) return false;
        try
        {
            var point = await Task.Run(() => services.Games.PutBack(game, GamingPower.Of(p)));
            await services.Store.SaveAsync(point);
            if (_watch.IsEnabled) Open();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or FormatException or System.Xml.XmlException) { return false; }
    }

    private HashSet<string> _gamesRunning = new(StringComparer.OrdinalIgnoreCase);
    private DateTime? _due = DateTime.UtcNow;   // once at start, then after a game closes
    private bool _matching;

    /// <summary>Open cards, kept while the page reloads. Roblox starts open: its levels are the page's main choice.</summary>
    private readonly HashSet<string> _expanded = ["roblox"];
    private DateTime _boostChecked;

    private async Task WatchGamesAsync(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        // A Roblox update starts a fresh version folder without the boost's flags: write them again (every 30 s at most).
        if (DateTime.UtcNow - _boostChecked > TimeSpan.FromSeconds(30) && profile() is { } hw)
        {
            _boostChecked = DateTime.UtcNow;
            var pc = GamingPower.Of(hw);
            try { await Task.Run(() => services.Games.Boost.KeepApplied(pc)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        var exes = services.Games.Profiles.SelectMany(p => p.ExeNames).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var now = new HashSet<string>(running.Select(p => p.ExeName).Where(exes.Contains), StringComparer.OrdinalIgnoreCase);
        // A game closed: give it a few seconds to finish writing its own settings first.
        if (_gamesRunning.Any(e => !now.Contains(e))) _due = DateTime.UtcNow.AddSeconds(8);
        _gamesRunning = now;

        if (_matching || _due is not { } due || DateTime.UtcNow < due || profile() is not { } p) return;
        _due = null;
        _matching = true;
        try
        {
            var power = GamingPower.Of(p);
            // First: settings a game's update (or a reset) undid since Afina matched them. Said, not changed: the person decides.
            var drifted = await Task.Run(() => services.Games.Drifted(power, now));
            if (drifted.Count > 0) Drifted?.Invoke(drifted);
            if (!MatchAutomatically) return;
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
        var items = services.Games.Profiles.Select(game => new GameItem(game, power, services, Open, _expanded)).ToList();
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
    private readonly ISet<string> _expandedIds;
    private GamePlan? _plan;
    private string _file = "";
    private string _read = "";
    private string _status = "";
    private string? _message;
    private bool _canApply;
    private bool? _wasRunning;
    private bool _expanded;
    private readonly GamingPower _power;
    private RobloxBoostLevel _level;

    public GameItem(IGameProfile game, GamingPower power, AppServices services, Action reload, ISet<string> expandedIds)
    {
        _game = game;
        _services = services;
        _reload = reload;
        _power = power;
        _expandedIds = expandedIds;
        _expanded = expandedIds.Contains(game.Id);
        ApplyCommand = new AsyncCommand(ApplyAsync, () => _canApply);
        ToggleCommand = new RelayCommand(_ => IsExpanded = !IsExpanded);
        if (game is RobloxProfile roblox)
        {
            _level = roblox.Level;
            Levels =
            [
                new(RobloxBoostLevel.Optimal, "Optimal", "The best looks this PC holds smoothly.", Choose),
                new(RobloxBoostLevel.Balanced, "Balanced", "A step lighter, if Optimal still stutters.", Choose),
                new(RobloxBoostLevel.MaxFps, "Max FPS", "The most frames. Looks plainest.", Choose),
            ];
            Recommendation = RobloxBoost.Helps(power)
                ? "This PC is short on processor, graphics memory or memory for Roblox: if Optimal stutters in busy experiences, Balanced is the next step."
                : "This PC runs Roblox comfortably at Optimal. Balanced and Max FPS trade looks for even more frames.";
            var launchers = services.Games.Boost.LaunchersFound();
            if (launchers.Count > 0)
                Launchers = $"{string.Join(" and ", launchers)} found: its own Fast Flag list is changed too, as it copies that list over Roblox's at every start.";
        }
        Load(power);
    }

    public string Name => _game.Name;
    public string Note => _game.Note;
    public string ApplyName => $"Apply {Name} settings";
    public string ToggleName => $"{(IsExpanded ? "Hide" : "Show")} {Name} settings";
    public ObservableCollection<SettingRow> Settings { get; } = [];
    public bool HasSettings => Settings.Count > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public bool IsFound { get; private set; }
    public bool CanApply { get => _canApply; private set { Set(ref _canApply, value); CommandManager.InvalidateRequerySuggested(); } }
    public ICommand ApplyCommand { get; }
    public ICommand ToggleCommand { get; }

    /// <summary>Open cards show every setting; closed ones only the name, where it stands and Apply.</summary>
    public bool IsExpanded
    {
        get => _expanded;
        set
        {
            if (!Set(ref _expanded, value)) return;
            if (value) _expandedIds.Add(_game.Id); else _expandedIds.Remove(_game.Id);
            Raise(nameof(ToggleName));
        }
    }

    /// <summary>Roblox only: Optimal, Balanced or Max FPS.</summary>
    public IReadOnlyList<BoostOption> Levels { get; } = [];
    public bool HasLevels => Levels.Count > 0;
    public string Recommendation { get; } = "";
    public string Launchers { get; } = "";
    public bool HasLaunchers => Launchers.Length > 0;

    private bool IsRoblox => _game is RobloxProfile;
    private bool LevelChanges => IsRoblox && _level != _services.Games.Boost.Level;
    private bool HasChanges => _plan is { HasChanges: true } || Settings.Any(s => s.Changes) || LevelChanges;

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
            _file = file;
            _read = GameSettingsService.Read(file);
            Plan();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
        {
            Status = $"Could not read {Name}'s settings: {e.Message}";
        }
    }

    private void Plan()
    {
        _plan = _game is RobloxProfile roblox ? roblox.PlanFor(_file, _read, _power, _level) : _game.Plan(_file, _read, _power);
        Settings.Clear();
        foreach (var s in _plan.Settings) Settings.Add(new SettingRow(s.Setting, s.Before, s.After, s.Why, s.Changes));
        if (IsRoblox)
            foreach (var c in _services.Games.Boost.Preview(_level, _power)) Settings.Add(new SettingRow(c.Setting, c.Before, c.After, c.Why, c.Changes));
        foreach (var o in Levels) o.IsSelected = o.Level == _level;
        Raise(nameof(HasSettings));
        _wasRunning = null;
        CheckRunning();
    }

    private void Choose(RobloxBoostLevel level)
    {
        if (_level == level) return;
        _level = level;
        _applied = false;
        Message = null;
        IsExpanded = true;
        try { _read = GameSettingsService.Read(_file); Plan(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Xml.XmlException)
        {
            Status = $"Could not read {Name}'s settings: {e.Message}";
        }
    }

    private string Matched => IsRoblox ? $"{RobloxBoost.NameOf(_level)}: matched to this PC." : "Already matched to this PC.";

    /// <summary>Apply is offered only while the game is closed; checked every couple of seconds while the page is open.</summary>
    public void CheckRunning()
    {
        if (_plan is null || !HasChanges || _applied)
        {
            if (_plan is not null && !HasChanges && !_applied) { Status = Matched; CanApply = false; }
            return;
        }
        var running = _services.Games.IsRunning(_game);
        if (running == _wasRunning) return;
        _wasRunning = running;
        if (running) { Status = $"Close {Name} to apply: it saves its own settings when it closes and would undo these."; CanApply = false; }
        else { Status = IsRoblox ? $"{RobloxBoost.NameOf(_level)}: nothing changes until you apply." : "Ready. Nothing changes until you apply."; CanApply = true; }
    }

    private bool _applied;

    private async Task ApplyAsync()
    {
        if (_plan is null) return;
        try
        {
            var plan = _plan;
            var level = IsRoblox ? _level : (RobloxBoostLevel?)null;
            var point = await Task.Run(() => _services.Games.Apply(_game, plan, _read, level, _power));
            await _services.Store.SaveAsync(point);
            _services.Games.SaveAuto(_services.Games.Auto.With(_game.Id, _power));
            _applied = true;
            CanApply = false;
            Message = IsRoblox && _level != RobloxBoostLevel.Optimal
                ? $"Applied. Start {Name} to see it; Noctera keeps {RobloxBoost.NameOf(_level)} after Roblox updates. FPS history marks the change. To go back, use Tune-up › History › Undo changes."
                : $"Applied. Start {Name} to see it. To go back, use Tune-up › History › Undo changes.";
            Status = IsRoblox ? Matched : "Matched to this PC.";
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or FormatException)
        {
            Message = e.Message;
        }
    }
}

/// <summary>One of Roblox's levels, as a choice on its card.</summary>
public sealed class BoostOption(RobloxBoostLevel level, string name, string text, Action<RobloxBoostLevel> choose) : ObservableObject
{
    private bool _selected;
    public RobloxBoostLevel Level => level;
    public string Name => name;
    public string Text => text;
    public string AutomationName => $"Roblox {name}";
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public ICommand ChooseCommand { get; } = new RelayCommand(_ => choose(level));
}
