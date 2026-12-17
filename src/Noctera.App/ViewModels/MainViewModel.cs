using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;


/// <summary>A page the suite will have but version 1 does not: says what it will do, honestly.</summary>
public sealed record ComingSoonPage(string Section, string Title, string TitleAccent, string Description, IReadOnlyList<string> Points);

/// <summary>Shows the PC Doctor list across the whole page.</summary>
public sealed record DoctorPage(OverviewViewModel Overview);

public sealed class MainViewModel : ObservableObject
{
    private readonly Dictionary<string, object> _pages = new();
    // Page keys (also used by PC Doctor fixes and links) → the section and tab that hold them.
    private readonly Dictionary<string, (string Section, string? Tab)> _where = new();
    private object _current;
    private string _currentKey = "home";

    public MainViewModel(AppServices services, SettingsViewModel settings)
    {
        Services = services;
        Settings = settings;
        Overview = new OverviewViewModel(services, Navigate);
        RestorePoints = new RestorePointsViewModel(services);
        Cleanup = new CleanupViewModel(services, Overview.RefreshHardwareAsync);
        TuneUp = new TuneUpViewModel(services, Overview);
        Cleanup.TuneUp = TuneUp;
        Cleanup.Settings = settings;
        GameMode = new WorkModesViewModel(services, () => Overview.Profile, Noctera.Core.WorkModes.WorkModeKind.Gaming, settings, Navigate);
        Priority = new PriorityViewModel(services.WorkModes);
        WorkModes = new WorkModesViewModel(services, () => Overview.Profile, Noctera.Core.WorkModes.WorkModeKind.Creative, settings, Navigate);
        Snapshots = new SnapshotsViewModel(services.Snapshots, services.IsDemo);
        StartupApps = new StartupAppsViewModel(services);
        Quiet = new QuietWindowsViewModel(services);
        Lighter = new LighterWindowsViewModel(services);
        Checkup = new CheckupViewModel(services, Overview, StartupApps, Quiet)
        {
            Graded = r =>
            {
                var before = (Settings.Current.LastGrade, Settings.Current.LastGradeReasons);
                Settings.Save(Settings.Current with
                {
                    FirstGrade = Settings.Current.FirstGrade ?? r.Grade, LastGrade = r.Grade,
                    LastGradeReasons = r.Reasons.Select(x => x.Text).ToArray(),
                });
                _ = Totals?.RefreshAsync();
                Graded?.Invoke(r, before.LastGrade, before.LastGradeReasons);
            },
        };
        Totals = new AfinaTotalsViewModel(services, settings);
        Guardian = new GuardianViewModel(services, services.IsDemo ? new Platform.DemoSecurityStatus() : new Platform.WindowsSecurityStatus(), Overview, settings, Navigate);
        Crashes = new CrashesViewModel(services.IsDemo ? new Platform.DemoCrashLog() : new Platform.WindowsCrashLog());
        Ask = new AskViewModel(services.IsDemo ? new Platform.DemoAskNoctera() : new Platform.HttpAskNoctera(), settings, Overview, Checkup, Crashes, Guardian, () => IsGaming);
        AppUpdates = new AppUpdatesViewModel(services, services.IsDemo ? new Platform.DemoAppUpgrades() : new Platform.WingetAppUpgrades());
        Drivers = new DriversViewModel(services.Drivers, services.Nvidia, settings, () => Overview.Profile);
        Ping = new PingViewModel(services.Network);
        Wifi = new WifiViewModel(services, settings);
        Heat = new HeatViewModel(services, settings);
        Games = new GamesViewModel(services, () => Overview.Profile);
        Reports = new GameReportsViewModel(services.Sessions, settings);
        FpsHistory = new FpsHistoryViewModel(services);
        Storage = new StorageViewModel(services.IsDemo);
        Duplicates = new DuplicatesViewModel(services.IsDemo, services.Snapshots);
        SharedDrives = new SharedDrivesViewModel(services.IsDemo, services.Snapshots);
        Proof = new ProofViewModel(services, () => Overview.Profile);
        Suggestions = new SuggestionsViewModel(
            new Noctera.Core.Suggestions.SuggestionOutbox(services.IsDemo
                ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "suggestions.json")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "suggestions.json")),
            services.IsDemo ? new Platform.DemoSuggestionSender() : new Platform.GoogleFormSender());
        Overview.Proof = Proof;
        _ = Proof.LoadAsync();
        PrepareWhatsNew();

        // Two worlds: the Arena (gaming) and the Studio (creative). Each has its own home, its own tools and its own
        // Tune-up; nothing on screen is shared but Suggestions and Settings. Switching is a step at the foot of the sidebar.
        Lobby = new WorldHomeViewModel(true, services, Overview, Drivers, Ping, Totals, Navigate);
        Atelier = new WorldHomeViewModel(false, services, Overview, Drivers, Ping, Totals, Navigate);
        Add("lobby", WorldHomes ? Lobby : Overview);
        Add("atelier", WorldHomes ? Atelier : Overview);
        Add("play", new SectionPage("play",
        [
            Tab("gamemode", "Game mode", GameMode),
            Tab("games", "Game settings", Games),
            Tab("reports", "Game reports", Reports),
            Tab("fps", "FPS history", FpsHistory),
        ]));
        Add("network", new SectionPage("network",
        [
            Tab("ping", "Ping check", Ping),
            Tab("wifi", "Wi-Fi", Wifi),
        ]));
        var doctor = new DoctorPage(Overview);
        // The Arena's Tune-up: what makes games run better. Shared drives is switched off for now; its page stays in the code.
        Add("arena-tune", new SectionPage("arena-tune",
        [
            Tab("a-tune", "Refine", Sub(Side.Gaming, ("checkup", "Checkup", Checkup), ("doctor", "Fixes", doctor), ("startup", "Start-up apps", StartupApps), ("quiet", "Quiet Windows", Quiet), ("lighter", "Lighter Windows", Lighter))),
            Tab("a-health", "Health", Sub(Side.Gaming, ("guardian", "Guardian", Guardian), ("drivers", "Drivers", Drivers), ("apps", "App updates", AppUpdates), ("crashes", "Crashes", Crashes), ("heat", "Heat check", Heat))),
            Tab("a-history", "History", Sub(Side.Gaming, ("proof", "Before and after", Proof), ("restore", "Undo changes", RestorePoints))),
        ]));
        Add("create", new SectionPage("create",
        [
            Tab("workmodes", "Work mode", WorkModes),
            Tab("snapshots", "Auto-save", Snapshots),
        ]));
        Add("files", new SectionPage("files",
        [
            Tab("storage", "Storage", Storage),
            Tab("duplicates", "Duplicates", Duplicates),
        ]));
        // The Studio's Tune-up: room on the drives and a calm PC for long renders.
        Add("studio-tune", new SectionPage("studio-tune",
        [
            Tab("s-tune", "Refine", Sub(Side.Creative, ("checkup", "Checkup", Checkup), ("doctor", "Fixes", doctor), ("cleanup", "Clean up", Cleanup), ("startup", "Start-up apps", StartupApps), ("lighter", "Lighter Windows", Lighter))),
            Tab("s-health", "Health", Sub(Side.Creative, ("guardian", "Guardian", Guardian), ("drivers", "Drivers", Drivers), ("apps", "App updates", AppUpdates), ("crashes", "Crashes", Crashes), ("heat", "Heat check", Heat))),
            Tab("s-history", "History", Sub(Side.Creative, ("proof", "Before and after", Proof), ("restore", "Undo changes", RestorePoints))),
        ]));
        Add("settings", settings);
        Add("suggestions", Suggestions);
        Add("ask", Ask);

        const string home = "M3,11 L12,3 L21,11 M5.5,9 L5.5,21 L18.5,21 L18.5,9 M10,21 L10,15 L14,15 L14,21";
        const string tune = "M3,4 L21,4 L21,16 L3,16 Z M9,20 L15,20 M12,16 L12,20";
        _allSections =
        [
            new("lobby", "Lobby", "Your games at a glance", home, Side.Gaming),
            new("play", "Play", "Game mode, game settings, FPS", "M6,8 L18,8 A4,4 0 0 1 22,12 L22,14 A3.5,3.5 0 0 1 15.5,15.5 L14.5,14 L9.5,14 L8.5,15.5 A3.5,3.5 0 0 1 2,14 L2,12 A4,4 0 0 1 6,8 Z M7,10 L7,13 M5.5,11.5 L8.5,11.5 M16,11 L16,11.1 M18,12.5 L18,12.6", Side.Gaming),
            new("network", "Network", "Ping and Wi-Fi, for online games", "M2,9.5 A15,15 0 0 1 22,9.5 M5.2,13 A10.5,10.5 0 0 1 18.8,13 M8.4,16.5 A5.5,5.5 0 0 1 15.6,16.5 M12,20 L12,20.1", Side.Gaming),
            new("arena-tune", "Tune-up", "Fixes, drivers, heat, history", tune, Side.Gaming),
            new("atelier", "Atelier", "Your work at a glance", home, Side.Creative),
            new("create", "Create", "Work mode, auto-save", "M4,20 L4,16 L15,5 L19,9 L8,20 Z M13,7 L17,11 M4,20 L8,20", Side.Creative),
            new("files", "Files", "Storage and duplicates", "M3,6 L10,6 L12,8 L21,8 L21,19 L3,19 Z", Side.Creative),
            new("studio-tune", "Tune-up", "Clean up, drivers, heat, history", tune, Side.Creative),
        ];
        Overview.Findings.CollectionChanged += (_, _) =>
        {
            foreach (var t in _allSections.Where(x => x.Key.EndsWith("-tune"))) t.NeedsAttention = Overview.HasFindings;
        };
        _side = settings.Current.Side == "Creative" ? Side.Creative : Side.Gaming;
        Sections = _allSections;
        ShowSide();
        ChooseSideCommand = new RelayCommand(p =>
        {
            var first = NeedsSide;
            ChooseSide(p as string == "Creative" ? Side.Creative : Side.Gaming);
            // The first launch: straight on to the checkup, which runs by itself.
            if (first)
            {
                Navigate("checkup");
                _ = Checkup.RunAsync();
            }
        });
        SwitchSideCommand = new RelayCommand(() => ChooseSide(IsGaming ? Side.Creative : Side.Gaming));
        _currentKey = HomeKey;

        // Open on this world's home (the Lobby or the Atelier), or the classic Overview when world homes are off.
        _current = WorldHomes ? (IsGaming ? Lobby : Atelier) : Overview;
        if (_current is WorldHomeViewModel world) world.Refresh();
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "home"));
    }

    // Pages that sit inside a tab, on one side or both: page key → where it is on each side.
    private readonly Dictionary<string, Dictionary<Side, string>> _subWhere = new();

    private SubPages Sub(Side side, params (string Key, string Label, object Page)[] pages)
    {
        var sub = new SubPages(pages.Select(p => new SubPage(p.Key, p.Label, p.Page, Navigate)).ToList());
        _pendingSub.Add((side, sub));
        return sub;
    }
    private readonly List<(Side Side, SubPages Sub)> _pendingSub = [];

    private SectionTab Tab(string key, string label, object page)
    {
        _where[key] = ("", key); // section filled in by Add
        return new SectionTab(key, label, page, Navigate);
    }

    private void Add(string key, object page)
    {
        _pages[key] = page;
        _where[key] = (key, null);
        if (page is SectionPage section)
            foreach (var tab in section.Tabs)
            {
                _where[tab.Key] = (key, tab.Key);
                if (tab.Page is not SubPages sub) continue;
                var side = _pendingSub.First(p => p.Sub == sub).Side;
                foreach (var item in sub.Items)
                {
                    if (!_subWhere.TryGetValue(item.Key, out var at)) _subWhere[item.Key] = at = new();
                    at[side] = tab.Key;
                }
            }
    }

    /// <summary>
    /// The Lobby and the Atelier, each leading with its own world. False brings back the home page as it was before
    /// (one page for both worlds, "Your machine, refined."), which is kept as it was.
    /// </summary>
    public const bool WorldHomes = true;
    public WorldHomeViewModel Lobby { get; }
    public WorldHomeViewModel Atelier { get; }

    public AppServices Services { get; }
    public OverviewViewModel Overview { get; }
    public RestorePointsViewModel RestorePoints { get; }
    public CleanupViewModel Cleanup { get; }
    public ProofViewModel Proof { get; }
    /// <summary>The Creative work mode page.</summary>
    public WorkModesViewModel WorkModes { get; }
    /// <summary>"Rhino and Roblox are both open": which goes first.</summary>
    public PriorityViewModel Priority { get; }
    /// <summary>The Gaming work mode page.</summary>
    public WorkModesViewModel GameMode { get; }
    public SettingsViewModel Settings { get; }
    public SnapshotsViewModel Snapshots { get; }
    public StartupAppsViewModel StartupApps { get; }
    public QuietWindowsViewModel Quiet { get; }
    /// <summary>Lighter Windows, in both worlds' Tune-up.</summary>
    public LighterWindowsViewModel Lighter { get; }
    public CheckupViewModel Checkup { get; }
    /// <summary>"What Afina did for you", on both homes.</summary>
    public AfinaTotalsViewModel Totals { get; }
    public AppUpdatesViewModel AppUpdates { get; }
    public CrashesViewModel Crashes { get; }
    public GuardianViewModel Guardian { get; }
    public AskViewModel Ask { get; }
    public DriversViewModel Drivers { get; }
    public PingViewModel Ping { get; }
    public WifiViewModel Wifi { get; }
    public HeatViewModel Heat { get; }
    public GamesViewModel Games { get; }
    public TuneUpViewModel TuneUp { get; }
    public GameReportsViewModel Reports { get; }
    public FpsHistoryViewModel FpsHistory { get; }
    public SharedDrivesViewModel SharedDrives { get; }
    public StorageViewModel Storage { get; }
    public DuplicatesViewModel Duplicates { get; }
    public SuggestionsViewModel Suggestions { get; }
    public ICommand NavigateCommand { get; }
    /// <summary>The sidebar: Home, the chosen side's sections, then Your PC. The other side's are hidden, not removed.</summary>
    public IReadOnlyList<NavSection> Sections { get; }
    private readonly IReadOnlyList<NavSection> _allSections;

    // Which side the sidebar shows. Remembered; the first launch asks on Home.
    private Side _side;
    public bool IsGaming { get => _side == Side.Gaming; set { if (value) ChooseSide(Side.Gaming); } }
    public bool IsCreative { get => _side == Side.Creative; set { if (value) ChooseSide(Side.Creative); } }
    // "What's New": after an update, the first time the window opens, a note lists what the update added.
    /// <summary>Set by "--show-whats-new" (the smoke test): shows the note even on a fresh demo.</summary>
    public static bool ForceWhatsNew { get; set; }
    public IReadOnlyList<string> WhatsNewLines { get; private set; } = [];
    private bool _showWhatsNew;
    public bool ShowWhatsNew { get => _showWhatsNew; private set => Set(ref _showWhatsNew, value); }
    public string WhatsNewVersion => AppInfo.VersionText;
    private ICommand? _dismissWhatsNew;
    public ICommand DismissWhatsNewCommand => _dismissWhatsNew ??= new RelayCommand(_ => DismissWhatsNew());

    private void PrepareWhatsNew()
    {
        var lines = Noctera.Core.Updates.WhatsNewNotes.Lines(AppInfo.WhatsNew);
        if (lines.Count == 0) return;
        // A fresh install has nothing "new" to announce: remember the newest line and say nothing.
        if (!ForceWhatsNew && Settings.Current.WhatsNewSeen is null && Settings.Current.Side is null)
        {
            Settings.Save(Settings.Current with { WhatsNewSeen = lines[0] });
            return;
        }
        WhatsNewLines = Noctera.Core.Updates.WhatsNewNotes.Since(lines, ForceWhatsNew ? null : Settings.Current.WhatsNewSeen);
        ShowWhatsNew = WhatsNewLines.Count > 0;
    }

    private void DismissWhatsNew()
    {
        ShowWhatsNew = false;
        var lines = Noctera.Core.Updates.WhatsNewNotes.Lines(AppInfo.WhatsNew);
        if (lines.Count > 0) Settings.Save(Settings.Current with { WhatsNewSeen = lines[0] });
    }

    /// <summary>The first-launch question "What do you mostly use this PC for?" is still waiting for an answer.</summary>
    public bool NeedsSide => Settings.Current.Side is null;
    public ICommand ChooseSideCommand { get; }
    public event Action? SideChanged;
    /// <summary>A checkup finished: the result, and the grade and reasons before it.</summary>
    public event Action<Noctera.Core.Checkup.CheckupResult, string?, string[]?>? Graded;

    public ICommand SwitchSideCommand { get; }
    public string SideName => IsGaming ? "Arena" : "Studio";
    public string OtherSideText => IsGaming ? "Enter the Studio" : "Enter the Arena";
    public string OtherSideHint => IsGaming ? "Creative tools" : "Gaming tools";
    private string HomeKey => IsGaming ? "lobby" : "atelier";

    /// <summary>Moves to the Arena or the Studio: its own sidebar, home and tools. Remembered; the first launch asks on Home.</summary>
    public void ChooseSide(Side side)
    {
        var changed = side != _side;
        var from = CurrentKey;
        var fromTab = _pages.TryGetValue(from, out var p) && p is SectionPage sp ? sp.CurrentTab.Key : null;
        _side = side;
        Settings.Save(Settings.Current with { Side = side.ToString() });
        Drivers.FollowSide(side == Side.Creative);
        Theme.Accent(side);
        ShowSide();
        foreach (var n in new[] { nameof(IsGaming), nameof(IsCreative), nameof(NeedsSide), nameof(SideName), nameof(OtherSideText), nameof(OtherSideHint) }) Raise(n);
        if (changed && _allSections.FirstOrDefault(x => x.Key == from) is { Side: { } own } && own != side)
        {
            // The same place in the other world where there is one: home to home, Tune-up's tab to Tune-up's tab.
            var counterpart = from switch
            {
                "lobby" or "atelier" => HomeKey,
                "arena-tune" or "studio-tune" when fromTab is { } t => (side == Side.Gaming ? "a" : "s") + t[1..],
                _ => HomeKey,
            };
            Navigate(counterpart);
        }
        SideChanged?.Invoke();
    }

    private void ShowSide()
    {
        foreach (var x in _allSections) x.IsShown = x.Side is null || x.Side == _side;
        Theme.Accent(_side);
    }

    public object CurrentPage { get => _current; private set => Set(ref _current, value); }
    /// <summary>The section shown, for the sidebar highlight.</summary>
    public string CurrentKey { get => _currentKey; private set => Set(ref _currentKey, value); }

    /// <summary>Goes to a section ("speed") or straight to a page inside one ("cleanup").</summary>
    public void Navigate(string key)
    {
        // A Fixes item's Update for an NVIDIA driver: the Drivers page, installing straight away.
        if (key is "update-nvidia" or "update-nvidia-studio")
        {
            Navigate("drivers");
            _ = Drivers.UpdateNowAsync(key == "update-nvidia-studio" ? true : null);
            return;
        }
        // Links written before the two worlds, and the side-neutral ones: Home, Your PC, this side's mode.
        key = key switch
        {
            "home" or "overview" => HomeKey,
            "pc" => IsGaming ? "arena-tune" : "studio-tune",
            "mode" => IsGaming ? "gamemode" : "workmodes",
            _ => key,
        };
        // A page inside a tab: this side's copy if it has one, otherwise the other side's (which moves there).
        string? subKey = null;
        if (_subWhere.TryGetValue(key, out var at))
        {
            subKey = key;
            if (!at.ContainsKey(_side)) ChooseSide(at.Keys.First());
            key = at[_side];
        }
        // A link to the other world's tool (a tray note, a fix) moves to that world.
        if (_where.TryGetValue(key, out var target) && _allSections.FirstOrDefault(x => x.Key == target.Section) is { Side: { } side } && side != _side)
            ChooseSide(side);
        if (!_where.TryGetValue(key, out var where) || !_pages.TryGetValue(where.Section, out var page)) return;
        var shown = page;
        if (page is SectionPage section)
        {
            var tab = where.Tab is null ? section.CurrentTab : section.Tabs.First(t => t.Key == where.Tab);
            section.Select(tab);
            shown = tab.Page;
            if (shown is SubPages sub)
            {
                if (subKey is not null) sub.Select(subKey);
                shown = sub.CurrentPage;
            }
        }

        if (shown is RestorePointsViewModel r) _ = r.LoadAsync();
        if (shown is OverviewViewModel or ProofViewModel) _ = Proof.CheckChangesAsync();
        if (shown is CleanupViewModel c) _ = c.OpenAsync();
        if (shown is WorkModesViewModel w) w.Open();
        if (shown is OverviewViewModel) Overview.ShowSide(IsGaming);
        if (shown is WorldHomeViewModel home) { Overview.ShowSide(IsGaming); _ = Proof.CheckChangesAsync(); home.Refresh(); }
        if (shown is SnapshotsViewModel sn) sn.Open();
        if (shown is StartupAppsViewModel st) st.Open();
        if (shown is QuietWindowsViewModel qw) qw.Open();
        if (shown is LighterWindowsViewModel lw) lw.Open();
        if (shown is DriversViewModel dv) dv.Open();
        if (shown is AppUpdatesViewModel au) au.Open();
        if (shown is CrashesViewModel cr) cr.Open();
        if (shown is GuardianViewModel gd) gd.Open();
        if (shown is AskViewModel ak) ak.Open();
        if (shown is WifiViewModel wf) _ = wf.OpenAsync();
        if (shown is GamesViewModel g) g.Open(); else Games.Leave();
        if (shown is GameReportsViewModel gr) gr.Refresh();
        if (shown is FpsHistoryViewModel fh) _ = fh.LoadAsync();
        if (shown is SharedDrivesViewModel sd) _ = sd.CheckAsync();
        if (shown is HeatViewModel h) h.Open(); else Heat.Leave();
        CurrentKey = where.Section;
        CurrentPage = page;
        Opened?.Invoke(subKey ?? key);
    }

    /// <summary>A page was opened, for the opt-in usage counts.</summary>
    public event Action<string>? Opened;
}

public sealed class RestorePointsViewModel(AppServices services) : ObservableObject
{
    private bool _isEmpty = true;

    public ObservableCollection<RestorePointItem> Items { get; } = [];
    public bool IsEmpty { get => _isEmpty; private set => Set(ref _isEmpty, value); }

    public async Task LoadAsync()
    {
        var points = await services.Store.ListAsync();
        Items.Clear();
        foreach (var p in points) Items.Add(new RestorePointItem(p, services));
        IsEmpty = Items.Count == 0;
    }
}

public sealed class RestorePointItem : ObservableObject
{
    private readonly AppServices _services;
    private RestorePoint _point;
    private string? _error;

    public RestorePointItem(RestorePoint point, AppServices services)
    {
        _point = point;
        _services = services;
        UndoCommand = new AsyncCommand(UndoAsync, () => CanUndo);
    }

    public string Title => _point.Title;
    public string Change => _point.Change;
    public string When => _point.CreatedAt.ToString("d MMMM yyyy · HH:mm");
    public bool IsUndone => _point.UndoneAt is not null;
    /// <summary>Shows the Undo button: the change is in effect and can be reversed.</summary>
    public bool CanUndo => _point.CanUndo && !IsUndone;
    public string State => !_point.CanUndo ? "CANNOT BE UNDONE"
        : IsUndone ? $"UNDONE {_point.UndoneAt:d MMM}".ToUpperInvariant()
        : "IN EFFECT";
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;
    public ICommand UndoCommand { get; }

    private async Task UndoAsync()
    {
        try
        {
            await _services.Fixes.UndoAsync(_point);
            _point = _point with { UndoneAt = DateTimeOffset.Now };
            Raise(nameof(IsUndone));
            Raise(nameof(CanUndo));
            Raise(nameof(State));
        }
        catch (Exception e)
        {
            Error = "Could not undo: " + e.Message;
        }
    }
}
