using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.Core.Doctor;
using Noctera.Core.Hardware;

namespace Noctera.App.ViewModels;

/// <summary>One tile of the spec strip. A tile with several pages (one per drive) gets a small arrow to step through them.</summary>
public sealed class SpecItem : ObservableObject
{
    public sealed record Page(string Value, string Note, bool NeedsAttention);

    private readonly IReadOnlyList<Page> _pages;
    private int _index;

    public SpecItem(string label, string value, string note, bool needsAttention, bool isFirst)
        : this(label, [new Page(value, note, needsAttention)], isFirst) { }

    public SpecItem(string label, IReadOnlyList<Page> pages, bool isFirst)
    {
        Label = label;
        IsFirst = isFirst;
        _pages = pages.Count == 0 ? [new Page("Not found", "", false)] : pages;
        NextCommand = new RelayCommand(_ => Go(+1));
        PreviousCommand = new RelayCommand(_ => Go(-1));
    }

    private void Go(int step)
    {
        _index = (_index + step + _pages.Count) % _pages.Count;
        Raise(nameof(Value)); Raise(nameof(Note)); Raise(nameof(NeedsAttention)); Raise(nameof(PageText));
    }

    public string Label { get; }
    public bool IsFirst { get; }
    public string Value => _pages[_index].Value;
    public string Note => _pages[_index].Note;
    public bool NeedsAttention => _pages[_index].NeedsAttention;
    public bool CanCycle => _pages.Count > 1;
    public string PageText => $"{_index + 1}/{_pages.Count}";
    public string NextName => $"Next {Label.ToLowerInvariant()}";
    public string PreviousName => $"Previous {Label.ToLowerInvariant()}";
    public RelayCommand NextCommand { get; }
    public RelayCommand PreviousCommand { get; }
}

/// <summary>The Optimizer's overview and PC Doctor screens share this state.</summary>
public sealed class OverviewViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Action<string> _navigate;
    private readonly DispatcherTimer _clock;
    private HashSet<string> _openApps = [];
    private HardwareProfile? _profile;
    private bool _isScanning;
    private string _headline = "Your machine,";
    private string _headlineAccent = "awaiting a first look.";
    private string _subline = "Noctera reads your hardware and finds what is holding it back. It changes nothing until you ask.";
    private string _lastScan = "Not scanned yet";
    private string? _message;
    private string _workModeApp = "";

    public OverviewViewModel(AppServices services, Action<string> navigate)
    {
        _services = services;
        _navigate = navigate;
        ScanCommand = new AsyncCommand(ScanAsync, () => !IsScanning);
        PcCardCommand = new AsyncCommand(ShowPcCardAsync, () => _profile is not null);
        ShareWeekCommand = new AsyncCommand(ShowWeekAsync);
        WrappedCommand = new AsyncCommand(ShowWrappedAsync);
        RefineAllCommand = new AsyncCommand(RefineAllAsync, () => !IsScanning && Findings.Any(f => f.CanRefineNow));
        GoCommand = new RelayCommand(p => _navigate(p as string ?? "overview"));
        TakeAnotherCommand = new RelayCommand(_ =>
        {
            _navigate("proof");
            if (Proof is not null) _ = Proof.TakeNowAsync();
        });
        DismissMessageCommand = new RelayCommand(() => Message = null);
        _clock = new DispatcherTimer { Interval = TimeSpan.FromSeconds(30) };
        _clock.Tick += (_, _) => UpdateClock();
        _clock.Start();
        // Notices when you switch creative apps, without a full scan. Not in demo mode: the sample PC's apps are made up.
        if (!services.IsDemo) services.Watcher.Changed += OnRunningChanged;
        services.WorkModes.Changed += () => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            Raise(nameof(WorkModeText));
            Raise(nameof(WorkModeBadge));
        });
    }

    // What Noctera itself has seen open on this PC, for the Work mode card. Windows' own usage records are not used
    // there: they can say an app was used today when it wasn't (one PC showed "Blender · used today" for an app untouched in a year).
    private string? _inUse;
    private (string Name, DateTime When)? _lastSeen;

    private void OnRunningChanged(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        // A game first (it's what gets priority), else the creative app opened last.
        var game = running.FirstOrDefault(Noctera.Core.WorkModes.GameDetector.IsGame);
        var creative = running.Select(p => AppCatalog.ByExe(p.ExeName)).LastOrDefault(k => k is not null && k.Category != AppCategory.Gaming);
        var inUse = game is not null ? Noctera.Core.WorkModes.GameDetector.NameOf(game) : creative?.Name;
        if (inUse != _inUse)
        {
            if (_inUse is not null) _lastSeen = (_inUse, DateTime.Now);
            _inUse = inUse;
            System.Windows.Application.Current?.Dispatcher.BeginInvoke(UpdateWorkModeBadge);
        }

        if (_profile is null || IsScanning) return;
        var known = running.Where(p => AppCatalog.ByExe(p.ExeName) is not null).ToList();
        var names = known.Select(p => AppCatalog.ByExe(p.ExeName)!.Name).ToHashSet();
        if (names.SetEquals(_openApps)) return;
        _openApps = names;
        _profile = _profile with { Apps = AppCatalog.WithRunning(_profile.Apps, known.Select(p => p.Path ?? p.ExeName), DateTime.Now) };
        UpdateWorkMode();
    }

    public ObservableCollection<SpecItem> Specs { get; } = [];
    public ObservableCollection<FindingItem> Findings { get; } = [];

    public ICommand ScanCommand { get; }
    public ICommand PcCardCommand { get; }
    public ICommand ShareWeekCommand { get; }
    public ICommand WrappedCommand { get; }
    /// <summary>The year Wrapped is for: shown from 1 December to 15 January, and always in the demo.</summary>
    /// <summary>Wrapped is switched off for now (it felt out of place); the code stays for a better version later.</summary>
    public const bool WrappedOn = false;
    private int? WrappedYear => !WrappedOn ? null : Noctera.Core.Recap.Wrapped.SeasonYear(DateTime.Today) ?? (_services.IsDemo ? DateTime.Today.Year : null);
    public bool HasWrapped => WrappedYear is not null;
    public string WrappedText => WrappedYear is { } y ? string.Format(Noctera.Core.Localization.Translator.T("{0} WRAPPED"), y) : "";

    /// <summary>Noctera Wrapped: the year on this PC, as a wide picture and a story-size one.</summary>
    public async Task ShowWrappedAsync()
    {
        if (WrappedYear is not { } year) return;
        var w = await Platform.Recaps.BuildWrappedAsync(_services, year);
        var wide = await Views.WrappedCard.RenderWideAsync(w);
        var tall = await Views.WrappedCard.RenderTallAsync(w);
        new Views.WrappedWindow(wide, tall, year, _services.IsDemo) { Owner = System.Windows.Application.Current.MainWindow }.Show();
    }

    // This week, for the Home card.
    private Noctera.Core.Recap.WeeklyRecap? _week;
    public Noctera.Core.Recap.WeeklyRecap? Week => _week;
    /// <summary>Raised when the week's figures are read again, for the Lobby and the Atelier.</summary>
    public event Action? WeekChanged;
    public string WeekPlay => _week is { PlayTime.TotalMinutes: >= 1 } w ? Format.Duration(w.PlayTime) : "–";
    public string WeekFreed => _week is { BytesFreed: > 0 } w ? Format.Bytes(w.BytesFreed) : "–";
    public string WeekChanges => _week?.Changes.ToString() ?? "–";
    public string WeekText => _week is null ? "" : Platform.Recaps.Summary(_week);

    public async Task RefreshWeekAsync()
    {
        try { _week = await Platform.Recaps.BuildAsync(_services); }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { return; }
        WeekChanged?.Invoke();
        Raise(nameof(WeekPlay));
        Raise(nameof(WeekFreed));
        Raise(nameof(WeekChanges));
        Raise(nameof(WeekText));
    }

    /// <summary>The week as a picture, like the Hallmark.</summary>
    public async Task ShowWeekAsync()
    {
        await RefreshWeekAsync();
        if (_week is null) return;
        var image = await Views.PcCard.RenderAsync(Views.PcCardData.FromRecap(_week));
        new Views.PcCardWindow(image, _services.IsDemo, "Weekly recap", "YOUR WEEK") { Owner = System.Windows.Application.Current.MainWindow }.Show();
    }
    public ICommand RefineAllCommand { get; }
    public ICommand GoCommand { get; }
    public ICommand TakeAnotherCommand { get; }
    public ICommand DismissMessageCommand { get; }

    public bool IsDemo => _services.IsDemo;
    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }
    public bool HasScanned => _profile is not null;
    public bool HasFindings => Findings.Count > 0;
    public bool IsClean => HasScanned && Findings.Count == 0;
    public string Headline { get => _headline; private set => Set(ref _headline, value); }
    public string HeadlineAccent { get => _headlineAccent; private set => Set(ref _headlineAccent, value); }
    public string Subline { get => _subline; private set => Set(ref _subline, value); }
    public string LastScan { get => _lastScan; private set => Set(ref _lastScan, value); }
    public string? Message { get => _message; set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => !string.IsNullOrEmpty(Message);
    public string WorkModeApp { get => _workModeApp; private set => Set(ref _workModeApp, value); }
    public bool HasWorkModeApp => WorkModeBadge.Length > 0;
    public string WorkModeBadge { get; private set; } = "GAMES · CREATIVE APPS";
    public string WorkModeText
    {
        get
        {
            var w = _services.WorkModes;
            var kind = _gaming ? Noctera.Core.WorkModes.WorkModeKind.Gaming : Noctera.Core.WorkModes.WorkModeKind.Creative;
            var on = _gaming ? w.Settings.Games : w.Settings.Creative;
            var text = w.Session is { } s && s.Kind == kind
                ? $"Active for {s.Trigger} since {s.Since.LocalDateTime:HH:mm}. Everything returns as it was when it closes."
                : _gaming
                    ? on ? "On. When a game starts, it goes first: the fastest power plan, sync apps waiting, steady Wi-Fi. All restored when it closes." : "Off. Turn it on and your games go first whenever they run."
                    : on ? "On. When a creative app opens, it goes first and the rest of the PC steps aside. All restored when it closes." : "Off. Turn it on and your creative apps go first whenever they're open.";
            if (_gaming && _services.Sessions.History.FirstOrDefault(g => g.Frames is not null) is { Frames: { } f } last)
                text += $" Last measured: {last.Game}, {f.AvgFps:0} FPS on average, {f.Smoothness.ToLowerInvariant()}.";
            return text;
        }
    }

    // Home follows the side: the Gaming side shows Game mode and frame rates, the Creative side Work mode and your projects.
    private bool _gaming = true;
    public string ModeTitle => _gaming ? "Game mode" : "Work mode";
    public string ModeLink => _gaming ? "ABOUT GAME MODE" : "ABOUT WORK MODE";
    public string SideLink => _gaming ? "FPS HISTORY" : "YOUR PROJECTS";
    public string SideKey => _gaming ? "fps" : "snapshots";
    public void ShowSide(bool gaming)
    {
        _gaming = gaming;
        foreach (var n in new[] { nameof(ModeTitle), nameof(ModeLink), nameof(SideLink), nameof(SideKey), nameof(WorkModeText) }) Raise(n);
    }

    private static string DaysAgo(DateTime d) => (DateTime.Today - d.Date).Days switch
    {
        1 => "yesterday",
        var n => $"{n} days ago",
    };

    /// <summary>The PC as last scanned, or null before the first scan finishes.</summary>
    public HardwareProfile? Profile => _profile;

    /// <summary>Proof's latest numbers, for the Overview card.</summary>
    public ProofViewModel? Proof { get; set; }

    public async Task ScanAsync()
    {
        IsScanning = true;
        Message = null;
        Subline = "Reading the processor, graphics, memory, drives and displays…";
        try
        {
            _profile = await _services.Scanner.ScanAsync();
            Show(_services.Doctor.Examine(_profile));
        }
        catch (Exception e)
        {
            Message = "The scan could not finish: " + e.Message;
            Subline = "Try scanning again. Nothing on this PC was changed.";
        }
        finally
        {
            IsScanning = false;
            UpdateClock();
        }
        await RefreshWeekAsync();
    }

    private void Show(IReadOnlyList<Finding> findings)
    {
        Findings.Clear();
        var n = 0;
        foreach (var f in findings)
            Findings.Add(new FindingItem(f, Format.Numeral(++n), _services, OnFindingChanged, _navigate));

        BuildSpecs(_profile!, findings);
        _openApps = _profile!.Apps.Where(a => a.IsRunning).Select(a => a.Name).ToHashSet();
        UpdateWorkMode();
        Raise(nameof(HasScanned));
        Raise(nameof(HasFindings));
        Raise(nameof(IsClean));
        UpdateHeadline();
    }

    private void UpdateWorkMode()
    {
        // In demo mode nothing is watched: the sample PC's open app stands in.
        if (_services.IsDemo) _inUse ??= _profile!.Apps.FirstOrDefault(a => a.IsRunning)?.Name;
        UpdateWorkModeBadge();
    }

    /// <summary>
    /// The Work mode card's badge: what's open now (a game or a creative app), else the last one Noctera saw close,
    /// else what Work mode covers. Only what Noctera saw itself, or a game report, counts.
    /// </summary>
    private void UpdateWorkModeBadge()
    {
        var last = _lastSeen;
        if (_services.Sessions.History.FirstOrDefault() is { } g && (last is null || g.Ended.LocalDateTime > last.Value.When))
            last = (g.Game, g.Ended.LocalDateTime);
        WorkModeApp = _inUse ?? last?.Name ?? "";
        WorkModeBadge = _inUse is { } now ? $"{now} in use".ToUpperInvariant()
            : last is { } l && (DateTime.Now - l.When).TotalDays < 14
                ? (l.When.Date == DateTime.Today ? $"{l.Name} · used today" : $"{l.Name} · used {DaysAgo(l.When)}").ToUpperInvariant()
            : "GAMES · CREATIVE APPS";
        Raise(nameof(WorkModeBadge));
        Raise(nameof(WorkModeText));
        Raise(nameof(HasWorkModeApp));
    }

    private void OnFindingChanged()
    {
        if (Proof is not null) _ = Proof.CheckChangesAsync();
        UpdateHeadline();
        CommandManager.InvalidateRequerySuggested();
        _ = RefreshHardwareAsync();
    }

    private bool _refreshing;
    private bool _refreshAgain;

    /// <summary>
    /// After a fix, an undo or a clean up, reads the hardware again so the spec sheet shows the new state
    /// (e.g. "75 Hz, full refresh"). The findings list stays as it is, so the Undo buttons remain.
    /// </summary>
    public async Task RefreshHardwareAsync()
    {
        if (_services.IsDemo) return; // the sample PC never changes
        if (_refreshing) { _refreshAgain = true; return; }
        _refreshing = true;
        try
        {
            do
            {
                _refreshAgain = false;
                await Task.Delay(TimeSpan.FromSeconds(1.5)); // let Windows settle after a display change
                var profile = await _services.Scanner.ScanAsync();
                // Keep the app list the watcher has been updating since the last full scan.
                _profile = _profile is null ? profile : profile with { Apps = _profile.Apps };
                BuildSpecs(profile, _services.Doctor.Examine(profile));
                UpdateClock();
            } while (_refreshAgain);
        }
        catch (Exception e)
        {
            // The sheet keeps its last values; Scan again still works.
            System.Diagnostics.Debug.WriteLine($"Spec refresh failed: {e.Message}");
        }
        finally
        {
            _refreshing = false;
        }
    }

    private void UpdateHeadline()
    {
        var open = Findings.Where(f => !f.IsDone).ToList();
        var now = open.Count(f => f.CanRefineNow);
        if (open.Count == 0)
        {
            Headline = "Your machine,";
            HeadlineAccent = "in fine form.";
            Subline = Findings.Count == 0
                ? "Nothing is holding this PC back. Scan again after new hardware or drivers."
                : "Every refinement is made. Each one can be undone under Tune-up › History › Undo changes.";
            return;
        }
        Headline = "Your machine,";
        HeadlineAccent = "refined.";
        var total = $"{Format.Count(open.Count)} refinement{(open.Count == 1 ? "" : "s")} found.";
        Subline = now switch
        {
            0 when open.Count == 1 => $"{total} It comes with clear steps; Noctera changes nothing on its own.",
            0 => $"{total} Each comes with clear steps; Noctera changes nothing on its own.",
            1 => $"{total} One can be made now, and undone at any time.",
            _ => $"{total} {Format.Count(now)} can be made now, each one reversible.",
        };
    }

    internal async Task RefineAllAsync()
    {
        foreach (var f in Findings.Where(f => f.CanRefineNow).ToList())
        {
            await f.RefineAsync();
            if (f.Error is not null) break;
        }
    }

    /// <summary>The Hallmark: this PC's parts and what Noctera measured, as a picture to share.</summary>
    private async Task ShowPcCardAsync()
    {
        if (_profile is null) return;
        var points = await _services.Store.ListAsync();
        var changes = points.Count(p => p.UndoneAt is null && p.CanUndo);
        var data = Views.PcCardData.From(_profile, _services.Sessions.History, changes);
        var image = await Views.PcCard.RenderAsync(data);
        new Views.PcCardWindow(image, _services.IsDemo) { Owner = System.Windows.Application.Current.MainWindow }.Show();
    }

    private void BuildSpecs(HardwareProfile p, IReadOnlyList<Finding> findings)
    {
        bool Flagged(params string[] prefixes) => findings.Any(f => prefixes.Any(f.RuleId.StartsWith));

        Specs.Clear();
        Specs.Add(new SpecItem("PROCESSOR", Format.CpuName(p.Cpu.Name),
            p.Cpu.Cores > 0 ? $"{p.Cpu.Cores} cores · {p.Cpu.Threads} threads" : "", false, true));

        static string DriverText(Noctera.Core.Hardware.GpuInfo? gpu, int? age)
        {
            var release = gpu?.Vendor == Noctera.Core.Hardware.GpuVendor.Nvidia ? Noctera.Core.Doctor.NvidiaDriver.Release(gpu.DriverVersion) : null;
            var when = age is null ? null : age < 31 ? "this month" : $"{age / 30} months old";
            return (release, when) switch
            {
                (null, null) => "",
                (null, _) => "Driver " + when,
                (_, null) => "Driver " + release,
                _ => $"Driver {release} · {when}",
            };
        }

        var gpu = p.PrimaryGpu;
        var age = gpu?.DriverAgeDays(DateTime.Today);
        Specs.Add(new SpecItem("GRAPHICS", gpu is null ? "Not found" : Format.GpuName(gpu.Name),
            DriverText(gpu, age),
            Flagged("gpu-"), false));

        var mem = p.Memory;
        Specs.Add(new SpecItem("MEMORY", $"{mem.TotalGb:0} GB {mem.Type}".Trim(),
            mem.ConfiguredMts > 0 ? $"{mem.ConfiguredMts} MT/s · {mem.ModuleCount} of {Math.Max(mem.SlotCount, mem.ModuleCount)} slots" : "",
            Flagged("ddr", "single-channel", "low-memory"), false));

        // Every drive, the Windows one first; the arrow on the tile steps through them.
        var drives = p.Drives.OrderByDescending(d => d.IsSystem).ThenBy(d => d.Letter).Select(d => new SpecItem.Page(
            $"{Format.Size(d.SizeGb)} {Format.Media(d.Media)}",
            $"{d.Letter} {d.UsedPercent:0}% full",
            d.IsSystem ? Flagged("drive-", "system-drive") : d.UsedPercent >= 90 || d.Health is "Warning" or "Unhealthy")).ToList();
        Specs.Add(new SpecItem("STORAGE", drives, false));

        var display = p.Displays.FirstOrDefault(d => d.IsPrimary) ?? p.Displays.FirstOrDefault();
        Specs.Add(new SpecItem("DISPLAY", display is null ? "Not found" : $"{display.Width} × {display.Height}",
            display is null ? "" : display.CurrentHz < display.MaxHz ? $"{display.CurrentHz} of {display.MaxHz} Hz" : $"{display.CurrentHz} Hz, full refresh",
            Flagged("display-"), false));
    }

    private void UpdateClock()
    {
        if (_profile is not null) LastScan = "Last scan · " + Format.Ago(_profile.ScannedAt);
    }
}
