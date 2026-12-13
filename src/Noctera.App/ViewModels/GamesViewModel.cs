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
        RobloxBoost = new RobloxBoostViewModel(services);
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

    public RobloxBoostViewModel RobloxBoost { get; }
    private DateTime _boostChecked;

    private async Task WatchGamesAsync(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        // A Roblox update starts a fresh version folder without the boost's flags: write them again (every 30 s at most).
        if (DateTime.UtcNow - _boostChecked > TimeSpan.FromSeconds(30) && profile() is { } hw)
        {
            _boostChecked = DateTime.UtcNow;
            var pc = GamingPower.Of(hw);
            try { await Task.Run(() => services.RobloxBoost.KeepApplied(pc)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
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
        RobloxBoost.Open(power);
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

/// <summary>One of the boost's levels, as a choice on the card.</summary>
public sealed class BoostOption(RobloxBoostLevel level, string name, string text, Action<RobloxBoostLevel> choose) : ObservableObject
{
    private bool _selected;
    public RobloxBoostLevel Level => level;
    public string Name => name;
    public string Text => text;
    public string AutomationName => $"Roblox boost {name}";
    public bool IsSelected { get => _selected; set => Set(ref _selected, value); }
    public ICommand ChooseCommand { get; } = new RelayCommand(_ => choose(level));
}

/// <summary>
/// Game settings › Roblox extra boost: Roblox's allowlisted Fast Flags, at a level matched to this PC.
/// Nothing is written until Apply; Undo puts the files back and turns it off.
/// </summary>
public sealed class RobloxBoostViewModel : ObservableObject
{
    private readonly AppServices _services;
    private GamingPower? _power;
    private RobloxBoostLevel _chosen;
    private string? _message;

    public RobloxBoostViewModel(AppServices services)
    {
        _services = services;
        Options =
        [
            new(RobloxBoostLevel.Off, "Off", "Roblox as it comes.", Choose),
            new(RobloxBoostLevel.Balanced, "Balanced", "Only what this PC finds heavy.", Choose),
            new(RobloxBoostLevel.MaxFps, "Max FPS", "Everything that costs frames, off. Looks plainer.", Choose),
        ];
        ApplyCommand = new AsyncCommand(ApplyAsync, () => CanApply);
    }

    public IReadOnlyList<BoostOption> Options { get; }
    public ObservableCollection<SettingRow> Settings { get; } = [];
    public bool IsFound { get; private set; }
    public string Recommendation { get; private set; } = "";
    public string Launchers { get; private set; } = "";
    public bool HasLaunchers => Launchers.Length > 0;
    public string Status { get; private set; } = "";
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public bool CanApply => IsFound && _power is not null && (_chosen != _services.RobloxBoost.Level || Settings.Any(s => s.Changes));
    public ICommand ApplyCommand { get; }

    public void Open(GamingPower power)
    {
        _power = power;
        IsFound = _services.RobloxBoost.Installed;
        _chosen = _services.RobloxBoost.Level;
        Message = null;
        Recommendation = RobloxBoost.Helps(power)
            ? "Recommended for this PC: Balanced. Roblox leans on the processor and graphics memory, and this PC is short on one of them."
            : "This PC runs Roblox comfortably: Balanced changes little here. Max FPS is there for the highest frame rates, at the cost of looks.";
        var launchers = _services.RobloxBoost.LaunchersFound();
        Launchers = launchers.Count == 0 ? "" :
            $"{string.Join(" and ", launchers)} found: its own Fast Flag list is changed too, as it copies that list over Roblox's at every start.";
        Refresh();
        foreach (var n in new[] { nameof(IsFound), nameof(Recommendation), nameof(Launchers), nameof(HasLaunchers) }) Raise(n);
    }

    private void Choose(RobloxBoostLevel level)
    {
        _chosen = level;
        Message = null;
        Refresh();
    }

    private void Refresh()
    {
        foreach (var o in Options) o.IsSelected = o.Level == _chosen;
        Settings.Clear();
        if (_power is null || !IsFound) return;
        try
        {
            foreach (var c in _services.RobloxBoost.Preview(_chosen, _power)) Settings.Add(new SettingRow(c.Setting, c.Before, c.After, c.Why, c.Changes));
            var applied = _services.RobloxBoost.Level;
            Status = Settings.Any(s => s.Changes) || _chosen != applied
                ? $"{RobloxBoost.NameOf(_chosen)}: nothing changes until you apply. Takes effect the next time Roblox starts."
                : _chosen == RobloxBoostLevel.Off ? "Off. Roblox runs with its own choices."
                : Settings.Count == 0 ? $"{RobloxBoost.NameOf(_chosen)} changes nothing on this PC: it runs Roblox comfortably as it is."
                : $"{RobloxBoost.NameOf(_chosen)} is on. Noctera puts it back after each Roblox update.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException)
        {
            Status = "Could not read Roblox's Fast Flags: " + e.Message;
        }
        Raise(nameof(Status));
        Raise(nameof(CanApply));
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task ApplyAsync()
    {
        if (_power is null) return;
        try
        {
            var level = _chosen;
            var point = await Task.Run(() => _services.RobloxBoost.Apply(level, _power));
            await _services.Store.SaveAsync(point);
            Refresh();
            Message = level == RobloxBoostLevel.Off
                ? "Off. Roblox's own choices are back from its next start."
                : $"Applied. {RobloxBoost.NameOf(level)} starts the next time Roblox opens, and Noctera keeps it after Roblox updates. FPS history marks the change, so you can see what it did. To go back, use Backups › Undo changes.";
            Status = level == RobloxBoostLevel.Off ? "Off. Roblox runs with its own choices." : $"{RobloxBoost.NameOf(level)} is on. Noctera puts it back after each Roblox update.";
            Raise(nameof(Status));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or UnauthorizedAccessException or FormatException)
        {
            Message = e.Message;
        }
    }
}
