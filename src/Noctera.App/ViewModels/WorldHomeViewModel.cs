using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows.Input;
using Noctera.Core.Recap;
using Noctera.Core.Sensors;

namespace Noctera.App.ViewModels;

/// <summary>One line of "Ready to play" / "Ready to create": a check, where it stands, and where to fix it.</summary>
public sealed class ReadyItem(string label, string key, Action<string> navigate, bool neutral = false) : ObservableObject
{
    /// <summary>A check that only informs (ping): not having it doesn't make the PC less ready.</summary>
    public bool Neutral { get; } = neutral;
    private bool? _good;
    private string _status = "";
    public string Label { get; } = label;
    public string Status { get => _status; private set => Set(ref _status, value); }
    /// <summary>True: ready. False: something to do. Null: not known yet.</summary>
    public bool? Good { get => _good; private set { Set(ref _good, value); Raise(nameof(IsGood)); Raise(nameof(IsBad)); } }
    public bool IsGood => Good == true;
    public bool IsBad => Good == false;
    public string GoName => $"Open {Label}";
    public ICommand GoCommand { get; } = new RelayCommand(() => navigate(key));

    public void Update((bool? Good, string Text) state)
    {
        Good = state.Good;
        Status = state.Text;
    }
}

/// <summary>A file chosen for auto-save, with its newest copy.</summary>
public sealed record ProjectLine(string Name, string When, string Path);

/// <summary>
/// The Lobby (the Arena's home) and the Atelier (the Studio's). Each leads with its own world: whether it's ready,
/// your games or your projects, and only the fixes that matter there. The machine's parts and the Hallmark sit below.
/// The page as it was before (the same for both worlds) is still there: <see cref="MainViewModel.WorldHomes"/> brings it back.
/// </summary>
public sealed class WorldHomeViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly DriversViewModel _drivers;
    private readonly PingViewModel _ping;
    private readonly Action<string> _navigate;

    public WorldHomeViewModel(bool gaming, AppServices services, OverviewViewModel overview, DriversViewModel drivers, PingViewModel ping, AfinaTotalsViewModel totals, Action<string> navigate)
    {
        Totals = totals;
        IsGaming = gaming;
        _services = services;
        Overview = overview;
        _drivers = drivers;
        _ping = ping;
        _navigate = navigate;
        Ready =
        [
            new ReadyItem(gaming ? "Game mode" : "Work mode", "mode", navigate),
            new ReadyItem(gaming ? "Game Ready driver" : "Studio driver", "drivers", navigate),
            new ReadyItem("Temperature", "heat", navigate),
            gaming ? new ReadyItem("Ping", "ping", navigate, neutral: true) : new ReadyItem("Drive space", "storage", navigate),
        ];
        GoCommand = new RelayCommand(p => navigate(p as string ?? "home"));
        overview.Findings.CollectionChanged += (_, _) => RefreshFixes();
        overview.WeekChanged += () => RaiseAll();
        drivers.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(DriversViewModel.NvidiaStatus)) Refresh(); };
        ping.PropertyChanged += (_, e) => { if (e.PropertyName is nameof(PingViewModel.Title)) Refresh(); };
        services.Snapshots.Changed += () => { if (!IsGaming) Refresh(); };
    }

    public bool IsGaming { get; }
    public bool IsCreative => !IsGaming;
    public OverviewViewModel Overview { get; }
    public AfinaTotalsViewModel Totals { get; }
    public ICommand GoCommand { get; }

    // Headline
    public string Headline => AllReady ? "Ready to" : "Almost ready to";
    public string HeadlineAccent => IsGaming ? "play." : "create.";
    public string Subline
    {
        get
        {
            var known = Ready.Where(r => r.Good is not null).ToList();
            var todo = Ready.Where(r => r.IsBad).ToList();
            if (known.Count == 0) return IsGaming ? "Checking your PC for games…" : "Checking your PC for your work…";
            var ready = $"{Ready.Count(r => r.IsGood)} of {Ready.Count} ready";
            // Labels and statuses keep their own words (and capitals), so the Spanish screen can translate each.
            if (todo.Count > 0) return $"{ready}. Next: {todo[0].Label} — {todo[0].Status}.";
            if (AllReady) return IsGaming ? "All four checks pass. Your PC is set for games." : "All four checks pass. Your PC is set for your work.";
            var unchecked_ = Ready.Where(r => r.Good is null && !r.Neutral).Select(r => r.Label).ToList();
            return unchecked_.Count == 0 ? $"{ready}." : $"{ready}. Still to check: {string.Join(", ", unchecked_)}.";
        }
    }
    // Ready only when every check has passed; one not run yet (a driver not scanned) still reads "Almost".
    // A neutral check (ping, which says nothing good or bad on its own) doesn't hold it back.
    private bool AllReady => Ready.All(r => r.IsGood || (r.Neutral && r.Good is null));

    public IReadOnlyList<ReadyItem> Ready { get; }
    public string ReadyTitle => IsGaming ? "READY TO PLAY" : "READY TO CREATE";

    // The Arena: your games.
    public string LastGameTitle => WorldHome.LastGame(Sessions) is { } g ? g.Game : "No game yet";
    public string LastGameText => WorldHome.LastGame(Sessions) is { } g
        ? $"{When(g.Ended)} · {Format.Duration(g.Length)}" + (g.Frames is { AvgFps: > 0 } f ? $" · {f.AvgFps:0} FPS average" : "")
        : "Play a game and Noctera reports how it ran: frame rate, heat and what held it back.";
    public string GainValue => WorldHome.FpsGain(Sessions) is { } g ? $"+{g.To - g.From:0} FPS" : "–";
    public string GainText => WorldHome.FpsGain(Sessions) is { } g ? $"{g.Game}, {g.From:0} → {g.To:0}" : "Measured over two sessions of a game";
    public string PlayValue => Overview.Week is { PlayTime.TotalMinutes: >= 1 } w ? Format.Duration(w.PlayTime) : "–";

    // The Studio: your projects.
    public ObservableCollection<ProjectLine> Projects { get; } = [];
    public bool HasProjects => Projects.Count > 0;
    public string ProjectsText => _services.Snapshots.Settings switch
    {
        { AutoSaveOpen: false, AutoSaveFiles.Count: 0 } => "Turn on auto-save, and Noctera copies what you're working on on a timer and the moment an app looks like it may crash.",
        var s when _services.Snapshots.AutoSaveTargets().Count == 0 =>
            $"Open a project and Noctera copies it every {SnapshotsViewModel.IntervalText(Core.Snapshots.AutoSaveIntervals.Normalize(s.IntervalMinutes))} while it changes, wherever it's saved.",
        var s => $"Copied every {SnapshotsViewModel.IntervalText(Core.Snapshots.AutoSaveIntervals.Normalize(s.IntervalMinutes))} while they change. " + (s.CrashGuard ? "Crash guard is on." : "Crash guard is off.")
                 + (_services.Snapshots.RhinoRunning().Count > 0 ? " The Rhino plug-in is connected." : ""),
    };
    public string CopiesValue => Overview.Week is { Copies: > 0 } w ? w.Copies.ToString() : "–";
    /// <summary>When auto-save last kept a copy: today's time, or the day. Shows it is working.</summary>
    public string LastCopyValue
    {
        get
        {
            var newest = _services.Snapshots.Store.List().Concat(_services.Snapshots.CrashStore.List())
                .Select(f => f.Versions[0].TakenAt).DefaultIfEmpty(DateTime.MinValue).Max();
            return newest == DateTime.MinValue ? "–" : newest.Date == DateTime.Today ? newest.ToString("HH:mm") : newest.ToString("d MMM");
        }
    }

    // Fixes for this world only.
    public ObservableCollection<FindingItem> Fixes { get; } = [];
    public bool HasFixes => Fixes.Count > 0;
    public string FixesTitle => IsGaming ? "Fixes for games" : "Fixes for your work";

    private IReadOnlyList<GameSession> _sessions = [];
    private IEnumerable<GameSession> Sessions => _sessions;

    private static string When(DateTimeOffset t)
    {
        var days = (DateTime.Today - t.LocalDateTime.Date).Days;
        return days switch { 0 => "Today", 1 => "Yesterday", < 7 => t.LocalDateTime.ToString("dddd"), _ => t.LocalDateTime.ToString("d MMM") };
    }

    /// <summary>Called when the page is shown, and when what it shows changes.</summary>
    public void Refresh()
    {
        _ = Totals.RefreshAsync();
        _drivers.EnsureChecked();
        if (IsGaming) _sessions = _services.Sessions.History;
        var mode = _services.WorkModes.Settings;
        var on = IsGaming ? mode.Games : mode.Creative;
        Ready[0].Update((on, on ? (IsGaming ? "On, starts with each game" : "On, starts with your apps") : "Off"));
        Ready[1].Update(_drivers.Readiness);
        var heat = _services.HeatWatch.Latest;
        Ready[2].Update(heat is { Level: >= HeatLevel.Hot } h && DateTimeOffset.Now - h.At < TimeSpan.FromMinutes(30) ? (false, h.Title) : (true, "Cool"));
        if (IsGaming)
            Ready[3].Update(_ping.HasResult ? (null, _ping.Title) : (null, "Not checked yet"));
        else
        {
            var system = Overview.Profile?.Drives.FirstOrDefault(d => d.IsSystem);
            Ready[3].Update(system is { SizeBytes: > 0 } d
                ? (d.FreeBytes >= d.SizeBytes * 0.15, $"{d.Letter} {(double)(d.SizeBytes - d.FreeBytes) / d.SizeBytes:P0} full")
                : (null, "Not scanned yet"));
        }
        if (!IsGaming) RefreshProjects();
        RefreshFixes();
        RaiseAll();
    }

    private void RefreshProjects()
    {
        Projects.Clear();
        var store = _services.Snapshots.Store;
        var kept = store.List().ToDictionary(f => f.Source, StringComparer.OrdinalIgnoreCase);
        foreach (var f in _services.Snapshots.AutoSaveTargets().Take(4))
            Projects.Add(new ProjectLine(Path.GetFileName(f),
                kept.TryGetValue(f, out var k) ? $"Copied {Format.Ago(k.Versions[0].TakenAt)}" : "No copy yet", f));
    }

    private void RefreshFixes()
    {
        Fixes.Clear();
        foreach (var f in Overview.Findings.Where(f => WorldHome.Belongs(f.Finding.RuleId, IsGaming))) Fixes.Add(f);
        Raise(nameof(HasFixes));
    }

    private void RaiseAll()
    {
        foreach (var n in new[] { nameof(Headline), nameof(Subline), nameof(LastGameTitle), nameof(LastGameText), nameof(GainValue), nameof(GainText),
                     nameof(PlayValue), nameof(HasProjects), nameof(ProjectsText), nameof(CopiesValue), nameof(LastCopyValue) }) Raise(n);
    }
}
