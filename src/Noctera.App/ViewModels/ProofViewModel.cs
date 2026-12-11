using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.Core.Hardware;
using Noctera.Core.Proof;

namespace Noctera.App.ViewModels;

/// <summary>
/// The Proof page: take a reading, make changes, take another, and see what moved.
/// The first reading is the baseline every later one is compared with.
/// </summary>
public sealed class ProofViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<HardwareProfile?> _profile;
    private IReadOnlyList<ProofReading> _readings = [];
    private bool _isRunning;
    private string _progress = "";
    private string? _error;
    private string _headline = "";
    private string _changesText = "";

    public ProofViewModel(AppServices services, Func<HardwareProfile?> profile)
    {
        _services = services;
        _profile = profile;
        TakeCommand = new AsyncCommand(TakeAsync, () => !IsRunning);
        Rebuild();
    }

    public ICommand TakeCommand { get; }
    public ObservableCollection<ProofMetricItem> Metrics { get; } = [];
    public ObservableCollection<ProofHistoryItem> History { get; } = [];

    public bool IsRunning
    {
        get => _isRunning;
        private set { Set(ref _isRunning, value); Raise(nameof(TakeLabel)); CommandManager.InvalidateRequerySuggested(); }
    }

    public string Progress { get => _progress; private set => Set(ref _progress, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;
    public string Headline { get => _headline; private set => Set(ref _headline, value); }
    public string ChangesText { get => _changesText; private set { Set(ref _changesText, value); Raise(nameof(HasChanges)); } }
    public bool HasChanges => ChangesText.Length > 0;
    public bool HasReadings => _readings.Count > 0;
    public bool HasHistory => _readings.Count > 1;
    public string TakeLabel => IsRunning ? "MEASURING…" : HasReadings ? "TAKE ANOTHER READING" : "TAKE A READING";
    public string StatusText => IsRunning ? Progress : HasReadings ? $"Last reading {Format.Ago(_readings[^1].TakenAt)}." : "About a minute. Close heavy apps first for steady numbers.";

    // For the Overview card.
    public string StartupShort => Short(ProofMetric.Startup);
    public string MemoryShort => Short(ProofMetric.Memory);
    public string RenderShort => Short(_readings.Count > 0 && _readings[^1][ProofMetric.AppRender] is not null ? ProofMetric.AppRender : ProofMetric.CpuRender);
    public string CardText => _readings.Count switch
    {
        0 => "No readings yet. Take one now and another after your changes, to see what they really did.",
        1 => $"Baseline taken {Format.Ago(_readings[0].TakenAt)}. Take another after your changes.",
        _ => Headline,
    };

    private string Short(string id) =>
        _readings.Count > 0 && _readings[^1][id] is { } v ? ProofMetric.Get(id).FormatValue(v).Replace(" GB/s", "") : "—";

    public async Task LoadAsync()
    {
        try { _readings = await _services.Proof.ListAsync(); }
        catch (Exception e) { Error = "Could not read earlier readings: " + e.Message; }
        await RebuildAsync();
    }

    private async Task TakeAsync()
    {
        IsRunning = true;
        Error = null;
        Raise(nameof(StatusText));
        try
        {
            var pc = _profile() ?? await _services.Scanner.ScanAsync();
            var progress = new Progress<string>(s => { Progress = s + "…"; Raise(nameof(StatusText)); });
            var reading = await new ProofRunner(_services.ProofProbe).TakeAsync(pc, progress);
            await _services.Proof.AddAsync(reading);
            _readings = await _services.Proof.ListAsync();
        }
        catch (Exception e)
        {
            Error = "The reading stopped: " + e.Message;
        }
        finally
        {
            IsRunning = false;
            await RebuildAsync();
        }
    }

    private async Task RebuildAsync()
    {
        Rebuild();
        if (_readings.Count < 2) { ChangesText = ""; return; }
        // Changes Noctera made between the baseline and the latest reading, from the restore point record.
        var (from, to) = (_readings[0].TakenAt, _readings[^1].TakenAt);
        var points = await _services.Store.ListAsync();
        var made = points.Where(p => p.CreatedAt > from && p.CreatedAt < to && p.UndoneAt is null)
            .OrderBy(p => p.CreatedAt).Select(p => p.Change).ToList();
        ChangesText = made.Count == 0 ? "" : "Changes made in Noctera since the first reading: " + string.Join(" · ", made) + ".";
    }

    private void Rebuild()
    {
        Metrics.Clear();
        var first = _readings.FirstOrDefault();
        var last = _readings.LastOrDefault();
        var changes = first is not null && last is not null && _readings.Count > 1 ? ProofComparison.Compare(first, last) : [];
        var main = _profile()?.MainCreativeApp;

        foreach (var m in ProofMetric.All)
        {
            var change = changes.FirstOrDefault(c => c.Metric.Id == m.Id);
            Metrics.Add(new ProofMetricItem(m, last, first, change, main));
        }

        History.Clear();
        for (var i = _readings.Count - 1; i >= 0; i--)
            History.Add(new ProofHistoryItem(_readings[i], i == 0));

        var better = changes.Count(c => c.Trend == ProofTrend.Better);
        var worse = changes.Count(c => c.Trend == ProofTrend.Worse);
        Headline = _readings.Count switch
        {
            0 => "No readings yet. Take one now, make your changes, then take another: the difference is the proof.",
            1 => "Baseline taken. Make your changes (the Doctor's fixes, Clean up, a restart), then take another reading.",
            _ when better == 0 && worse == 0 => "No real change since the first reading. Differences under 3% are normal from run to run.",
            _ => $"{Format.Count(better)} better{(worse > 0 ? $", {Format.Count(worse).ToLowerInvariant()} slower" : "")} since the first reading on {first!.TakenAt:d MMMM}.",
        };

        Raise(nameof(HasReadings));
        Raise(nameof(HasHistory));
        Raise(nameof(TakeLabel));
        Raise(nameof(StatusText));
        Raise(nameof(StartupShort));
        Raise(nameof(MemoryShort));
        Raise(nameof(RenderShort));
        Raise(nameof(CardText));
    }
}

/// <summary>One metric: the latest value and how it compares with the first reading.</summary>
public sealed class ProofMetricItem(ProofMetric metric, ProofReading? latest, ProofReading? first, ProofChange? change, InstalledApp? mainApp)
{
    public string Name => metric.Id == ProofMetric.AppRender && latest?.Context.GetValueOrDefault("app") is { } app
        ? $"{app} render" : metric.Name;
    public string Explanation => metric.Id == ProofMetric.AppRender && latest?.Context.GetValueOrDefault("app") is { } app
        ? $"A fixed scene rendered in {app} on the processor, with factory settings."
        : metric.Explanation;

    public double? Value => latest?[metric.Id];
    public bool HasValue => Value is not null;
    public string ValueText => Value is { } v ? metric.FormatValue(v) : "—";

    public string BaselineText => change is null ? "" : $"First reading {metric.FormatValue(change.Before)}";

    public ProofTrend Trend => change?.Trend ?? ProofTrend.Same;
    public bool IsBetter => change is not null && Trend == ProofTrend.Better;
    public bool IsWorse => change is not null && Trend == ProofTrend.Worse;

    public string ChangeText
    {
        get
        {
            if (latest is null) return "";
            if (Value is null) return MissingReason;
            if (change is null) return first == latest ? "Baseline" : "";
            if (metric.Id == ProofMetric.Startup && first?.Context.GetValueOrDefault("bootAt") is { } b && b == latest.Context.GetValueOrDefault("bootAt"))
                return "Same start as the first reading. Restart, then measure again.";
            var pct = Math.Abs(change.PercentBetter);
            var word = metric.HigherIsBetter ? (change.PercentBetter > 0 ? "faster" : "slower")
                : (change.PercentBetter > 0 ? "quicker" : "slower");
            return change.Trend == ProofTrend.Same ? "No real change" : $"{pct:0}% {word}";
        }
    }

    private string MissingReason => metric.Id switch
    {
        ProofMetric.Startup => "Windows had no timing for the last start. Restart once, then measure again.",
        ProofMetric.AppRender when mainApp is { Category: AppCategory.ThreeD } m && m.Name != "Blender" =>
            $"{m.Name} cannot be run by another program for a timed test, so this uses Blender. Install Blender (free) to add it.",
        ProofMetric.AppRender => "Needs Blender (free), which can render a test scene on its own.",
        _ => "Not measured",
    };
}

public sealed class ProofHistoryItem(ProofReading reading, bool isBaseline)
{
    public string When => reading.TakenAt.ToString("d MMMM yyyy · HH:mm");
    public string Tag => isBaseline ? "BASELINE" : "";
    public string Summary => string.Join("   ·   ", ProofMetric.All
        .Where(m => reading[m.Id] is not null)
        .Select(m => $"{(m.Id == ProofMetric.AppRender ? reading.Context.GetValueOrDefault("app", "App") + " render" : m.Name)} {m.FormatValue(reading[m.Id]!.Value)}"));
    public string Context => string.Join("   ·   ", new[]
    {
        reading.Context.GetValueOrDefault("memoryMts") is { } mts ? $"Memory at {mts} MT/s" : null,
        reading.Context.GetValueOrDefault("displayHz") is { } hz ? $"Display at {hz} Hz" : null,
    }.Where(s => s is not null));
}
