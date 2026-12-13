using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Storage;

namespace Noctera.App.ViewModels;

/// <summary>
/// Duplicates: the same file kept twice or more in your own folders. One copy of each always stays;
/// the others can go to the Recycle Bin, one click each.
/// </summary>
public sealed class DuplicatesViewModel : ObservableObject
{
    private readonly bool _demo;
    private readonly SnapshotService _snapshots;
    private CancellationTokenSource? _scan;
    private string _status = "";
    private bool _busy;

    public DuplicatesViewModel(bool demo, SnapshotService snapshots)
    {
        _demo = demo;
        _snapshots = snapshots;
        FindCommand = new AsyncCommand(FindAsync, () => !_busy);
        _status = $"Looks in {string.Join(", ", RootNames)}. Only files of 1 MB or more, and only exact copies: every byte the same, whatever the name.";
    }

    private static readonly (string Name, Environment.SpecialFolder Folder)[] Places =
    [
        ("Desktop", Environment.SpecialFolder.DesktopDirectory),
        ("Documents", Environment.SpecialFolder.MyDocuments),
        ("Pictures", Environment.SpecialFolder.MyPictures),
        ("Videos", Environment.SpecialFolder.MyVideos),
        ("Music", Environment.SpecialFolder.MyMusic),
    ];

    private static IEnumerable<string> RootNames => [.. Places.Take(2).Select(p => p.Name), "Downloads", .. Places.Skip(2).Select(p => p.Name), "your project folders"];

    private IEnumerable<string> Roots()
    {
        foreach (var (_, folder) in Places) yield return Environment.GetFolderPath(folder);
        yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
        // Project folders chosen in Your projects, on this PC's own drives (network shares would be slow to read whole).
        foreach (var f in _snapshots.Settings.Folders.Where(f => !f.StartsWith(@"\\", StringComparison.Ordinal))) yield return f;
    }

    public ObservableCollection<DuplicateGroup> Groups { get; } = [];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Summary { get; private set; } = "";
    public bool HasResults => Groups.Count > 0;
    public string FindText => Groups.Count > 0 || _searched ? "LOOK AGAIN" : "FIND DUPLICATES";
    public ICommand FindCommand { get; }
    private bool _searched;

    private async Task FindAsync()
    {
        _scan?.Cancel();
        var cts = _scan = new CancellationTokenSource();
        _busy = true;
        CommandManager.InvalidateRequerySuggested();
        Groups.Clear();
        Summary = "";
        Raise(nameof(Summary)); Raise(nameof(HasResults));
        Status = "Looking… Files are compared by size first, so most are never opened.";
        var progress = new Action<string>(text => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!cts.IsCancellationRequested) Status = $"Looking… {text}.";
        }));
        try
        {
            var roots = Roots().ToList();
            // Noctera's own project copies are copies on purpose.
            var skip = new[] { _snapshots.Store.Root };
            var sets = _demo ? await DemoAsync() : await Task.Run(() => DuplicateFinder.Find(roots, skip, DuplicateFinder.DefaultMinimum, progress, cts.Token), cts.Token);
            foreach (var set in sets.Take(60)) Groups.Add(new DuplicateGroup(set, _demo, Removed));
            _searched = true;
            Status = sets.Count == 0
                ? "No duplicates. Every file of 1 MB or more in these folders is one of a kind."
                : "The oldest copy of each is marked as the original. Recycle the others, or keep any you need where they are: nothing is removed by itself.";
            Removed();
        }
        catch (OperationCanceledException) { }
        finally
        {
            _busy = false;
            Raise(nameof(FindText));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>Recounts what could still be freed, after a search or a copy recycled.</summary>
    private void Removed()
    {
        // Sets already down to one copy stay listed, so what was recycled is still visible, but no longer count.
        var open = Groups.Where(g => !g.Done).ToList();
        Summary = Groups.Count == 0 ? ""
            : open.Count == 0 ? "Every duplicate found is in the Recycle Bin. Empty it to get the space back."
            : $"{Format.Count(open.Count)} {(open.Count == 1 ? "file is" : "files are")} kept more than once · {Format.Bytes(open.Sum(g => g.Wasted))} to free";
        Raise(nameof(Summary)); Raise(nameof(HasResults));
    }

    private static async Task<IReadOnlyList<DuplicateSet>> DemoAsync()
    {
        await Task.Delay(1200);
        var me = @"C:\Users\you";
        var day = DateTime.UtcNow.Date;
        DuplicateSet Set(long mb, params (string Path, int DaysAgo)[] files) =>
            new(mb * 1024 * 1024, files.Select(f => new DuplicateFile(Path.Combine(me, f.Path), day.AddDays(-f.DaysAgo))).ToList());
        return
        [
            Set(4300, (@"Videos\Showreel 2026 final.mp4", 40), (@"Downloads\Showreel 2026 final.mp4", 12), (@"Desktop\Showreel for client.mp4", 3)),
            Set(1800, (@"Documents\Rhino projects\Pavilion\Pavilion facade.3dm", 60), (@"Documents\Rhino projects\Pavilion\Pavilion facade - Copy.3dm", 21)),
            Set(640, (@"Downloads\Blender-4.2-windows-x64.zip", 90), (@"Downloads\Blender-4.2-windows-x64 (1).zip", 89)),
            Set(96, (@"Pictures\Renders\Chair study 4K.png", 14), (@"Documents\Portfolio\Chair study 4K.png", 9)),
        ];
    }
}

/// <summary>One file kept more than once: the copies, oldest first.</summary>
public sealed class DuplicateGroup : ObservableObject
{
    private readonly DuplicateSet _set;

    public DuplicateGroup(DuplicateSet set, bool demo, Action changed)
    {
        _set = set;
        Copies = new ObservableCollection<DuplicateCopy>(set.Files.Select((f, i) => new DuplicateCopy(f, i == 0, demo, this, changed)));
    }

    public string Name => _set.Name;
    public long Wasted => _set.Size * (Remaining - 1);
    public int Remaining => Copies.Count(c => !c.IsRecycled);
    public string Detail => $"{Format.Bytes(_set.Size)} each · {Remaining} copies · {Format.Bytes(Wasted)} to free";
    public bool Done => Remaining <= 1;
    public ObservableCollection<DuplicateCopy> Copies { get; }
    internal DuplicateSet Set => _set;

    internal void Refresh()
    {
        Raise(nameof(Detail));
        foreach (var c in Copies) c.Refresh();
    }
}

public sealed class DuplicateCopy : ObservableObject
{
    private readonly DuplicateFile _file;
    private readonly DuplicateGroup _group;
    private readonly Action _changed;
    private readonly bool _demo;
    private bool _confirming;
    private string? _message;

    public DuplicateCopy(DuplicateFile file, bool original, bool demo, DuplicateGroup group, Action changed)
    {
        _file = file;
        _group = group;
        _changed = changed;
        _demo = demo;
        IsOriginal = original;
        ShowCommand = new RelayCommand(_ =>
        {
            if (_demo) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{file.Path}\"") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        });
        RecycleCommand = new RelayCommand(_ => Recycle(), _ => CanRecycle);
    }

    public string Folder => Path.GetDirectoryName(_file.Path) ?? "";
    public string FileName => Path.GetFileName(_file.Path);
    public string When => $"Changed {Format.Ago(new DateTimeOffset(_file.Modified, TimeSpan.Zero))}";
    public bool IsOriginal { get; }
    public bool IsRecycled { get; private set; }
    /// <summary>The last copy left is never offered for the Recycle Bin.</summary>
    public bool CanRecycle => !IsRecycled && _group.Remaining > 1;
    public string RecycleText => _confirming ? "SURE? CLICK AGAIN" : "RECYCLE";
    public string RecycleName => $"Recycle {_file.Path}";
    public string Tag => IsRecycled ? "IN THE RECYCLE BIN" : IsOriginal ? "ORIGINAL" : "";
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public ICommand ShowCommand { get; }
    public ICommand RecycleCommand { get; }

    internal void Refresh()
    {
        Raise(nameof(CanRecycle));
        Raise(nameof(Tag));
        CommandManager.InvalidateRequerySuggested();
    }

    private void Recycle()
    {
        if (!_confirming) { _confirming = true; Raise(nameof(RecycleText)); return; }
        _confirming = false;
        Raise(nameof(RecycleText));
        try
        {
            if (!_demo)
            {
                if (!DuplicateFinder.SafeToRemove(_group.Set, _file))
                {
                    Message = "This copy, or the others, changed since the search. Look again before removing anything.";
                    return;
                }
                Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(_file.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs,
                    Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            IsRecycled = true;
            Message = null;
            _group.Refresh();
            _changed();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Message = e.Message;
        }
    }
}
