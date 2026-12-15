using System.Collections.ObjectModel;
using System.IO;
using System.Windows.Input;
using Noctera.Core.Checkup;
using Noctera.Core.Doctor;
using Noctera.Core.Restore;
using Noctera.Core.Startup;

namespace Noctera.App.ViewModels;

/// <summary>
/// The checkup: one look at the whole PC, a grade from A to F with the plain reasons behind it,
/// and one button that fixes everything Afina can fix safely. Runs by itself on the first launch.
/// </summary>
public sealed class CheckupViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly OverviewViewModel _overview;
    private readonly StartupAppsViewModel _startup;
    private readonly QuietWindowsViewModel _quiet;
    private CheckupResult? _result;
    private CheckupResult? _before;
    private bool _busy;
    private string _status = "";
    private IReadOnlyList<string> _chosenCleanup = [];
    private long _junk;

    public CheckupViewModel(AppServices services, OverviewViewModel overview, StartupAppsViewModel startup, QuietWindowsViewModel quiet)
    {
        _services = services;
        _overview = overview;
        _startup = startup;
        _quiet = quiet;
        RunCommand = new AsyncCommand(RunAsync, () => !Busy);
        FixCommand = new AsyncCommand(FixEverythingAsync, () => !Busy && CanFix);
    }

    public ICommand RunCommand { get; }
    public ICommand FixCommand { get; }
    public ObservableCollection<CheckupReason> Reasons { get; } = [];

    public bool Busy { get => _busy; private set { Set(ref _busy, value); CommandManager.InvalidateRequerySuggested(); } }
    public CheckupResult? Result => _result;
    public bool HasResult => _result is not null;
    public string Grade => _result?.Grade ?? "–";
    public string Score => _result is { } r ? $"{r.Score} / 100" : "";
    public string Verdict => _result is { } r ? Checkup.Verdict(r.Grade) : "Afina looks at the whole PC: settings, start-up apps, junk files, Windows extras and free space.";
    public bool IsPerfect => _result?.IsPerfect == true;
    /// <summary>"Was C, now A" after Fix everything.</summary>
    public string Improvement => _before is { } b && _result is { } r
        ? b.Grade != r.Grade ? $"Was {b.Grade}, now {r.Grade}." : b.Score != r.Score ? $"Was {b.Score}, now {r.Score} out of 100." : ""
        : "";
    public bool HasImprovement => Improvement.Length > 0;
    public string Status { get => _status; private set => Set(ref _status, value); }

    private int Fixable => _overview.Findings.Count(f => f.CanRefineNow);
    private int StartupWaiting => _startup.Items.Count(i => i.IsOn && i.Advice == StartupAdvice.CanWait);
    private int QuietLeft => _quiet.Items.Count(i => !i.IsQuiet);
    public bool CanFix => _result is not null && (Fixable + StartupWaiting + QuietLeft > 0 || _junk >= 1L << 30);

    /// <summary>What Fix everything will do, said before it is clicked: one line each, so each translates.</summary>
    public IReadOnlyList<string> FixSteps
    {
        get
        {
            var parts = new List<string>();
            if (_junk >= 1L << 30) parts.Add($"Clear {Format.Bytes(_junk)} of junk files");
            if (StartupWaiting > 0) parts.Add(StartupWaiting == 1 ? "Turn off 1 start-up app that can wait" : $"Turn off {StartupWaiting} start-up apps that can wait");
            if (QuietLeft > 0) parts.Add(QuietLeft == 1 ? "Quiet 1 Windows extra" : $"Quiet {QuietLeft} Windows extras");
            if (Fixable > 0) parts.Add(Fixable == 1 ? "Make 1 safe setting fix" : $"Make {Fixable} safe setting fixes");
            return parts;
        }
    }

    public async Task RunAsync()
    {
        if (Busy) return;
        Busy = true;
        Status = "Looking at this PC…";
        try
        {
            await LookAsync();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "The checkup stopped: " + e.Message;
        }
        finally { Busy = false; }
    }

    private async Task LookAsync()
    {
        await _overview.ScanAsync();
        _startup.Open();
        _quiet.Open();
        var estimates = await _services.Cleaner.EstimateAsync();
        var chosen = estimates.Where(e => e.Category.SelectedByDefault && e.Bytes > 0).ToList();
        _chosenCleanup = chosen.Select(e => e.Category.Id).ToList();
        _junk = chosen.Sum(e => e.Bytes);

        var findings = _overview.Findings.Where(f => !f.IsDone).Select(f => f.Finding).ToList();
        var drive = _overview.Profile?.SystemDrive;
        _result = Checkup.Grade(new CheckupInputs
        {
            MajorFindings = findings.Count(f => f.Impact == Impact.Major),
            ModerateFindings = findings.Count(f => f.Impact == Impact.Moderate),
            MinorFindings = findings.Count(f => f.Impact == Impact.Minor),
            FixableFindings = Fixable,
            JunkBytes = _junk,
            StartupCanWait = StartupWaiting,
            QuietLeft = QuietLeft,
            SystemFreePercent = drive is { SizeBytes: > 0 } d ? 100d * d.FreeBytes / d.SizeBytes : null,
            SystemFreeGb = drive?.FreeGb,
        });
        Reasons.Clear();
        foreach (var r in _result.Reasons) Reasons.Add(r);
        Status = "";
        Graded?.Invoke(_result);
        RaiseAll();
    }

    /// <summary>Remembers the grade (for the home and "What Afina did for you").</summary>
    public Action<CheckupResult>? Graded { get; set; }

    private async Task FixEverythingAsync()
    {
        if (Busy || _result is null) return;
        Busy = true;
        _before = _result;
        var errors = new List<string>();
        try
        {
            if (_chosenCleanup.Count > 0 && _junk >= 1L << 30)
            {
                Status = "Clearing junk files…";
                var r = await _services.Cleaner.CleanAsync(_chosenCleanup);
                await _services.Store.SaveAsync(new RestorePoint
                {
                    Action = "cleanup",
                    Title = "Checkup: Fix everything",
                    Change = $"Freed {Format.Bytes(r.BytesFreed)} · {string.Join(", ", r.Categories)}",
                    CanUndo = false,
                    BytesFreed = r.BytesFreed,
                });
            }
            Status = "Turning off start-up apps that can wait…";
            foreach (var i in _startup.Items.Where(i => i.IsOn && i.Advice == StartupAdvice.CanWait).ToList())
            {
                i.IsOn = false;
                if (_startup.Error is { } e) { errors.Add(e); _startup.Error = null; }
            }
            Status = "Quieting Windows extras…";
            foreach (var q in _quiet.Items.Where(q => !q.IsQuiet).ToList())
                await q.SetAsync(true);
            if (_quiet.Error is { } qe) errors.Add(qe);
            Status = "Making safe setting fixes…";
            await _overview.RefineAllAsync();
            Status = "Checking again…";
            await LookAsync();
            if (errors.Count > 0) Status = errors[0];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            Status = "Fix everything stopped: " + e.Message + " What was done so far is in Undo changes.";
        }
        finally
        {
            Busy = false;
            RaiseAll();
        }
    }

    private void RaiseAll()
    {
        foreach (var n in new[] { nameof(HasResult), nameof(Grade), nameof(Score), nameof(Verdict), nameof(IsPerfect),
                     nameof(Improvement), nameof(HasImprovement), nameof(CanFix), nameof(FixSteps) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }
}
