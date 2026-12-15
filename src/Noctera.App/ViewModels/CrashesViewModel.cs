using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Crashes;

namespace Noctera.App.ViewModels;

/// <summary>One crash on the page.</summary>
public sealed class CrashItem(CrashEvent e, CrashExplanation x)
{
    public CrashEvent Event { get; } = e;
    public string Title => x.Title;
    public string When => DateTimeOffset.Now - Event.When < TimeSpan.FromHours(24) ? Format.Ago(Event.When) : Event.When.LocalDateTime.ToString("d MMMM · HH:mm");
    public string WhatHappened => x.WhatHappened;
    public string LikelyCause => x.LikelyCause;
    public IReadOnlyList<string> Steps => x.Steps;
    public string Technical => x.Technical;
    public string Kind => Event.Kind switch
    {
        CrashKind.BlueScreen => "BLUE SCREEN",
        CrashKind.SuddenShutdown => "SUDDEN SHUT-OFF",
        CrashKind.GraphicsReset => "GRAPHICS RESET",
        CrashKind.AppHang => "APP FROZE",
        _ => "APP CRASH",
    };
    public bool Serious => Event.Kind is CrashKind.BlueScreen or CrashKind.SuddenShutdown;
}

/// <summary>A count at the top of the page.</summary>
public sealed record CrashCount(string Label, int Count);

/// <summary>
/// Crash explainer: the last 30 days of crashes from Windows' own logs, each said plainly with what to try,
/// and what stands out across them (the same blue screen again, one driver behind several crashes).
/// </summary>
public sealed class CrashesViewModel : ObservableObject
{
    public const int Days = 30;
    private readonly ICrashLog _log;
    private bool _busy, _loaded;
    private IReadOnlyList<CrashItem> _items = [];
    private IReadOnlyList<CrashPattern> _patterns = [];
    private IReadOnlyList<CrashCount> _counts = [];

    public CrashesViewModel(ICrashLog log)
    {
        _log = log;
        RefreshCommand = new AsyncCommand(LoadAsync, () => !Busy);
    }

    public ICommand RefreshCommand { get; }
    public bool Busy { get => _busy; private set { Set(ref _busy, value); CommandManager.InvalidateRequerySuggested(); } }
    public IReadOnlyList<CrashItem> Items { get => _items; private set { Set(ref _items, value); RaiseState(); } }
    public IReadOnlyList<CrashPattern> Patterns { get => _patterns; private set { Set(ref _patterns, value); Raise(nameof(HasPatterns)); } }
    public IReadOnlyList<CrashCount> Counts { get => _counts; private set => Set(ref _counts, value); }
    public bool Loaded => _loaded;
    public bool HasItems => Items.Count > 0;
    public bool HasPatterns => Patterns.Count > 0;
    public bool IsClear => _loaded && !Busy && Items.Count == 0;
    public string Headline => !_loaded ? "Reading Windows' crash records…"
        : Items.Count == 0 ? "No crashes in the last 30 days."
        : Items.Count == 1 ? "1 crash in the last 30 days." : $"{Items.Count} crashes in the last 30 days.";

    public void Open()
    {
        if (!_loaded && !Busy) _ = LoadAsync();
    }

    public async Task LoadAsync()
    {
        if (Busy) return;
        Busy = true;
        try
        {
            var events = await _log.ReadAsync(DateTimeOffset.Now.AddDays(-Days));
            Patterns = CrashPatterns.Find(events);
            Counts =
            [
                new("BLUE SCREENS", events.Count(e => e.Kind == CrashKind.BlueScreen)),
                new("SUDDEN SHUT-OFFS", events.Count(e => e.Kind == CrashKind.SuddenShutdown)),
                new("GRAPHICS RESETS", events.Count(e => e.Kind == CrashKind.GraphicsReset)),
                new("APP CRASHES", events.Count(e => e.Kind is CrashKind.AppCrash or CrashKind.AppHang)),
            ];
            _loaded = true;
            Items = events.Select(e => new CrashItem(e, CrashExplainer.Explain(e))).ToList();
        }
        finally
        {
            Busy = false;
            RaiseState();
        }
    }

    private void RaiseState()
    {
        Raise(nameof(HasItems));
        Raise(nameof(IsClear));
        Raise(nameof(Headline));
    }
}
