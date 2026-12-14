using System.IO;
using System.Runtime.InteropServices;
using System.Text;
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
    private readonly Dictionary<string, (DateTime Due, int Tries)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private DateTime _lastPrune = DateTime.MinValue;
    private bool _working;
    // Auto-save: when each chosen file was last copied on the interval; copies the crash guard asked for.
    private readonly Dictionary<string, DateTime> _autoSaved = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _keepNow = new(StringComparer.OrdinalIgnoreCase);
    private readonly CrashGuard _guard = new();
    private readonly CrashSampler _sampler = new();
    // Auto-save follows open files: what is open in creative apps now.
    private readonly OpenFileScanner _scanner = new();
    private IReadOnlyList<OpenFile> _open = [];
    private DateTime _lastScan = DateTime.MinValue;

    internal SnapshotService(SnapshotSettingsStore settingsStore, bool demo, string demoRoot)
    {
        _settingsStore = settingsStore;
        _demo = demo;
        _demoRoot = demoRoot;
        Settings = settingsStore.Load();
        _timer.Tick += async (_, _) => await WorkAsync();
    }

    public SnapshotSettings Settings { get; private set; }
    /// <summary>Where Noctera and the Rhino plug-in leave each other requests and copies.</summary>
    public static string RhinoFolder => RhinoLink.Folder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));

    /// <summary>The Rhinos running with the plug-in loaded. The demo shows one.</summary>
    public bool DemoRhinoAdded { get; set; }

    public IReadOnlyList<RhinoLink.PlugIn> RhinoRunning() => _demo
        ? !DemoRhinoAdded ? [] : [new RhinoLink.PlugIn(7101, "8.26", "net7", [@"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm"])]
        : RhinoLink.Running(RhinoFolder, IsAlive);

    private static bool IsAlive(int pid)
    {
        try { using var p = System.Diagnostics.Process.GetProcessById(pid); return !p.HasExited; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>Project files open in creative apps now, wherever they are saved. The demo shows three.</summary>
    public IReadOnlyList<OpenFile> OpenNow => _demo ? DemoSnapshots.Open : _open;

    /// <summary>
    /// What auto-save copies on its interval: the files open now (unless turned off or skipped) and the files chosen by hand.
    /// </summary>
    public IReadOnlyList<string> AutoSaveTargets() =>
        (Settings.AutoSaveOpen ? OpenNow.Select(f => f.Path).OfType<string>() : [])
            .Where(f => !Settings.AutoSaveSkipped.Contains(f, StringComparer.OrdinalIgnoreCase))
            .Concat(Settings.AutoSaveFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public SnapshotStore Store => new(_demo ? _demoRoot : Settings.Root ?? SnapshotStore.DefaultRoot);
    public string? LastActivity { get; private set; }
    /// <summary>The crash guard's last copy, e.g. "14:32 · Rhino stopped responding: copied Pavilion facade.3dm".</summary>
    public string? LastGuard { get; private set; }
    /// <summary>Raised on the UI thread when copies are taken or settings change.</summary>
    public event Action? Changed;

    public void Start()
    {
        if (_demo)
        {
            DemoSnapshots.Create(_demoRoot);
            Settings = DemoSnapshots.Settings;
            LastGuard = $"{DateTime.Now.AddMinutes(-26):HH:mm} · Rhino had been working much longer than usual: copied Pavilion facade.3dm and Rhino's AutoSave.";
            Changed?.Invoke();
            return;
        }
        _timer.Start();
    }

    public void Update(SnapshotSettings settings)
    {
        Settings = settings;
        if (!_demo) _settingsStore.Save(settings);
        Changed?.Invoke();
    }

    /// <summary>
    /// Called with each list of running programs (on the watcher's thread). When a creative app shows a sign that often
    /// comes before a crash, the chosen files and the app's own newest autosave are copied straight away.
    /// </summary>
    public void Watch(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running, bool heatThrottling)
    {
        if (!_demo && Settings.AutoSaveOpen && DateTime.Now - _lastScan > TimeSpan.FromSeconds(5)) ScanOpen(running);
        if (_demo || !Settings.CrashGuard) return;
        var (apps, system) = _sampler.Sample(running, heatThrottling);
        if (apps.Count == 0) return;
        foreach (var e in _guard.Feed(DateTime.Now, apps, system))
        {
            // The chosen files, and whatever is open in the app that looks like it may crash.
            var files = Settings.AutoSaveFiles
                .Concat(Settings.AutoSaveOpen ? OpenNow.Where(f => f.App.Equals(e.App, StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).OfType<string>() : [])
                .Distinct(StringComparer.OrdinalIgnoreCase).Where(File.Exists).ToList();
            var names = files.Select(f => Path.GetFileName(f)).ToList();
            // With the plug-in in Rhino, the open model itself, unsaved work included, is copied as soon as Rhino can.
            if (e.App.Equals("Rhino", StringComparison.OrdinalIgnoreCase) && RhinoRunning().Count > 0)
            {
                try { RhinoLink.WriteRequest(RhinoFolder, e.Why, [], DateTime.Now); names.Add("the open Rhino model"); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            if (CrashSampler.NewestAutosave(e.App) is { } autosave) { files.Add(autosave); names.Add($"{e.App}'s AutoSave"); }
            System.Diagnostics.Debug.WriteLine($"Crash guard: {e.Why}; copying {files.Count} file(s)");
            if (names.Count == 0) continue;
            lock (_pending)
                foreach (var f in files)
                {
                    _pending[f] = (DateTime.Now, 0);
                    _keepNow.Add(f);
                }
            LastGuard = $"{e.At:HH:mm} · {e.Why}: copied {string.Join(" and ", names)}.";
            _timer.Dispatcher.BeginInvoke(() => Changed?.Invoke());
        }
    }

    /// <summary>Looks again at what is open; tells the page when that changed.</summary>
    private void ScanOpen(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        _lastScan = DateTime.Now;
        try
        {
            var exact = RhinoRunning().SelectMany(r => r.Docs).Where(d => d.Length > 0)
                .Select(d => new OpenFile(OpenFiles.FileName(d), d, "Rhino")).ToList();
            var now = _scanner.Scan(running, [], exact);
            if (now.Select(Key).SequenceEqual(_open.Select(Key), StringComparer.OrdinalIgnoreCase)) return;
            _open = now;
            _timer.Dispatcher.BeginInvoke(() => Changed?.Invoke());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            System.Diagnostics.Debug.WriteLine($"Open files: {e.Message}");
        }

        static string Key(OpenFile f) => f.Path ?? "?" + f.Name;
    }

    /// <summary>
    /// Queues each open or chosen file whose interval has come round. Unchanged files are skipped when copied.
    /// A model open in Rhino with the plug-in is also copied from Rhino itself, unsaved work included.
    /// </summary>
    private void QueueAutoSaves()
    {
        var now = DateTime.Now;
        var due = new List<string>();
        var opened = OpenNow.Select(f => f.Path).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in AutoSaveTargets())
        {
            if (_autoSaved.TryGetValue(f, out var last)) { if (!AutoSaveIntervals.IsDue(last, now, Settings.IntervalMinutes)) continue; }
            // A file just opened is copied straight away (unchanged files are skipped); one chosen by hand, one interval on.
            else if (!opened.Contains(f)) { _autoSaved[f] = now; continue; }
            _autoSaved[f] = now;
            if (!File.Exists(f)) continue;
            due.Add(f);
            lock (_pending)
            {
                _pending[f] = (now, 0);
                _keepNow.Add(f);
            }
        }
        if (due.Count == 0 || !due.Any(f => f.EndsWith(".3dm", StringComparison.OrdinalIgnoreCase))) return;
        var open = RhinoRunning().SelectMany(r => r.Docs).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var inRhino = due.Where(open.Contains).ToList();
        if (inRhino.Count == 0) return;
        try { RhinoLink.WriteRequest(RhinoFolder, $"Every {(Settings.IntervalMinutes == 60 ? "hour" : $"{Settings.IntervalMinutes} minutes")}", inRhino, now); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Moves copies the Rhino plug-in made into the snapshot store.</summary>
    private bool AdoptRhinoCopies(SnapshotStore store)
    {
        var took = false;
        foreach (var c in RhinoLink.Waiting(RhinoFolder))
        {
            try
            {
                store.Adopt(RhinoLink.SourceFor(c, store.Root), c.File, c.At);
                File.Delete(Path.ChangeExtension(c.File, ".txt"));
                took = true;
                LastActivity = $"Kept {c.Name} from Rhino at {c.At:HH:mm}" + (c.Reason.Length > 0 ? $" ({c.Reason})." : ".");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // still being written or moved: next time
        }
        return took;
    }

    private async Task WorkAsync()
    {
        if (_working) return;
        QueueAutoSaves();
        _working = true;
        try
        {
            List<string> due;
            lock (_pending) due = _pending.Where(p => p.Value.Due <= DateTime.Now).Select(p => p.Key).ToList();
            var store = Store;
            var took = !_demo && await Task.Run(() => AdoptRhinoCopies(store));
            foreach (var path in due)
            {
                bool keep;
                lock (_pending) keep = _keepNow.Contains(path);
                SnapshotOutcome outcome;
                try { outcome = await store.TakeAsync(path, DateTime.Now, keep: keep); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { outcome = SnapshotOutcome.Busy; }
                lock (_pending)
                {
                    var tries = _pending.TryGetValue(path, out var p) ? p.Tries : 0;
                    if (outcome == SnapshotOutcome.Busy && tries < 40) _pending[path] = (DateTime.Now.AddSeconds(15), tries + 1);
                    else { _pending.Remove(path); _keepNow.Remove(path); }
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
    }
}

/// <summary>Demo mode: a few made-up project files with copies, in a temporary folder.</summary>
internal static class DemoSnapshots
{
    public static readonly SnapshotSettings Settings = new()
    {
        Enabled = true,
        Folders = [@"C:\Users\you\Documents\Rhino projects", @"C:\Users\you\Documents\ZBrush"],
        AutoSaveFiles = [@"C:\Users\you\Documents\Rhino projects\Pavilion facade.gh"],
    };

    /// <summary>What the demo has open: a model in Documents, one on the studio's shared drive, a render on the desktop.</summary>
    public static readonly IReadOnlyList<OpenFile> Open =
    [
        new("Pavilion facade.3dm", @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm", "Rhino"),
        new("Tower massing.3dm", @"\\studio-nas\Projects\Tower\Tower massing.3dm", "Rhino"),
        new("Site plan render.psd", @"C:\Users\you\Desktop\Site plan render.psd", "Photoshop"),
    ];

    public static void Create(string root)
    {
        var now = DateTime.Now;
        Write(root, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm", "pavilion-1", 1_200_000, now,
            [TimeSpan.FromMinutes(12), TimeSpan.FromMinutes(40), TimeSpan.FromHours(3), TimeSpan.FromDays(1.2), TimeSpan.FromDays(2.4), TimeSpan.FromDays(9)]);
        Write(root, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.gh", "gh-1", 240_000, now,
            [TimeSpan.FromMinutes(14), TimeSpan.FromHours(5), TimeSpan.FromDays(3)]);
        Write(root, @"\\studio-nas\Projects\Tower\Tower massing.3dm", "tower-1", 2_400_000, now,
            [TimeSpan.FromMinutes(6), TimeSpan.FromHours(2), TimeSpan.FromDays(1)]);
        Write(root, @"C:\Users\you\Desktop\Site plan render.psd", "site-1", 900_000, now,
            [TimeSpan.FromMinutes(9), TimeSpan.FromHours(4)]);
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
