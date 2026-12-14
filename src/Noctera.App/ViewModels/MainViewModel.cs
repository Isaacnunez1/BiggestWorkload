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
        Recover = new RecoverViewModel(services.IsDemo, System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "Recover"));
        Proof = new ProofViewModel(services, () => Overview.Profile);
        Suggestions = new SuggestionsViewModel(
            new Noctera.Core.Suggestions.SuggestionOutbox(services.IsDemo
                ? System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "suggestions.json")
                : System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "suggestions.json")),
            services.IsDemo ? new Platform.DemoSuggestionSender() : new Platform.GoogleFormSender());
        Overview.Proof = Proof;
        _ = Proof.LoadAsync();

        Add("home", Overview);
        // Gaming tools and Creative tools live on two sides of the sidebar, so each can grow without crowding the other.
        // Your PC is shared: what keeps the whole PC healthy, whichever side you're on.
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
        Add("create", new SectionPage("create",
        [
            Tab("workmodes", "Work mode", WorkModes),
            Tab("snapshots", "Your projects", Snapshots),
            Tab("recover", "Recover", Recover),
        ]));
        Add("files", new SectionPage("files",
        [
            Tab("storage", "Storage", Storage),
            Tab("duplicates", "Duplicates", Duplicates),
        ]));
        Add("pc", new SectionPage("pc",
        [
            Tab("doctor", "Fixes", new DoctorPage(Overview)),
            Tab("cleanup", "Clean up", Cleanup),
            Tab("startup", "Start-up apps", StartupApps),
            Tab("quiet", "Quiet Windows", Quiet),
            Tab("drivers", "Drivers", Drivers),
            Tab("heat", "Heat check", Heat),
            // Shared drives is switched off for now (see Features); its page stays in the code.
            Tab("proof", "Before and after", Proof),
            Tab("restore", "Undo changes", RestorePoints),
        ]));
        Add("settings", settings);
        Add("suggestions", Suggestions);
        _where["overview"] = ("home", null);

        _allSections =
        [
            new("home", "Home", "Your PC at a glance", "M3,11 L12,3 L21,11 M5.5,9 L5.5,21 L18.5,21 L18.5,9 M10,21 L10,15 L14,15 L14,21"),
            new("play", "Play", "Game mode, game settings, FPS", "M6,8 L18,8 A4,4 0 0 1 22,12 L22,14 A3.5,3.5 0 0 1 15.5,15.5 L14.5,14 L9.5,14 L8.5,15.5 A3.5,3.5 0 0 1 2,14 L2,12 A4,4 0 0 1 6,8 Z M7,10 L7,13 M5.5,11.5 L8.5,11.5 M16,11 L16,11.1 M18,12.5 L18,12.6", Side.Gaming),
            new("network", "Network", "Ping and Wi-Fi, for online games", "M2,9.5 A15,15 0 0 1 22,9.5 M5.2,13 A10.5,10.5 0 0 1 18.8,13 M8.4,16.5 A5.5,5.5 0 0 1 15.6,16.5 M12,20 L12,20.1", Side.Gaming),
            new("create", "Create", "Work mode, your projects, recover", "M4,20 L4,16 L15,5 L19,9 L8,20 Z M13,7 L17,11 M4,20 L8,20", Side.Creative),
            new("files", "Files", "Storage and duplicates", "M3,6 L10,6 L12,8 L21,8 L21,19 L3,19 Z", Side.Creative),
            new("pc", "Your PC", "Fixes, clean up, drivers, heat, undo", "M3,4 L21,4 L21,16 L3,16 Z M9,20 L15,20 M12,16 L12,20"),
        ];
        Overview.Findings.CollectionChanged += (_, _) => _allSections.First(x => x.Key == "pc").NeedsAttention = Overview.HasFindings;
        _side = settings.Current.Side == "Creative" ? Side.Creative : Side.Gaming;
        Sections = _allSections;
        ShowSide();
        ChooseSideCommand = new RelayCommand(p => ChooseSide(p as string == "Creative" ? Side.Creative : Side.Gaming));

        _current = Overview;
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "home"));
    }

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
            foreach (var tab in section.Tabs) _where[tab.Key] = (key, tab.Key);
    }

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
    public DriversViewModel Drivers { get; }
    public PingViewModel Ping { get; }
    public WifiViewModel Wifi { get; }
    public HeatViewModel Heat { get; }
    public GamesViewModel Games { get; }
    public TuneUpViewModel TuneUp { get; }
    public GameReportsViewModel Reports { get; }
    public FpsHistoryViewModel FpsHistory { get; }
    public RecoverViewModel Recover { get; }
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
    /// <summary>The first-launch question "What do you mostly use this PC for?" is still waiting for an answer.</summary>
    public bool NeedsSide => Settings.Current.Side is null;
    public ICommand ChooseSideCommand { get; }
    public event Action? SideChanged;

    /// <summary>Switches the sidebar to Gaming or Creative tools, remembers it, and points the Drivers page at Game Ready or Studio.</summary>
    public void ChooseSide(Side side)
    {
        var changed = side != _side;
        _side = side;
        Settings.Save(Settings.Current with { Side = side.ToString() });
        Drivers.FollowSide(side == Side.Creative);
        ShowSide();
        if (changed && _where.TryGetValue(CurrentKey, out var w) && _allSections.FirstOrDefault(x => x.Key == w.Section) is { Side: { } own } && own != side)
            Navigate("home");
        foreach (var n in new[] { nameof(IsGaming), nameof(IsCreative), nameof(NeedsSide) }) Raise(n);
        SideChanged?.Invoke();
    }

    private void ShowSide()
    {
        foreach (var x in _allSections) x.IsShown = x.Side is null || x.Side == _side;
    }

    public object CurrentPage { get => _current; private set => Set(ref _current, value); }
    /// <summary>The section shown, for the sidebar highlight.</summary>
    public string CurrentKey { get => _currentKey; private set => Set(ref _currentKey, value); }

    /// <summary>Goes to a section ("speed") or straight to a page inside one ("cleanup").</summary>
    public void Navigate(string key)
    {
        if (key == "mode") key = IsGaming ? "gamemode" : "workmodes"; // Home's Work mode card: this side's mode
        // A link to the other side's tool (a tray note, a fix) switches the sidebar to that side.
        if (_where.TryGetValue(key, out var target) && _allSections.FirstOrDefault(x => x.Key == target.Section) is { Side: { } side } && side != _side)
            ChooseSide(side);
        if (!_where.TryGetValue(key, out var where) || !_pages.TryGetValue(where.Section, out var page)) return;
        var shown = page;
        if (page is SectionPage section)
        {
            var tab = where.Tab is null ? section.CurrentTab : section.Tabs.First(t => t.Key == where.Tab);
            section.Select(tab);
            shown = tab.Page;
        }

        if (shown is RestorePointsViewModel r) _ = r.LoadAsync();
        if (shown is OverviewViewModel or ProofViewModel) _ = Proof.CheckChangesAsync();
        if (shown is CleanupViewModel c) _ = c.OpenAsync();
        if (shown is WorkModesViewModel w) w.Open();
        if (shown is OverviewViewModel) Overview.ShowSide(IsGaming);
        if (shown is SnapshotsViewModel sn) sn.Open();
        if (shown is StartupAppsViewModel st) st.Open();
        if (shown is QuietWindowsViewModel qw) qw.Open();
        if (shown is DriversViewModel dv) dv.Open();
        if (shown is WifiViewModel wf) _ = wf.OpenAsync();
        if (shown is GamesViewModel g) g.Open(); else Games.Leave();
        if (shown is GameReportsViewModel gr) gr.Refresh();
        if (shown is FpsHistoryViewModel fh) _ = fh.LoadAsync();
        if (shown is RecoverViewModel rv) _ = rv.LoadAsync();
        if (shown is SharedDrivesViewModel sd) _ = sd.CheckAsync();
        if (shown is HeatViewModel h) h.Open(); else Heat.Leave();
        CurrentKey = where.Section;
        CurrentPage = page;
    }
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
