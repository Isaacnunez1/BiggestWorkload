using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Cleanup;
using Noctera.Core.Restore;

namespace Noctera.App.ViewModels;

public enum CleanupStage { NotMeasured, Measuring, Ready, Confirming, Cleaning, Done }

/// <summary>
/// The Clean up page: measure, let the person choose, confirm, clear.
/// Nothing is removed without the second, confirming click.
/// </summary>
public sealed class CleanupViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly Func<Task> _afterClean;
    private CleanupStage _stage = CleanupStage.NotMeasured;
    private string _result = "";
    private string? _error;

    public CleanupViewModel(AppServices services, Func<Task> afterClean)
    {
        _services = services;
        _afterClean = afterClean;
        MeasureCommand = new AsyncCommand(MeasureAsync, () => Stage is not (CleanupStage.Measuring or CleanupStage.Cleaning));
        CleanCommand = new RelayCommand(() => Stage = CleanupStage.Confirming, () => Stage is CleanupStage.Ready or CleanupStage.Done && SelectedBytes > 0);
        ConfirmCommand = new AsyncCommand(CleanAsync, () => Stage == CleanupStage.Confirming);
        CancelCommand = new RelayCommand(() => Stage = CleanupStage.Ready, () => Stage == CleanupStage.Confirming);
        SelectAllCommand = new RelayCommand(() =>
        {
            var all = !AllSelected;
            foreach (var i in Items.Where(i => i.Bytes > 0)) i.IsSelected = all;
        }, () => Stage is CleanupStage.Ready or CleanupStage.Done && Items.Any(i => i.Bytes > 0));
        Leftovers = new LeftoversViewModel(services);
    }

    /// <summary>Rhino, ZBrush, Blender and Unreal leftovers, chosen one by one.</summary>
    public LeftoversViewModel Leftovers { get; }

    public ObservableCollection<CleanupItem> Items { get; } = [];
    public ICommand MeasureCommand { get; }
    public ICommand CleanCommand { get; }
    public ICommand ConfirmCommand { get; }
    public ICommand SelectAllCommand { get; }
    private bool AllSelected => Items.Where(i => i.Bytes > 0).All(i => i.IsSelected);
    public string SelectAllLabel => Items.Count > 0 && AllSelected ? "CLEAR ALL" : "SELECT ALL";
    public ICommand CancelCommand { get; }

    public CleanupStage Stage
    {
        get => _stage;
        private set
        {
            if (!Set(ref _stage, value)) return;
            Raise(nameof(IsMeasuring));
            Raise(nameof(IsConfirming));
            Raise(nameof(IsCleaning));
            Raise(nameof(IsDone));
            Raise(nameof(ShowActions));
            Raise(nameof(StatusText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool IsMeasuring => Stage == CleanupStage.Measuring;
    public bool IsConfirming => Stage == CleanupStage.Confirming;
    public bool IsCleaning => Stage == CleanupStage.Cleaning;
    public bool IsDone => Stage == CleanupStage.Done;
    public bool ShowActions => Stage is not (CleanupStage.Confirming or CleanupStage.Cleaning);

    public long SelectedBytes => Items.Where(i => i.IsSelected).Sum(i => i.Bytes);
    public string SelectedText => Stage is CleanupStage.NotMeasured or CleanupStage.Measuring ? "—" : Format.Bytes(SelectedBytes);
    public string CleanLabel => $"REMOVE {Format.Bytes(SelectedBytes).ToUpperInvariant()}";
    public string Result { get => _result; private set => Set(ref _result, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public string StatusText => Stage switch
    {
        CleanupStage.NotMeasured => "Not measured yet.",
        CleanupStage.Measuring => "Measuring…",
        CleanupStage.Cleaning => "Clearing…",
        CleanupStage.Done => Result,
        _ => Items.Count == 0 ? "Nothing to clear." : $"{Items.Count(i => i.IsSelected)} of {Items.Count} kinds selected",
    };

    /// <summary>Measures once, the first time the page opens.</summary>
    public Task OpenAsync()
    {
        Raise(nameof(RecycleBinText));
        return OpenCoreAsync();
    }

    private Task OpenCoreAsync() => Task.WhenAll(
        Stage == CleanupStage.NotMeasured ? MeasureAsync() : Task.CompletedTask,
        Leftovers.OpenAsync());

    /// <summary>The weekly tune-up switch, shown on this page.</summary>
    public TuneUpViewModel? TuneUp { get; set; }

    /// <summary>Where the "empty the Recycle Bin too" choice is kept.</summary>
    public SettingsViewModel? Settings { get; set; }

    /// <summary>Off until the person turns it on.</summary>
    public bool EmptyRecycleBin
    {
        get => Settings?.Current.EmptyRecycleBin == true;
        set { if (Settings is { } s) s.Save(s.Current with { EmptyRecycleBin = value }); Raise(); Raise(nameof(RecycleBinText)); }
    }

    public string RecycleBinText
    {
        get
        {
            long? held = null;
            try { held = _services.RecycleBin.Bytes(); } catch (Exception) { }
            var now = held is > 0 ? $" It holds {Format.Bytes(held.Value)} right now." : held == 0 ? " It's empty right now." : "";
            return EmptyRecycleBin
                ? "On. Each clean up also empties the Recycle Bin for good." + now
                : "Off. Clean up leaves the Recycle Bin alone." + now;
        }
    }

    /// <summary>Empties the bin when the person chose that. Returns a sentence for the result line, or "".</summary>
    public string EmptyBinIfChosen()
    {
        if (!EmptyRecycleBin) return "";
        try
        {
            var held = _services.RecycleBin.Bytes();
            if (held == 0) return "";
            return _services.RecycleBin.Empty()
                ? $" Emptied the Recycle Bin{(held is > 0 ? $" ({Format.Bytes(held.Value)})" : "")}."
                : " The Recycle Bin could not be emptied.";
        }
        catch (Exception) { return " The Recycle Bin could not be emptied."; }
        finally { Raise(nameof(RecycleBinText)); }
    }

    public async Task MeasureAsync()
    {
        Stage = CleanupStage.Measuring;
        Error = null;
        try
        {
            var estimates = await _services.Cleaner.EstimateAsync();
            Items.Clear();
            foreach (var e in estimates.OrderByDescending(e => e.Category.SelectedByDefault).ThenByDescending(e => e.Bytes))
                Items.Add(new CleanupItem(e, _services.IsDemo, OnSelectionChanged));
            Stage = CleanupStage.Ready;
        }
        catch (Exception e)
        {
            Error = "Could not measure: " + e.Message;
            Stage = CleanupStage.NotMeasured;
        }
        OnSelectionChanged();
    }

    private async Task CleanAsync()
    {
        var chosen = Items.Where(i => i.IsSelected && i.Bytes > 0).Select(i => i.Id).ToList();
        Stage = CleanupStage.Cleaning;
        Error = null;
        try
        {
            var r = await _services.Cleaner.CleanAsync(chosen);
            Result = $"Freed {Format.Bytes(r.BytesFreed)} from {r.FilesRemoved:N0} files."
                     + (r.FilesSkipped > 0 ? $" {r.FilesSkipped:N0} in use were left in place." : "")
                     + EmptyBinIfChosen();
            await _services.Store.SaveAsync(new RestorePoint
            {
                Action = "cleanup",
                Title = "Clean up" + (_services.IsDemo ? " (demo)" : ""),
                Change = $"Freed {Format.Bytes(r.BytesFreed)} · {string.Join(", ", r.Categories)}",
                CanUndo = false,
                BytesFreed = r.BytesFreed,
            });
            Stage = CleanupStage.Done;
            await MeasureAfterCleanAsync();
            await _afterClean();
        }
        catch (Exception e)
        {
            Error = "Clean up stopped: " + e.Message;
            Stage = CleanupStage.Ready;
        }
    }

    /// <summary>Shows what is left, keeping the result line.</summary>
    private async Task MeasureAfterCleanAsync()
    {
        var result = Result;
        await MeasureAsync();
        Result = result;
        Stage = CleanupStage.Done;
    }

    private void OnSelectionChanged()
    {
        Raise(nameof(SelectedBytes));
        Raise(nameof(SelectedText));
        Raise(nameof(CleanLabel));
        Raise(nameof(StatusText));
        Raise(nameof(SelectAllLabel));
        if (Stage == CleanupStage.Done) Stage = CleanupStage.Ready;
        CommandManager.InvalidateRequerySuggested();
    }
}

public sealed class CleanupItem : ObservableObject
{
    private readonly Action _changed;
    private bool _isSelected;

    public CleanupItem(CleanupEstimate estimate, bool demo, Action changed)
    {
        _changed = changed;
        Id = estimate.Category.Id;
        Name = estimate.Category.Name;
        Description = estimate.Category.Description;
        Note = estimate.Category.Note;
        Bytes = estimate.Bytes;
        Files = estimate.Files;
        Folders = estimate.Folders;
        _isSelected = estimate.Category.SelectedByDefault && estimate.Bytes > 0;
        OpenFolderCommand = new RelayCommand(() => Launcher.Open(Folders[0]), () => !demo && Folders.Count > 0);
    }

    public string Id { get; }
    public string Name { get; }
    public string Description { get; }
    public string Note { get; }
    public bool HasNote => Note.Length > 0;
    public long Bytes { get; }
    public int Files { get; }
    public IReadOnlyList<string> Folders { get; }
    public bool IsEmpty => Bytes == 0;
    public string SizeText => IsEmpty ? "Empty" : Format.Bytes(Bytes);
    public string FilesText => Files == 1 ? "1 file" : $"{Files:N0} files";
    public string FolderText => Folders.Count switch
    {
        0 => "",
        1 => Folders[0],
        _ => $"{Folders[0]}  and {Folders.Count - 1} more",
    };
    public ICommand OpenFolderCommand { get; }

    public bool IsSelected
    {
        get => _isSelected;
        set
        {
            if (Set(ref _isSelected, value)) _changed();
        }
    }
}
