using System.Collections.ObjectModel;
using Noctera.App.Platform;
using Noctera.Core.Startup;

namespace Noctera.App.ViewModels;

/// <summary>
/// Programs that start with Windows, with the same on/off switch Task Manager uses.
/// Nothing is removed; every change is a restore point.
/// </summary>
public sealed class StartupAppsViewModel(AppServices services) : ObservableObject
{
    private string? _error;
    private string _query = "";

    public ObservableCollection<StartupItem> Items { get; } = [];
    /// <summary>The apps that match the search, in the same order as <see cref="Items"/>.</summary>
    public ObservableCollection<StartupItem> Shown { get; } = [];

    /// <summary>What the person typed in the search box: matched against each app's name and its description or path.</summary>
    public string Query
    {
        get => _query;
        set { if (Set(ref _query, value ?? "")) Filter(); }
    }

    public bool HasQuery => Query.Trim().Length > 0;
    public bool NoMatches => HasQuery && Shown.Count == 0 && Items.Count > 0;
    public string NoMatchesText => $"No start-up apps match “{Query.Trim()}”.";
    private RelayCommand? _clearSearch;
    public RelayCommand ClearSearchCommand => _clearSearch ??= new(_ => Query = "");

    private void Filter()
    {
        var words = Query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        Shown.Clear();
        foreach (var i in Items)
            if (words.All(w => i.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase)
                            || i.Description.Contains(w, StringComparison.CurrentCultureIgnoreCase)))
                Shown.Add(i);
        Raise(nameof(HasQuery));
        Raise(nameof(NoMatches));
        Raise(nameof(NoMatchesText));
    }
    public string? Error { get => _error; internal set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public string Summary
    {
        get
        {
            var on = Items.Count(i => i.IsOn);
            var off = Items.Count - on;
            var wait = Items.Count(i => i.IsOn && i.Advice == StartupAdvice.CanWait);
            var text = $"{on} start with Windows" + (off > 0 ? $" · {off} turned off" : "");
            return wait > 0 ? text + $" · {wait} could wait until you open {(wait == 1 ? "it" : "them")}" : text;
        }
    }

    public void Open()
    {
        Error = null;
        Items.Clear();
        try
        {
            foreach (var e in services.StartupApps.List()
                         .OrderBy(e => StartupAdviceBook.For(e.ExePath).Advice switch { StartupAdvice.CanWait => 0, StartupAdvice.Unknown => 1, StartupAdvice.Keep => 2, _ => 3 })
                         .ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                Items.Add(new StartupItem(e, this, services));
        }
        catch (Exception e)
        {
            Error = "Could not read the start-up list: " + e.Message;
        }
        Filter();
        Raise(nameof(Summary));
    }

    internal void Changed() => Raise(nameof(Summary));

    private Task _saving = Task.CompletedTask;
    /// <summary>Saves restore points one after another, so quick clicks do not write the list at once.</summary>
    internal void Save(Noctera.Core.Restore.RestorePoint point) =>
        _saving = _saving.ContinueWith(_ => services.Store.SaveAsync(point), TaskScheduler.Default).Unwrap();
}

public sealed class StartupItem : ObservableObject
{
    private readonly StartupAppsViewModel _page;
    private readonly AppServices _services;
    private StartupEntry _entry;
    private bool _busy;

    public StartupItem(StartupEntry entry, StartupAppsViewModel page, AppServices services)
    {
        _entry = entry;
        _page = page;
        _services = services;
        (Advice, Note) = StartupAdviceBook.For(entry.ExePath);
        var bytes = services.StartupApps.RunningBytes(entry.ExePath);
        Running = bytes is { } b ? $"Running now · {Format.Bytes(b)}" : "Not running now";
    }

    public string Name => _entry.Name;
    public string SwitchName => "Start " + _entry.Name + " with Windows";
    public string Description => _entry.Description ?? _entry.ExePath ?? _entry.Command ?? "";
    public StartupAdvice Advice { get; }
    public string? Note { get; }
    public bool HasNote => Note is not null;
    public string Running { get; }
    public string Tag => (Advice switch
    {
        StartupAdvice.Essential => "ESSENTIAL",
        StartupAdvice.Keep => "KEEP ON",
        StartupAdvice.CanWait => "CAN WAIT",
        _ => "",
    } + (_entry.Scope == StartupScope.AllUsers ? "  ·  ALL USERS" : "")).Trim(' ', '·');
    public bool IsEssential => Advice == StartupAdvice.Essential;

    public bool IsOn
    {
        get => _entry.Enabled;
        set
        {
            if (value == _entry.Enabled || _busy) return;
            _busy = true;
            try
            {
                var point = StartupAppFix.Change(_services.StartupApps, _entry, value);
                _page.Save(point);
                _entry = _entry with { Enabled = value };
                _page.Error = null;
            }
            catch (UnauthorizedAccessException)
            {
                _page.Error = Platform.Install.IsInProgramFiles
                    ? $"{Name} starts for every user of this PC, and this Windows account can't change that: it isn't an administrator. Turn it off in Task Manager › Startup apps, signed in as an administrator."
                    : $"{Name} starts for every user of this PC, so Noctera needs administrator rights to change it. Install Noctera from noctera.net once: Windows asks for permission one time, and from then on Noctera changes these straight away.";
            }
            catch (Exception e)
            {
                _page.Error = $"Could not change {Name}: {e.Message}";
            }
            finally { _busy = false; }
            Raise();
            _page.Changed();
        }
    }
}
