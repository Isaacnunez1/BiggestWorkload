using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;

public sealed record NavItem(string Key, string Label);

/// <summary>A page the suite will have but version 1 does not: says what it will do, honestly.</summary>
public sealed record ComingSoonPage(string Section, string Title, string TitleAccent, string Description, IReadOnlyList<string> Points);

/// <summary>Shows the PC Doctor list across the whole page.</summary>
public sealed record DoctorPage(OverviewViewModel Overview);

public sealed class MainViewModel : ObservableObject
{
    private readonly Dictionary<string, object> _pages = new();
    private object _current;
    private string _currentKey = "overview";

    public MainViewModel(AppServices services, SettingsViewModel settings)
    {
        Services = services;
        Settings = settings;
        _pages["settings"] = settings;
        Overview = new OverviewViewModel(services, Navigate);
        RestorePoints = new RestorePointsViewModel(services);

        _pages["overview"] = Overview;
        _pages["doctor"] = new DoctorPage(Overview);
        _pages["restore"] = RestorePoints;
        Cleanup = new CleanupViewModel(services, Overview.RefreshHardwareAsync);
        _pages["cleanup"] = Cleanup;
        WorkModes = new WorkModesViewModel(services, () => Overview.Profile);
        _pages["workmodes"] = WorkModes;
        Snapshots = new SnapshotsViewModel(services.Snapshots, services.IsDemo);
        _pages["snapshots"] = Snapshots;
        StartupApps = new StartupAppsViewModel(services);
        _pages["startup"] = StartupApps;
        Heat = new HeatViewModel(services);
        _pages["heat"] = Heat;
        Proof = new ProofViewModel(services, () => Overview.Profile);
        Overview.Proof = Proof;
        _pages["proof"] = Proof;
        _ = Proof.LoadAsync();

        _current = Overview;
        NavigateCommand = new RelayCommand(p => Navigate(p as string ?? "overview"));
    }

    public AppServices Services { get; }
    public OverviewViewModel Overview { get; }
    public RestorePointsViewModel RestorePoints { get; }
    public CleanupViewModel Cleanup { get; }
    public ProofViewModel Proof { get; }
    public WorkModesViewModel WorkModes { get; }
    public SettingsViewModel Settings { get; }
    public SnapshotsViewModel Snapshots { get; }
    public StartupAppsViewModel StartupApps { get; }
    public HeatViewModel Heat { get; }
    public ICommand NavigateCommand { get; }

    public ObservableCollection<NavItem> OptimizerPages { get; } =
    [
        new("overview", "Overview"),
        new("doctor", "PC Doctor"),
        new("cleanup", "Clean up"),
        new("workmodes", "Work modes"),
        new("snapshots", "Snapshots"),
        new("startup", "Start-up apps"),
        new("heat", "Temperatures"),
        new("proof", "Proof"),
        new("restore", "Restore points"),
    ];

    public object CurrentPage { get => _current; private set => Set(ref _current, value); }
    public string CurrentKey { get => _currentKey; private set => Set(ref _currentKey, value); }

    public void Navigate(string key)
    {
        if (!_pages.TryGetValue(key, out var page)) return;
        if (page is RestorePointsViewModel r) _ = r.LoadAsync();
        if (page is CleanupViewModel c) _ = c.OpenAsync();
        if (page is WorkModesViewModel w) w.Open();
        if (page is SnapshotsViewModel sn) sn.Open();
        if (page is StartupAppsViewModel st) st.Open();
        if (page is HeatViewModel h) h.Open(); else Heat.Leave();
        CurrentKey = key;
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
