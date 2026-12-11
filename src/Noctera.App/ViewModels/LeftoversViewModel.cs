using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Windows.Input;
using Noctera.Core.Cleanup;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;

/// <summary>
/// The creative apps' backups, autosaves and caches on the Clean up page. Nothing is ticked
/// for the person: each one is chosen by hand, then confirmed, and files go to the Recycle Bin.
/// </summary>
public sealed class LeftoversViewModel : ObservableObject
{
    private readonly AppServices _services;
    private bool _searching;
    private bool _confirming;
    private bool _removing;
    private bool _searched;
    private string _result = "";
    private string? _error;

    public LeftoversViewModel(AppServices services)
    {
        _services = services;
        FindCommand = new AsyncCommand(FindAsync, () => !_searching && !_removing);
        RemoveCommand = new RelayCommand(() => IsConfirming = true, () => SelectedCount > 0 && !_removing);
        ConfirmCommand = new AsyncCommand(RemoveAsync, () => IsConfirming);
        CancelCommand = new RelayCommand(() => IsConfirming = false);
    }

    public ObservableCollection<LeftoverGroup> Groups { get; } = [];
    public ICommand FindCommand { get; }
    public ICommand RemoveCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand CancelCommand { get; }

    public bool IsSearching { get => _searching; private set { Set(ref _searching, value); Raise(nameof(Status)); } }
    public bool IsConfirming { get => _confirming; private set { Set(ref _confirming, value); Raise(nameof(ShowActions)); CommandManager.InvalidateRequerySuggested(); } }
    public bool ShowActions => !IsConfirming;
    public bool HasGroups => Groups.Count > 0;
    public string Result { get => _result; private set => Set(ref _result, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    private IEnumerable<LeftoverItem> All => Groups.SelectMany(g => g.Items);
    public int SelectedCount => All.Count(i => i.IsSelected);
    public long SelectedBytes => All.Where(i => i.IsSelected).Sum(i => i.Bytes);
    public string RemoveLabel => SelectedCount == 0 ? "REMOVE SELECTED" : $"REMOVE {SelectedCount} · {Format.Bytes(SelectedBytes).ToUpperInvariant()}";

    public string ConfirmText
    {
        get
        {
            var permanent = All.Where(i => i.IsSelected && i.Leftover.Kind.Permanent).ToList();
            var files = SelectedCount - permanent.Count;
            var parts = new List<string>();
            if (files > 0) parts.Add($"{files} {(files == 1 ? "file goes" : "files go")} to the Recycle Bin, where you can still restore {(files == 1 ? "it" : "them")}");
            if (permanent.Count > 0) parts.Add("Unreal's cache is deleted outright; Unreal rebuilds it");
            return string.Join(". ", parts) + ".";
        }
    }

    public string Status => IsSearching ? "Looking through your project folders, Documents and the apps' own folders…"
        : _removing ? "Removing…"
        : Result.Length > 0 ? Result
        : !_searched ? "Not looked yet."
        : Groups.Count == 0 ? "Nothing left behind by Rhino, ZBrush, Blender or Unreal."
        : SelectedCount == 0 ? "Nothing is ticked. Choose what to remove; nothing goes on its own."
        : $"{SelectedCount} ticked.";

    /// <summary>Looks once, the first time the Clean up page opens.</summary>
    public Task OpenAsync() => _searched || _searching ? Task.CompletedTask : FindAsync();

    private async Task FindAsync()
    {
        IsSearching = true;
        Error = null;
        Result = "";
        try
        {
            var found = await _services.Leftovers.FindAsync();
            Groups.Clear();
            foreach (var g in found.GroupBy(f => f.Kind))
                Groups.Add(new LeftoverGroup(g.Key, g.Select(l => new LeftoverItem(l, _services.IsDemo, Changed)).ToList(), Changed));
            _searched = true;
        }
        catch (Exception e)
        {
            Error = "Could not look for leftovers: " + e.Message;
        }
        finally
        {
            IsSearching = false;
            Changed();
            Raise(nameof(HasGroups));
        }
    }

    private async Task RemoveAsync()
    {
        var chosen = All.Where(i => i.IsSelected).Select(i => i.Leftover).ToList();
        IsConfirming = false;
        _removing = true;
        Raise(nameof(Status));
        Error = null;
        try
        {
            var r = await _services.Leftovers.RemoveAsync(chosen);
            var permanent = chosen.Any(c => c.Kind.Permanent);
            Result = $"Removed {r.Removed} ({Format.Bytes(r.Bytes)})" + (chosen.Any(c => !c.Kind.Permanent) ? "; files are in the Recycle Bin." : ".")
                     + (r.Skipped > 0 ? $" {r.Skipped} in use or locked were left." : "");
            await _services.Store.SaveAsync(new RestorePoint
            {
                Action = "leftovers",
                Title = "Creative leftovers" + (_services.IsDemo ? " (demo)" : ""),
                Change = $"Removed {r.Removed} · {Format.Bytes(r.Bytes)}" + (permanent ? " · Unreal cache deleted" : " · in the Recycle Bin"),
                CanUndo = false,
            });
            var keep = Result;
            _removing = false;
            await FindAsync();
            Result = keep;
        }
        catch (Exception e)
        {
            Error = "Stopped: " + e.Message;
        }
        finally
        {
            _removing = false;
            Changed();
        }
    }

    private void Changed()
    {
        foreach (var g in Groups) g.Refresh();
        foreach (var n in new[] { nameof(SelectedCount), nameof(SelectedBytes), nameof(RemoveLabel), nameof(ConfirmText), nameof(Status) }) Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }
}

public sealed class LeftoverGroup : ObservableObject
{
    private readonly Action _changed;
    private bool _expanded;

    public LeftoverGroup(LeftoverKind kind, IReadOnlyList<LeftoverItem> items, Action changed)
    {
        Kind = kind;
        Items = items;
        _changed = changed;
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
    }

    public LeftoverKind Kind { get; }
    public IReadOnlyList<LeftoverItem> Items { get; }
    public string Title => Kind.Title;
    public string Note => Kind.Note;
    public string TotalText => $"{Items.Count} · {Format.Bytes(Items.Sum(i => i.Bytes))}";
    public bool IsExpanded { get => _expanded; set { Set(ref _expanded, value); Raise(nameof(ToggleText)); } }
    public string ToggleText => IsExpanded ? "HIDE" : "CHOOSE";
    public string ToggleName => "Choose " + Kind.Title;
    public ICommand ToggleCommand { get; }

    /// <summary>Ticks or clears every item in the group; three-state when only some are ticked.</summary>
    public bool? AllSelected
    {
        get => Items.All(i => i.IsSelected) ? true : Items.Any(i => i.IsSelected) ? null : false;
        set
        {
            var on = value == true;
            foreach (var i in Items) i.SetQuietly(on);
            _changed();
        }
    }

    public void Refresh() => Raise(nameof(AllSelected));
}

public sealed class LeftoverItem : ObservableObject
{
    private readonly Action _changed;
    private bool _selected;

    public LeftoverItem(Leftover leftover, bool demo, Action changed)
    {
        Leftover = leftover;
        _changed = changed;
        ShowCommand = new RelayCommand(() =>
        {
            if (!demo) Process.Start(new ProcessStartInfo("explorer.exe", leftover.IsFolder ? $"\"{leftover.Path}\"" : $"/select,\"{leftover.Path}\"") { UseShellExecute = true });
        });
    }

    public Leftover Leftover { get; }
    public long Bytes => Leftover.Bytes;
    public string Name => Leftover.IsFolder ? Leftover.Path : System.IO.Path.GetFileName(Leftover.Path);
    public string Folder => Leftover.IsFolder ? "" : System.IO.Path.GetDirectoryName(Leftover.Path) ?? "";
    public string SizeText => Format.Bytes(Leftover.Bytes);
    public string DateText => Leftover.Modified.Date == DateTime.Today ? "today" : Leftover.Modified.ToString("d MMM yyyy");
    public ICommand ShowCommand { get; }

    public bool IsSelected
    {
        get => _selected;
        set { if (Set(ref _selected, value)) _changed(); }
    }

    public void SetQuietly(bool on) { _selected = on; Raise(nameof(IsSelected)); }
}
