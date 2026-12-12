using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Network;

namespace Noctera.App.ViewModels;

/// <summary>Shared drives: how quickly each network drive answers right now. Only lists folders; changes nothing.</summary>
public sealed class SharedDrivesViewModel : ObservableObject
{
    private readonly bool _demo;
    private readonly SnapshotService _snapshots;
    private bool _busy;
    private string _summary = "";

    public SharedDrivesViewModel(bool demo, SnapshotService snapshots)
    {
        _demo = demo;
        _snapshots = snapshots;
        CheckCommand = new AsyncCommand(CheckAsync, () => !_busy);
    }

    public ObservableCollection<SharedDriveItem> Drives { get; } = [];
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public ICommand CheckCommand { get; }

    /// <summary>Mapped network drives, plus any shared folders chosen for project copies.</summary>
    private List<(string Name, string Path)> Targets()
    {
        if (_demo) return [("P: cadcam", @"\\demo\cadcam"), ("S: renders", @"\\demo\renders")];
        var list = new List<(string, string)>();
        foreach (var d in DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Network))
        {
            var label = "";
            try { label = d.IsReady ? d.VolumeLabel : ""; } catch (IOException) { }
            list.Add(($"{d.Name.TrimEnd('\\')} {label}".Trim(), d.Name));
        }
        foreach (var f in _snapshots.Settings.Folders.Where(f => f.StartsWith(@"\\", StringComparison.Ordinal)))
            if (!list.Any(l => f.StartsWith(l.Item2, StringComparison.OrdinalIgnoreCase))) list.Add((f, f));
        return list;
    }

    public async Task CheckAsync()
    {
        if (_busy) return;
        _busy = true;
        Summary = "Checking…";
        try
        {
            var targets = Targets();
            var results = await Task.WhenAll(targets.Select(t => _demo ? Task.FromResult(Demo(t.Name, t.Path)) : MeasureAsync(t.Name, t.Path)));
            Drives.Clear();
            foreach (var r in results) Drives.Add(new SharedDriveItem(r));
            Summary = results.Length == 0
                ? "No shared drives are connected to this PC. Mapped network drives (such as P:) show up here."
                : results.All(r => r.Speed is DriveSpeed.Fast or DriveSpeed.Fine)
                    ? "Every shared drive is answering normally. If an app is slow, the cause is on this PC, not the network."
                    : "One or more shared drives are slow or unreachable right now.";
        }
        finally { _busy = false; CommandManager.InvalidateRequerySuggested(); }
    }

    private static SharedDriveResult Demo(string name, string path) => name.StartsWith("P:")
        ? new SharedDriveResult(name, path, [TimeSpan.FromMilliseconds(38), TimeSpan.FromMilliseconds(41), TimeSpan.FromMilliseconds(52)], true)
        : new SharedDriveResult(name, path, [TimeSpan.FromMilliseconds(640), TimeSpan.FromMilliseconds(910), TimeSpan.FromMilliseconds(720)], true);

    /// <summary>Lists the folder three times; gives up after 6 seconds, as an unreachable server can hang for much longer.</summary>
    private static async Task<SharedDriveResult> MeasureAsync(string name, string path)
    {
        var work = Task.Run(() =>
        {
            var times = new List<TimeSpan>();
            for (var i = 0; i < 3; i++)
            {
                var sw = Stopwatch.StartNew();
                try { _ = Directory.EnumerateFileSystemEntries(path).Take(200).Count(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new SharedDriveResult(name, path, times, false); }
                times.Add(sw.Elapsed);
            }
            return new SharedDriveResult(name, path, times, true);
        });
        var first = await Task.WhenAny(work, Task.Delay(TimeSpan.FromSeconds(6)));
        return first == work ? await work : new SharedDriveResult(name, path, [], false);
    }
}

public sealed record SharedDriveItem(SharedDriveResult Result)
{
    public string Name => Result.Name;
    public string Verdict => Result.Verdict;
    public string Time => Result.Typical is { } t ? $"{t.TotalMilliseconds:0} ms to list a folder" : "";
    public string Advice => Result.Advice;
    public bool IsGood => Result.Speed is DriveSpeed.Fast or DriveSpeed.Fine;
}
