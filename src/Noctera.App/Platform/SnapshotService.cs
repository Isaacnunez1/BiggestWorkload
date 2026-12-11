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
    private DateTime _lastPlaceCheck = DateTime.Now;
    private HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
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
        var nowEverywhere = settings.Enabled && settings.Everywhere && !(Settings.Enabled && Settings.Everywhere);
        Settings = settings;
        if (!_demo)
        {
            _settingsStore.Save(settings);
            Rewatch();
            // So there is a copy of current work straight away: files saved in the last three days.
            // Off the UI thread: a shared drive can hold thousands of folders.
            var toSearch = (nowOn ? settings.Folders : added).ToList();
            _ = Task.Run(() => { foreach (var folder in toSearch) QueueRecent(folder); });
            // Every drive is too much to search, so start from the project files Windows and Rhino say were opened lately.
            if (nowEverywhere) _ = Task.Run(QueueRecentlyOpened);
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

    private void QueueRecentlyOpened()
    {
        var since = DateTime.Now.AddDays(-3);
        foreach (var f in RecentProjectFiles().Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (SnapshotRules.IsProjectFile(f) && !SnapshotPlaces.IsSkippedWhenEverywhere(f) && File.Exists(f) && File.GetLastWriteTime(f) > since)
                    lock (_pending) _pending[f] = (DateTime.Now, 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
    }

    /// <summary>What can be watched right now: a network drive may not be connected yet.</summary>
    private List<string> Places() =>
        (Settings.Enabled && Settings.Everywhere ? Drives() : []).Concat(Settings.Folders.Where(SafeExists))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private static bool SafeExists(string folder)
    {
        try { return Directory.Exists(folder); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>
    /// Once a minute: a network drive that was not connected when Windows started (or dropped and came back)
    /// is watched as soon as it appears, and what was saved there meanwhile is copied.
    /// </summary>
    private void CheckPlaces()
    {
        if (!Settings.Enabled || DateTime.Now - _lastPlaceCheck < TimeSpan.FromMinutes(1)) return;
        _lastPlaceCheck = DateTime.Now;
        _ = Task.Run(() =>
        {
            var now = Places();
            if (now.Count == _watched.Count && now.All(_watched.Contains)) return;
            var back = Settings.Folders.Where(f => now.Contains(f) && !_watched.Contains(f)).ToList();
            _timer.Dispatcher.BeginInvoke(Rewatch);
            foreach (var folder in back) QueueRecent(folder);
        });
    }

    /// <summary>The PC's own drives (not USB sticks, network or optical drives).</summary>
    public static IReadOnlyList<string> Drives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.RootDirectory.FullName).ToList(); }
        catch (IOException) { return []; }
    }

    private void Rewatch()
    {
        foreach (var w in _watchers) w.Dispose();
        _watchers.Clear();
        if (!Settings.Enabled) { _watched.Clear(); return; }
        var places = Places();
        _watched = new HashSet<string>(places, StringComparer.OrdinalIgnoreCase);
        foreach (var folder in places)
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
            // A shared drive can drop off the network; start watching again a little later.
            w.Error += (_, _) => _timer.Dispatcher.BeginInvoke(async () => { await Task.Delay(TimeSpan.FromSeconds(30)); Rewatch(); });
            w.EnableRaisingEvents = true;
            _watchers.Add(w);
        }
    }

    private void Saw(string path)
    {
        if (!SnapshotRules.IsProjectFile(path)) return;
        // Inside a chosen folder everything counts; across whole drives, Windows, programs and app data do not.
        var chosen = Settings.Folders.Any(f => path.StartsWith(f.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase) && Path.GetPathRoot(f)?.TrimEnd('\\') != f.TrimEnd('\\'));
        if (!chosen && SnapshotPlaces.IsSkippedWhenEverywhere(path)) return;
        lock (_pending) _pending[path] = (DateTime.Now.AddSeconds(5), 0); // wait for the save to finish
    }

    private async Task WorkAsync()
    {
        if (_working) return;
        CheckPlaces();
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

    /// <summary>
    /// Folders where project files were opened lately: Windows' own Recent list (files opened
    /// through any Open or Save dialog), Rhino's settings files and registry, and Blender's recent files.
    /// </summary>
    public static IReadOnlyList<string> SuggestFolders() =>
        RecentProjectFiles().Where(f => f.Length > 3 && SnapshotRules.IsProjectFile(f))
            .Select(f => { try { return Path.GetDirectoryName(f); } catch (ArgumentException) { return null; } }).OfType<string>()
            .Where(Directory.Exists)
            .GroupBy(d => d.TrimEnd('\\'), StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(g => g.Count())
            .Select(g => g.Key).Take(6).ToList();

    /// <summary>Project files opened lately, from Windows' Recent list, Rhino and Blender. May name files that no longer exist.</summary>
    public static List<string> RecentProjectFiles()
    {
        var files = new List<string>();
        void Try(Action read)
        {
            try { read(); }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }

        Try(() => files.AddRange(WindowsRecent()));
        Try(() =>
        {
            using var mcneel = Registry.CurrentUser.OpenSubKey(@"Software\McNeel\Rhinoceros");
            if (mcneel is not null) CollectPaths(mcneel, files, depth: 0);
        });
        Try(() =>
        {
            // Rhino 6 and later keep their recent files in XML settings, not the registry.
            var rhino = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "McNeel", "Rhinoceros");
            if (!Directory.Exists(rhino)) return;
            foreach (var xml in Directory.GetFiles(rhino, "*.xml", SearchOption.AllDirectories).Where(f => new FileInfo(f).Length < 8_000_000))
                foreach (System.Text.RegularExpressions.Match m in ProjectPath.Matches(File.ReadAllText(xml)))
                    files.Add(System.Net.WebUtility.HtmlDecode(m.Value));
        });
        Try(() =>
        {
            var blender = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Blender Foundation", "Blender");
            if (Directory.Exists(blender))
                foreach (var list in Directory.GetFiles(blender, "recent-files.txt", SearchOption.AllDirectories))
                    files.AddRange(File.ReadAllLines(list));
        });

        return files;
    }

    private static readonly System.Text.RegularExpressions.Regex ProjectPath = new(
        @"[A-Za-z]:\\[^""<>|\r\n*?]+?\.(3dm|gh|ghx)(?![A-Za-z0-9])", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Targets of Windows' Recent shortcuts named like "Pavilion.3dm.lnk", newest first.</summary>
    private static IEnumerable<string> WindowsRecent()
    {
        var recent = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
        if (!Directory.Exists(recent)) yield break;
        var links = new DirectoryInfo(recent).GetFiles("*.lnk")
            .Where(f => SnapshotRules.IsProjectFile(Path.GetFileNameWithoutExtension(f.Name)))
            .OrderByDescending(f => f.LastWriteTimeUtc).Take(60);
        foreach (var link in links)
            if (Shortcut.Target(link.FullName) is { } target) yield return target;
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
