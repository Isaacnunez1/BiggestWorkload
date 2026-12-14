using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Hardware;
using Noctera.Core.WorkModes;

namespace Noctera.App.ViewModels;

/// <summary>
/// One of the two Work mode pages. The Gaming one starts by itself for games only; the Creative one for creative apps only.
/// Both share one controller, so only one mode runs at a time and everything it changed is put back when its app closes.
/// </summary>
public sealed class WorkModesViewModel : ObservableObject
{
    private readonly WorkModeController _controller;
    private readonly Func<HardwareProfile?> _profile;
    private readonly bool _demo;
    private readonly IWindowInfo _windows;
    private readonly SettingsViewModel _settings;
    private readonly Dictionary<int, (TimeSpan Cpu, DateTime At)> _lastCpu = [];

    public WorkModesViewModel(AppServices services, Func<HardwareProfile?> profile, WorkModeKind kind, SettingsViewModel settings, Action<string> navigate)
    {
        Kind = kind;
        _controller = services.WorkModes;
        _profile = profile;
        _demo = services.IsDemo;
        _windows = services.Windows;
        _settings = settings;
        _controller.Changed += () => Application.Current?.Dispatcher.BeginInvoke(Refresh);
        services.Watcher.Changed += _ => UpdateActivity(); // every few seconds: how busy each window is
        DriversCommand = new RelayCommand(_ => navigate("drivers"));
        ProjectsCommand = new RelayCommand(_ => navigate("snapshots"));
        Refresh();
    }

    public WorkModeKind Kind { get; }
    public bool IsCreative => Kind == WorkModeKind.Creative;
    public bool IsGaming => Kind == WorkModeKind.Gaming;
    public string TitleWord => IsGaming ? "Game" : "Work";
    public string Intro => IsGaming
        ? "When a game starts, it goes first and the rest of the PC steps aside: the fastest power plan, sync apps waiting, steady Wi-Fi. It starts by itself, only for games, and when the game closes everything returns exactly as it was."
        : "When a creative app opens, it goes first and the rest of the PC steps aside, and you can put one open file ahead of the others. It starts by itself, only for creative apps, and when the app closes everything returns exactly as it was.";
    public string SwitchName => IsGaming ? "Game mode switch" : "Work mode switch";
    public ICommand DriversCommand { get; }
    public ICommand ProjectsCommand { get; }
    /// <summary>Which NVIDIA drivers suit this mode; the Drivers page follows the side.</summary>
    public string DriverText => IsGaming
        ? "Game Ready graphics drivers: out first, with fixes for new games. Drivers in Your PC follows this side."
        : "Studio graphics drivers: tested for creative apps. Drivers in Your PC follows this side.";

    // The Gaming page also holds the switches that only matter while a game runs.
    public bool SteadyWifi
    {
        get => _settings.Current.SteadyWifi;
        set { _settings.Save(_settings.Current with { SteadyWifi = value }); Raise(); }
    }
    public bool FpsOverlay
    {
        get => _settings.Current.FpsOverlay;
        set { _settings.Save(_settings.Current with { FpsOverlay = value }); Raise(); }
    }

    /// <summary>The app's windows, when it has more than one (Rhino opens each file in its own).</summary>
    public ObservableCollection<FocusItem> Windows { get; } = [];
    public bool HasWindows => Windows.Count > 1;
    public string FocusIntro => Mine is { } s
        ? $"{s.Trigger} has {Format.Count(Windows.Count).ToLowerInvariant()} windows open. Focus one and it gets the fastest cores; the others wait in Windows' efficiency mode until you release it or close that file."
        : "";

    private void RebuildWindows()
    {
        var s = IsCreative ? Mine : null;
        var procs = s?.AppProcesses ?? [];
        if (!procs.Select(p => p.Pid).SequenceEqual(Windows.Select(w => w.Pid)))
        {
            Windows.Clear();
            foreach (var p in procs.OrderBy(p => p.Pid))
                Windows.Add(new FocusItem(p.Pid, Clean(_windows.Title(p.Pid), s!.Trigger, p.Pid), Focus, Release));
        }
        foreach (var w in Windows) w.IsFocused = s?.FocusPid == w.Pid;
        UpdateActivity();
        Raise(nameof(HasWindows));
        Raise(nameof(FocusIntro));
    }

    /// <summary>"Chair.3dm (36 MB) - Rhino 8 Commercial - Top" → "Chair.3dm (36 MB)".</summary>
    private static string Clean(string? title, string app, int pid)
    {
        if (string.IsNullOrWhiteSpace(title)) return $"{app} window {pid}";
        var cut = title.IndexOf(" - ", StringComparison.Ordinal);
        var name = cut > 0 ? title[..cut] : title;
        return name.Length > 70 ? name[..67] + "…" : name;
    }

    private void UpdateActivity()
    {
        if (Windows.Count < 2) return;
        var now = DateTime.UtcNow;
        foreach (var w in Windows)
        {
            if (_windows.CpuTime(w.Pid) is not { } cpu) { w.Activity = "Closing…"; continue; }
            if (_lastCpu.TryGetValue(w.Pid, out var last) && now > last.At)
            {
                var cores = (cpu - last.Cpu).TotalSeconds / (now - last.At).TotalSeconds;
                w.Activity = cores < 0.15 ? "Idle" : cores < 1.5 ? "Working · about 1 core" : $"Working hard · about {cores:0} cores";
                w.IsBusy = cores >= 0.15;
            }
            _lastCpu[w.Pid] = (cpu, now);
        }
    }

    private void Focus(int pid) => _ = Task.Run(() => _controller.Focus(pid));
    private void Release() => _ = Task.Run(_controller.Release);

    private WorkModeSettings S => _controller.Settings;

    /// <summary>The session, when it is this page's kind.</summary>
    private WorkModeSession? Mine => _controller.Session is { } s && s.Kind == Kind ? s : null;

    public bool Enabled
    {
        get => IsGaming ? S.Games : S.Creative;
        set
        {
            _controller.UpdateSettings(IsGaming ? S with { Games = value } : S with { Creative = value });
            if (!value && Mine is not null) _ = Task.Run(_controller.Stop); // puts everything back straight away
        }
    }

    public bool RaisePriority { get => S.RaisePriority; set => _controller.UpdateSettings(S with { RaisePriority = value }); }
    public bool PowerPlan { get => S.PowerPlan; set => _controller.UpdateSettings(S with { PowerPlan = value }); }
    public bool QuietBackground { get => S.QuietBackground; set => _controller.UpdateSettings(S with { QuietBackground = value }); }

    public ObservableCollection<WorkModeAppItem> Apps { get; } = [];
    public ObservableCollection<string> Details { get; } = [];
    public ObservableCollection<WorkModeHistoryItem> History { get; } = [];

    public bool IsActive => Mine is not null;
    public bool HasApps => Apps.Count > 0;
    public bool HasHistory => History.Count > 0;

    private bool _showHistory;
    /// <summary>The Recent list starts folded away; its header opens it.</summary>
    public bool ShowHistory { get => _showHistory; set { Set(ref _showHistory, value); Raise(nameof(HistoryArrowAngle)); } }
    public double HistoryArrowAngle => ShowHistory ? 180 : 0;
    public string HistoryHeading => $"RECENT · {History.Count}";
    public System.Windows.Input.ICommand ToggleHistoryCommand => _toggleHistory ??= new RelayCommand(_ => ShowHistory = !ShowHistory);
    private System.Windows.Input.ICommand? _toggleHistory;
    public string SwitchText => Enabled ? "ON" : "OFF";
    public string BackgroundList => string.Join(", ", BackgroundApps.Known.Values.Distinct());

    public string Status
    {
        get
        {
            if (Mine is { } s) return $"Active for {s.Trigger} since {s.Since.LocalDateTime:HH:mm}.";
            if (!Enabled) return IsGaming ? "Off. Nothing changes when a game starts." : "Off. Nothing changes when your apps open.";
            if (IsGaming) return "On. Starts by itself when a game runs.";
            var names = Apps.Where(a => a.IsOn).Select(a => a.Name).Take(3).ToList();
            return names.Count == 0 ? "On. Waiting for a creative app you choose below." : $"On. Starts by itself for {string.Join(", ", names)}.";
        }
    }

    /// <summary>Refreshes the list of apps when the page opens, in case a scan found new ones.</summary>
    public void Open() => Refresh();

    private void Refresh()
    {
        var found = IsCreative ? (_profile()?.Apps ?? []).Where(a => a.Category != AppCategory.Gaming).Select(a => a.Name).ToList() : [];
        if (!found.SequenceEqual(Apps.Select(a => a.Name)))
        {
            Apps.Clear();
            foreach (var name in found) Apps.Add(new WorkModeAppItem(name, !S.ExcludedApps.Contains(name), SetApp));
        }

        RebuildWindows();
        Details.Clear();
        if (Mine is { } s)
        {
            if (s.Raised.Count > 0) Details.Add($"{s.Trigger} runs ahead of your other programs (above-normal priority).");
            Details.Add(s.SetPlanName is { } plan
                ? $"Power plan set to {plan}, from {s.PreviousPlanName}."
                : S.PowerPlan ? "Power plan left as it was: already the fastest, on battery, or this PC has no faster plan." : "Power plan left as it was.");
            if (s.FocusPid is { } f)
                Details.Add($"Focused on {Windows.FirstOrDefault(w => w.Pid == f)?.Title ?? "one window"}. The other {s.Trigger} windows wait in efficiency mode.");
            var quiet = s.Lowered.Select(l => BackgroundApps.Known.GetValueOrDefault(l.ExeName, l.ExeName)).Distinct().ToList();
            if (quiet.Count > 0) Details.Add($"Stepped aside: {string.Join(", ", quiet)}. Still running, just after your app.");
        }

        History.Clear();
        foreach (var h in new WorkModeHistoryReader(_controller).Read(Kind)) History.Add(h);

        foreach (var n in new[] { nameof(Enabled), nameof(SteadyWifi), nameof(FpsOverlay), nameof(RaisePriority), nameof(PowerPlan), nameof(QuietBackground),
                     nameof(IsActive), nameof(HasApps), nameof(HasHistory), nameof(HistoryHeading), nameof(SwitchText), nameof(Status) })
            Raise(n);
    }

    private void SetApp(string name, bool on)
    {
        var excluded = new HashSet<string>(S.ExcludedApps);
        if (on) excluded.Remove(name); else excluded.Add(name);
        _controller.UpdateSettings(S with { ExcludedApps = excluded });
    }
}

public sealed class WorkModeAppItem(string name, bool isOn, Action<string, bool> changed) : ObservableObject
{
    private bool _isOn = isOn;
    public string Name { get; } = name;
    public bool IsOn { get => _isOn; set { if (Set(ref _isOn, value)) changed(Name, value); } }
}

public sealed class FocusItem : ObservableObject
{
    private bool _isFocused;
    private bool _isBusy;
    private string _activity = "Measuring…";

    public FocusItem(int pid, string title, Action<int> focus, Action release)
    {
        Pid = pid;
        Title = title;
        FocusCommand = new RelayCommand(() => focus(Pid));
        ReleaseCommand = new RelayCommand(release);
    }

    public int Pid { get; }
    public string Title { get; }
    public string FocusName => "Focus " + Title;
    public ICommand FocusCommand { get; }
    public ICommand ReleaseCommand { get; }
    public bool IsFocused { get => _isFocused; set => Set(ref _isFocused, value); }
    public bool IsBusy { get => _isBusy; set => Set(ref _isBusy, value); }
    public string Activity { get => _activity; set => Set(ref _activity, value); }
}

public sealed record WorkModeHistoryItem(string Trigger, string When, string Length);

internal sealed class WorkModeHistoryReader(WorkModeController controller)
{
    public IEnumerable<WorkModeHistoryItem> Read(WorkModeKind kind) => controller.History.Where(h => h.Kind == kind).Take(8).Select(h =>
    {
        var span = h.Ended - h.Started;
        var length = span.TotalMinutes < 1 ? "under a minute"
            : span.TotalHours < 1 ? $"{(int)span.TotalMinutes} min"
            : $"{(int)span.TotalHours} h {span.Minutes} min";
        return new WorkModeHistoryItem(h.Trigger, h.Started.LocalDateTime.ToString("d MMM · HH:mm"), length);
    });
}
