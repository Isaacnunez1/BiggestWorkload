using System.Collections.ObjectModel;
using System.Windows.Input;
using System.Windows.Threading;
using Noctera.App.Platform;
using Noctera.Core.Doctor;
using Noctera.Core.Hardware;

namespace Noctera.App.ViewModels;

public sealed record SpecItem(string Label, string Value, string Note, bool NeedsAttention, bool IsFirst);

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
        RefineAllCommand = new AsyncCommand(RefineAllAsync, () => !IsScanning && Findings.Any(f => f.CanRefineNow));
        GoCommand = new RelayCommand(p => _navigate(p as string ?? "overview"));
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

    private void OnRunningChanged(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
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
    public ICommand RefineAllCommand { get; }
    public ICommand GoCommand { get; }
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
    public bool HasWorkModeApp => WorkModeApp.Length > 0;
    public string WorkModeBadge { get; private set; } = "";
    public string WorkModeText
    {
        get
        {
            if (_services.WorkModes.Session is { } s) return $"Active for {s.Trigger} since {s.Since.LocalDateTime:HH:mm}. Everything returns as it was when it closes.";
            var app = HasWorkModeApp && _profile?.Apps.FirstOrDefault(a => a.Name == WorkModeApp)?.Category != AppCategory.Gaming ? WorkModeApp : "your creative app";
            return _services.WorkModes.Settings.Enabled
                ? $"On. When {app} or a game opens, it takes priority and the rest of the PC steps aside."
                : $"Off. Turn it on and {app} gets priority whenever it is open. All restored on close.";
        }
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

    /// <summary>Names the creative app in use on the Work mode card.</summary>
    private void UpdateWorkMode()
    {
        var app = _profile!.MainCreativeApp ?? _profile.Apps.FirstOrDefault();
        WorkModeApp = app?.Name ?? "";
        WorkModeBadge = app is null ? ""
            : app.IsRunning ? $"{app.Name} in use".ToUpperInvariant()
            : app.LastUsed is { } d && d.Date == DateTime.Today ? $"{app.Name} · used today".ToUpperInvariant()
            : app.LastUsed is { } d2 && (DateTime.Now - d2).TotalDays < 30 ? $"{app.Name} · used {DaysAgo(d2)}".ToUpperInvariant()
            : $"{app.Name} found".ToUpperInvariant();
        Raise(nameof(WorkModeBadge));
        Raise(nameof(WorkModeText));
        Raise(nameof(HasWorkModeApp));
    }

    private void OnFindingChanged()
    {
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
                : "Every refinement is made. Each one can be undone under Backups › Undo changes.";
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

    private async Task RefineAllAsync()
    {
        foreach (var f in Findings.Where(f => f.CanRefineNow).ToList())
        {
            await f.RefineAsync();
            if (f.Error is not null) break;
        }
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

        var drive = p.SystemDrive ?? p.Drives.FirstOrDefault();
        Specs.Add(new SpecItem("STORAGE", drive is null ? "Not found" : $"{Format.Size(drive.SizeGb)} {Format.Media(drive.Media)}",
            drive is null ? "" : $"{drive.Letter} {drive.UsedPercent:0}% full",
            Flagged("drive-", "system-drive"), false));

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
