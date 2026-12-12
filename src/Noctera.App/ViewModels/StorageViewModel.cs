using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Noctera.Core.Storage;

namespace Noctera.App.ViewModels;

/// <summary>Storage: what fills each drive, largest first. Anything outside Windows and programs can go to the Recycle Bin.</summary>
public sealed class StorageViewModel : ObservableObject
{
    private readonly bool _demo;
    private readonly string[] _guarded;
    private CancellationTokenSource? _scan;
    private StorageNode? _current;
    private string _status = "Choose a drive to see what fills it.";

    public StorageViewModel(bool demo)
    {
        _demo = demo;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        _guarded =
        [
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            Path.Combine(profile, "AppData"),
        ];
        UpCommand = new RelayCommand(_ => { if (_current?.Parent is { } p) Show(p); }, _ => _current?.Parent is not null);
        foreach (var d in demo ? ["C:\\", "D:\\"] : DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name))
            Drives.Add(new StorageDrive(d.TrimEnd('\\'), () => _ = ScanAsync(d)));
    }

    public ObservableCollection<StorageDrive> Drives { get; } = [];
    public ObservableCollection<StorageItem> Items { get; } = [];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Where => _current is null ? "" : $"{_current.Path} · {Format.Bytes(_current.Bytes)} in {_current.Files:N0} files";
    public bool HasMap => _current is not null;
    public ICommand UpCommand { get; }

    public async Task ScanAsync(string root)
    {
        _scan?.Cancel();
        var cts = _scan = new CancellationTokenSource();
        foreach (var d in Drives) d.IsSelected = root.StartsWith(d.Name, StringComparison.OrdinalIgnoreCase);
        Status = $"Measuring {root.TrimEnd('\\')}… This reads every folder once and can take a minute on a large drive.";
        _current = null;
        Items.Clear();
        Raise(nameof(Where)); Raise(nameof(HasMap));
        var progress = new Action<long>(n => System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (!cts.IsCancellationRequested) Status = $"Measuring {root.TrimEnd('\\')}… {n:N0} files so far.";
        }));
        try
        {
            var map = await Task.Run(() => _demo ? DemoMap(root) : StorageMap.Scan(root, progress, cts.Token), cts.Token);
            Status = "Largest first. Open a folder to look inside. Windows, installed programs and app data are shown but not offered for deletion: uninstall programs instead, and use Clean up for caches.";
            Show(map);
        }
        catch (OperationCanceledException) { }
    }

    private void Show(StorageNode node)
    {
        _current = node;
        Items.Clear();
        foreach (var c in node.Children.Take(40))
            Items.Add(new StorageItem(c, node.Bytes, StorageMap.CanRecycle(c.Path, Environment.GetFolderPath(Environment.SpecialFolder.Windows), _guarded),
                Show, Recycle));
        Raise(nameof(Where)); Raise(nameof(HasMap));
        CommandManager.InvalidateRequerySuggested();
    }

    private string? Recycle(StorageNode node)
    {
        try
        {
            if (!_demo)
            {
                if (node.IsFolder)
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(node.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
                else
                    Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(node.Path, Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            }
            node.Remove();
            if (_current is not null) Show(_current);
            Status = $"{node.Name} ({Format.Bytes(node.Bytes)}) is in the Recycle Bin. Empty it to get the space back, or restore it from there.";
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            return e.Message;
        }
    }

    private static StorageNode DemoMap(string root)
    {
        var map = new StorageNode(root, root, true);
        void Add(StorageNode parent, string name, long gb, bool folder = true, long files = 1200)
        {
            var n = new StorageNode(name, Path.Combine(parent.Path, name), folder) { Bytes = gb * 1024L * 1024 * 1024, Files = folder ? files : 1, Parent = parent };
            parent.Children.Add(n);
            for (var p = parent; p is not null; p = p.Parent) { p.Bytes += n.Bytes; p.Files += n.Files; }
        }
        Add(map, "Users", 0);
        var users = map.Children[0];
        Add(users, "Isaac", 0);
        var me = users.Children[0];
        Add(me, "KeyShot renders", 212, files: 3400);
        Add(me, "Downloads", 96, files: 880);
        Add(me, "Rhino projects", 74, files: 5200);
        Add(me, "Old exports.zip", 18, folder: false);
        Add(map, "Program Files", 140, files: 90000);
        Add(map, "Windows", 38, files: 210000);
        map.Children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
        return map;
    }
}

public sealed class StorageDrive(string name, Action scan) : ObservableObject
{
    private bool _isSelected;
    public string Name { get; } = name;
    public bool IsSelected { get => _isSelected; set => Set(ref _isSelected, value); }
    public ICommand ScanCommand { get; } = new RelayCommand(_ => scan());
    public string ScanName => $"Measure drive {name}";
}

public sealed class StorageItem : ObservableObject
{
    private readonly StorageNode _node;
    private readonly Func<StorageNode, string?> _recycle;
    private bool _confirming;
    private string? _message;

    public StorageItem(StorageNode node, long parentBytes, bool canRecycle, Action<StorageNode> open, Func<StorageNode, string?> recycle)
    {
        _node = node;
        _recycle = recycle;
        CanRecycle = canRecycle;
        Share = parentBytes <= 0 ? 0 : (double)node.Bytes / parentBytes;
        OpenCommand = new RelayCommand(_ => open(node), _ => node.IsFolder && node.Children.Count > 0);
        ShowCommand = new RelayCommand(_ =>
        {
            try { Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{node.Path}\"") { UseShellExecute = true }); }
            catch (System.ComponentModel.Win32Exception) { }
        });
        RecycleCommand = new RelayCommand(_ =>
        {
            if (!_confirming) { _confirming = true; Raise(nameof(RecycleText)); return; }
            Message = _recycle(_node);
        });
    }

    public string Name => _node.Name;
    public string Size => Format.Bytes(_node.Bytes);
    public string Kind => _node.IsFolder ? $"Folder · {_node.Files:N0} files" : "File";
    public double Share { get; }
    public double BarWidth => Math.Max(2, Share * 260);
    public string Percent => $"{Share:P0}";
    public bool CanRecycle { get; }
    public bool IsFolder => _node.IsFolder;
    public string RecycleText => _confirming ? "SURE? CLICK AGAIN" : "RECYCLE";
    public string RecycleName => $"Recycle {Name}";
    public string OpenName => $"Open {Name}";
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public ICommand OpenCommand { get; }
    public ICommand ShowCommand { get; }
    public ICommand RecycleCommand { get; }
}
