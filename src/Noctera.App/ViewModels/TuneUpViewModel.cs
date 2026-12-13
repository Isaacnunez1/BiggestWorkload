using System.IO;
using System.Windows.Threading;
using Noctera.Core.Cleanup;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;

/// <summary>
/// The weekly tune-up: once a week, when no game or creative app is open, clears what Clean up ticks by default
/// and runs a fresh health check, then says what it did in one note.
/// </summary>
public sealed class TuneUpViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly OverviewViewModel _overview;
    private readonly TuneUpStore _store;
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMinutes(30) };
    private TuneUpState _s;
    private bool _running;

    public TuneUpViewModel(AppServices services, OverviewViewModel overview)
    {
        _services = services;
        _overview = overview;
        _store = new TuneUpStore(services.IsDemo
            ? Path.Combine(Path.GetTempPath(), $"Noctera-demo-{Environment.ProcessId}", "tune-up.json")
            : TuneUpStore.DefaultFile);
        _s = _store.Load();
        _timer.Tick += async (_, _) => await RunIfDueAsync();
        _timer.Start();
        _ = Dispatcher.CurrentDispatcher.InvokeAsync(async () => { await Task.Delay(TimeSpan.FromMinutes(3)); await RunIfDueAsync(); });
    }

    /// <summary>Raised with the summary after a tune-up, for a note by the clock.</summary>
    public event Action<string>? Done;

    public bool Enabled
    {
        get => _s.Enabled;
        set { Save(_s with { Enabled = value }); if (value) _ = RunIfDueAsync(); }
    }

    public string Text => !_s.Enabled
        ? "Off. Turn on to run Clean up's usual choices and a health check every week, at a moment when no game or creative app is open."
        : _s.LastRun is { } last
            ? $"Every week. Last run {Format.Ago(last).ToLowerInvariant()}: {_s.LastSummary}."
            : "Every week. The first run is a few minutes from now.";

    private void Save(TuneUpState s)
    {
        _s = s;
        try { _store.Save(s); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        Raise(nameof(Enabled)); Raise(nameof(Text));
    }

    /// <summary>Whether a creative app (Blender, Rhino, Premiere…) is open; set by the app from the process watcher.</summary>
    public Func<bool> CreativeAppOpen { get; set; } = () => false;

    /// <summary>A quiet moment: no game, no creative app open (it might be rendering), no work mode.</summary>
    private bool Quiet => _services.Sessions.Playing is null && !CreativeAppOpen() && _services.WorkModes.Session is null;

    public async Task RunIfDueAsync()
    {
        if (_running || !_s.IsDue(DateTimeOffset.Now) || !Quiet) return;
        _running = true;
        try
        {
            var before = _overview.Findings.Select(f => f.Title).ToHashSet();
            var estimates = await _services.Cleaner.EstimateAsync();
            var chosen = estimates.Where(e => e.Category.SelectedByDefault && e.Bytes > 0).Select(e => e.Category.Id).ToList();
            long freed = 0;
            if (chosen.Count > 0)
            {
                var r = await _services.Cleaner.CleanAsync(chosen);
                freed = r.BytesFreed;
                await _services.Store.SaveAsync(new RestorePoint
                {
                    Action = "cleanup",
                    Title = "Weekly tune-up",
                    Change = $"Freed {Format.Bytes(r.BytesFreed)} · {string.Join(", ", r.Categories)}",
                    CanUndo = false,
                    BytesFreed = r.BytesFreed,
                });
            }
            await _overview.ScanAsync();
            var fresh = _overview.Findings.Count(f => !before.Contains(f.Title));
            var summary = TuneUpState.Summary(freed, fresh);
            Save(_s with { LastRun = DateTimeOffset.Now, LastSummary = summary });
            Done?.Invoke(summary);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Tune-up stopped: {e.Message}");
        }
        finally { _running = false; }
    }
}
