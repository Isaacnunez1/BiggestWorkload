using System.Windows.Input;
using Noctera.Core.Restore;
using Noctera.Core.Updates;

namespace Noctera.App.ViewModels;

/// <summary>One app with a newer version.</summary>
public sealed class AppUpdateItem(AppUpgrade app, Func<AppUpdateItem, Task> update) : ObservableObject
{
    private string _status = "";
    private bool _busy, _done, _failed;

    public AppUpgrade App { get; } = app;
    public string Name => App.Name;
    public string Versions => $"{App.Version} → {App.Available}";
    public string UpdateName => $"Update {App.Name}";
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool Busy { get => _busy; set { Set(ref _busy, value); Raise(nameof(CanUpdate)); } }
    public bool Done { get => _done; set { Set(ref _done, value); Raise(nameof(CanUpdate)); } }
    public bool Failed { get => _failed; set => Set(ref _failed, value); }
    public bool CanUpdate => !Busy && !Done;
    public ICommand UpdateCommand => _update ??= new AsyncCommand(() => update(this), () => CanUpdate);
    private ICommand? _update;
}

/// <summary>
/// Update all my apps: every app winget knows a newer version of, updated one after another from its publisher's
/// installer, with each result said in plain words. An app that is open is left for later rather than closed.
/// </summary>
public sealed class AppUpdatesViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly IAppUpgrades _upgrades;
    private bool _busy, _checked, _missing;
    private string _status = "";
    private IReadOnlyList<AppUpdateItem> _items = [];

    public AppUpdatesViewModel(AppServices services, IAppUpgrades upgrades)
    {
        _services = services;
        _upgrades = upgrades;
        CheckCommand = new AsyncCommand(CheckAsync, () => !Busy);
        UpdateAllCommand = new AsyncCommand(UpdateAllAsync, () => !Busy && Items.Any(i => i.CanUpdate));
    }

    public ICommand CheckCommand { get; }
    public ICommand UpdateAllCommand { get; }
    public IReadOnlyList<AppUpdateItem> Items { get => _items; private set { Set(ref _items, value); RaiseState(); } }
    public bool Busy { get => _busy; private set { Set(ref _busy, value); RaiseState(); } }
    public string Status { get => _status; private set => Set(ref _status, value); }
    public bool WingetMissing { get => _missing; private set => Set(ref _missing, value); }
    public bool HasItems => Items.Count > 0;
    public bool AllUpToDate => _checked && !Busy && !WingetMissing && Items.All(i => i.Done);
    public bool CanUpdateAll => Items.Any(i => i.CanUpdate);
    public string Summary => Items.Count(i => !i.Done) switch
    {
        _ when !_checked => "",
        0 => "Every app is up to date.",
        1 => "1 app has a newer version.",
        var n => $"{n} apps have a newer version.",
    };

    public void Open()
    {
        if (!_checked && !Busy) _ = CheckAsync();
    }

    public async Task CheckAsync()
    {
        if (Busy) return;
        Busy = true;
        Status = "Asking Windows which apps have updates…";
        try
        {
            var list = await _upgrades.ListAsync();
            WingetMissing = list.WingetMissing;
            Items = list.Apps.Select(a => new AppUpdateItem(a, UpdateOneAsync)).ToList();
            _checked = true;
            Status = list.Error ?? "";
        }
        finally { Busy = false; }
    }

    private async Task UpdateOneAsync(AppUpdateItem item)
    {
        if (Busy) return;
        Busy = true;
        try
        {
            await RunAsync(item);
            await RecordAsync([item]);
        }
        finally { Busy = false; }
    }

    private async Task UpdateAllAsync()
    {
        if (Busy) return;
        Busy = true;
        var todo = Items.Where(i => i.CanUpdate).ToList();
        try
        {
            for (var n = 0; n < todo.Count; n++)
            {
                Status = $"Updating {n + 1} of {todo.Count}: {todo[n].Name}";
                await RunAsync(todo[n]);
            }
            var done = todo.Count(i => i.Done);
            var failed = todo.Count - done;
            Status = failed == 0
                ? done == 1 ? "1 app updated." : $"{done} apps updated."
                : $"{done} updated, {failed} left: see why beside each.";
            await RecordAsync(todo);
        }
        finally { Busy = false; }
    }

    private async Task RunAsync(AppUpdateItem item)
    {
        item.Busy = true;
        item.Failed = false;
        item.Status = "Updating…";
        try
        {
            var r = await _upgrades.UpgradeAsync(item.App);
            item.Done = r.Ok;
            item.Failed = !r.Ok;
            item.Status = r.Message;
        }
        finally
        {
            item.Busy = false;
            RaiseState();
        }
    }

    /// <summary>A line in Undo changes for the record (an update can't be undone from here).</summary>
    private async Task RecordAsync(IReadOnlyList<AppUpdateItem> items)
    {
        var done = items.Where(i => i.Done).ToList();
        if (done.Count == 0) return;
        await _services.Store.SaveAsync(new RestorePoint
        {
            Action = "app-updates",
            Title = done.Count == 1 ? $"Updated {done[0].Name}" : $"Updated {done.Count} apps",
            Change = string.Join(", ", done.Select(i => $"{i.Name} {i.App.Available}")),
            CanUndo = false,
        });
    }

    private void RaiseState()
    {
        foreach (var n in new[] { nameof(HasItems), nameof(AllUpToDate), nameof(CanUpdateAll), nameof(Summary) }) Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }
}
