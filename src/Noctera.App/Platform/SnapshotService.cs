using System.IO;
using System.Windows.Threading;
using Microsoft.Win32;
using Noctera.Core.Snapshots;

namespace Noctera.App.Platform;

/// <summary>
/// Watches the chosen folders and keeps a copy of each project file a few seconds after it is saved.
/// Reads the originals only; copies go to the snapshot folder.
/// </summary>
public sealed class SnapshotService : IDisposable
{
    private readonly SnapshotSettingsStore _settingsStore;
    private readonly bool _demo;
    private readonly string _demoRoot;
    private readonly List<FileSystemWatcher> _watchers = [];
    private readonly Dictionary<string, (DateTime Due, int Tries)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private DateTime _lastPrune = DateTime.MinValue;
    private bool _working;

    internal SnapshotService(SnapshotSettingsStore settingsStore, bool demo, string demoRoot)
    {
        _settingsStore = settingsStore;
        _demo = demo;
        _demoRoot = demoRoot;
        Settings = settingsStore.Load();
        _timer.Tick += async (_, _) => await WorkAsync();
    }

    public SnapshotSettings Settings { get; private set; }
    public SnapshotStore Store => new(_demo ? _demoRoot : Settings.Root ?? SnapshotStore.DefaultRoot);
    public string? LastActivity { get; private set; }
    /// <summary>Raised on the UI thread when copies are taken or settings change.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_demo) { DemoSnapshots.Create(_demoRoot); Settings = DemoSnapshots.Settings; Changed?.Invoke(); return; }
        Rewatch();
        _timer.Start();
    }

    public void Update(SnapshotSettings settings)
    {
        var added = settings.Folders.Except(Settings.Folders, StringComparer.OrdinalIgnoreCase).ToList();
        var nowOn = settings.Enabled && !Settings.Enabled;
        Settings = settings;
        if (!_demo)
        {
            _settingsStore.Save(settings);
            Rewatch();
            // So there is a copy of current work straight away: files saved in the last three days.
            foreach (var folder in nowOn ? settings.Folders : added) QueueRecent(folder);
        }
        Changed?.Invoke();
    }

    /// <summary>Copies every project file saved in the last three days in a folder, without waiting for the next save.</summary>
    public void QueueRecent(string folder)
    {
        if (!Settings.Enabled || !Directory.Exists(folder)) return;
        try
        {
            var since = DateTime.Now.AddDays(-3);
            foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
                if (SnapshotRules.IsProjectFile(f) && File.GetLastWriteTime(f) > since)
                    lock (_pending) _pending[f] = (DateTime.Now, 0);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private void Rewatch()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        if (!Settings.Enabled) return;
        foreach (var folder in Settings.Folders.Where(Directory.Exists))
        {
            var w = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            w.Changed += (_, e) => Saw(e.FullPath);
            w.Created += (_, e) => Saw(e.FullPath);
            // Many apps save to a temporary name and then rename it over the original.
            w.Renamed += (_, e) => Saw(e.FullPath);
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    private void Saw(string path)
    {
        if (!SnapshotRules.IsProjectFile(path)) return;
        lock (_pending) _pending[path] = (DateTime.Now.AddSeconds(5), 0); // wait for the save to finish
    }

    private async Task WorkAsync()
    {
        if (_working) return;
        _working = true;
        try
        {
            List<string> due;
            lock (_pending) due = _pending.Where(p => p.Value.Due <= DateTime.Now).Select(p => p.Key).ToList();
            var store = Store;
            var took = false;
            foreach (var path in due)
            {
                SnapshotOutcome outcome;
                try { outcome = await store.TakeAsync(path, DateTime.Now); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { outcome = SnapshotOutcome.Busy; }
                lock (_pending)
                {
                    var tries = _pending.TryGetValue(path, out var p) ? p.Tries : 0;
                    if (outcome == SnapshotOutcome.Busy && tries < 40) _pending[path] = (DateTime.Now.AddSeconds(15), tries + 1);
                    else _pending.Remove(path);
                }
                if (outcome is SnapshotOutcome.Taken or SnapshotOutcome.Replaced)
                {
                    took = true;
                    LastActivity = $"Kept {Path.GetFileName(path)} at {DateTime.Now:HH:mm}.";
                }
            }
            if (DateTime.Now - _lastPrune > TimeSpan.FromHours(1) || took)
            {
                _lastPrune = DateTime.Now;
                await Task.Run(() => store.Prune(DateTime.Now, Settings.BudgetGb * 1024L * 1024 * 1024));
            }
            if (took) Changed?.Invoke();
        }
        finally { _working = false; }
    }

    /// <summary>Folders the person has worked in lately, from Rhino's and Blender's recent-files lists.</summary>
    public static IReadOnlyList<string> SuggestFolders()
    {
        var files = new List<string>();
        try
        {
            using var mcneel = Registry.CurrentUser.OpenSubKey(@"Software\McNeel\Rhinoceros");
            if (mcneel is not null) CollectPaths(mcneel, files, depth: 0);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        try
        {
            var blender = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blender Foundation", "Blender");
            if (Directory.Exists(blender))
                foreach (var list in Directory.GetFiles(blender, "recent-files.txt", SearchOption.AllDirectories))
                    files.AddRange(File.ReadAllLines(list));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        return files.Where(SnapshotRules.IsProjectFile)
            .Select(Path.GetDirectoryName).OfType<string>()
            .Where(Directory.Exists)
            .GroupBy(d => d, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key).Take(6).ToList();
    }

    private static void CollectPaths(RegistryKey key, List<string> into, int depth)
    {
        foreach (var name in key.GetValueNames())
            if (key.GetValue(name) is string v && (v.EndsWith(".3dm", StringComparison.OrdinalIgnoreCase) || v.EndsWith(".gh", StringComparison.OrdinalIgnoreCase)))
                into.Add(v.Trim('"'));
        if (depth >= 5) return;
        foreach (var sub in key.GetSubKeyNames())
        {
            using var child = key.OpenSubKey(sub);
            if (child is not null) CollectPaths(child, into, depth + 1);
        }
    }

    public void Dispose()
    {
        _timer.Stop();
        foreach (var w in _watchers) w.Dispose();
    }
}

/// <summary>Demo mode: a few made-up project files with copies, in a temporary folder.</summary>
internal static class DemoSnapshots
{
    public static readonly SnapshotSettings Settings = new()
    {
        Enabled = true,
        Folders = [@"C:\Users\you\Documents\Rhino projects", @"C:\Users\you\Documents\ZBrush"],
    };

    public static void Create(string root)
    {
        var now = DateTime.Now;
        Write(root, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm", "pavilion-1", 1_200_000, now,
            [TimeSpan.FromMinutes(12), TimeSpan.FromMinutes(40), TimeSpan.FromHours(3), TimeSpan.FromDays(1.2), TimeSpan.FromDays(2.4), TimeSpan.FromDays(9)]);
        Write(root, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.gh", "gh-1", 240_000, now,
            [TimeSpan.FromMinutes(14), TimeSpan.FromHours(5), TimeSpan.FromDays(3)]);
        Write(root, @"C:\Users\you\Documents\ZBrush\Bust study.zpr", "bust-1", 800_000, now,
            [TimeSpan.FromHours(20), TimeSpan.FromDays(1.5)]);
    }

    private static void Write(string root, string source, string id, int size, DateTime now, TimeSpan[] ages)
    {
        var folder = Path.Combine(root, $"{Path.GetFileName(source)}-{id}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "source.txt"), source);
        var data = new byte[size];
        foreach (var age in ages)
            File.WriteAllBytes(Path.Combine(folder, (now - age).ToString("yyyy-MM-dd HH-mm-ss") + Path.GetExtension(source)), data);
    }
}
