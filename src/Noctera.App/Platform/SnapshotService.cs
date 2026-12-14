using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Threading;
using Microsoft.Win32;
using Noctera.Core.Hardware;
using Noctera.Core.Snapshots;

namespace Noctera.App.Platform;

/// <summary>
/// Auto-save: copies what is open (and files added by hand) on a timer, numbered Tower_001, Tower_002…
/// Crash backup: when Rhino looks like it may crash, a numbered backup goes to its own Crash backups folder.
/// Reads the originals only; copies go to the snapshot folder.
/// </summary>
public sealed class SnapshotService : IDisposable
{
    private readonly SnapshotSettingsStore _settingsStore;
    private readonly bool _demo;
    private readonly string _demoRoot;
    // Copies waiting to be taken: auto-save copies, and crash backups (which go to their own folder).
    private readonly Dictionary<string, (DateTime Due, int Tries)> _pending = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (DateTime Due, int Tries)> _crashPending = new(StringComparer.OrdinalIgnoreCase);
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private DateTime _lastPrune = DateTime.MinValue;
    private bool _working;
    // Auto-save: when each file was last copied on the interval ("rhino:" for the request to the Rhino plug-in).
    private readonly Dictionary<string, DateTime> _autoSaved = new(StringComparer.OrdinalIgnoreCase);
    private const string RhinoKey = "rhino:";
    private readonly CrashGuard _guard = new();
    private readonly CrashSampler _sampler = new();
    // Auto-save follows open files: what is open in creative apps now.
    private readonly OpenFileScanner _scanner = new();
    private IReadOnlyList<OpenFile> _open = [];
    private DateTime _lastScan = DateTime.MinValue;
    // Without the plug-in: Rhino's AutoSave files waiting to be kept as copies of their models, and when each was last kept.
    private readonly List<(string Autosave, string Model)> _autosaveDue = [];
    private readonly Dictionary<string, DateTime> _autosaveKept = new(StringComparer.OrdinalIgnoreCase);
    private volatile bool _rhinoOpen;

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
    public IReadOnlyList<OpenFile> OpenNow => _demo ? DemoSnapshots.Open(_demoRoot) : _open;

    /// <summary>
    /// What auto-save copies on its interval: the files open now (unless turned off or skipped) and the files chosen by hand.
    /// </summary>
    public IReadOnlyList<string> AutoSaveTargets() =>
        (Settings.AutoSaveOpen ? OpenNow.Select(f => f.Path).OfType<string>() : [])
            .Where(f => !Settings.AutoSaveSkipped.Contains(f, StringComparer.OrdinalIgnoreCase))
            .Concat(Settings.AutoSaveFiles)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public SnapshotStore Store => new(_demo ? _demoRoot : Settings.Root ?? SnapshotStore.DefaultRoot);
    /// <summary>Crash backups, kept apart from the auto-save copies: "Crash backups" in the same place.</summary>
    public SnapshotStore CrashStore => new(Path.Combine(Store.Root, "Crash backups"));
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
            LastGuard = $"{DateTime.Now.AddMinutes(-26):HH:mm} · Rhino had been working much longer than usual: saved a backup of Pavilion facade.3dm.";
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
    /// Called with each list of running programs (on the watcher's thread). When Rhino shows a sign that often comes
    /// before a crash, a crash backup of what is open in it is saved straight away, to the Crash backups folder.
    /// </summary>
    public void Watch(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running, bool heatThrottling)
    {
        _rhinoOpen = running.Any(r => AppCatalog.ByExe(r.ExeName)?.Name == "Rhino");
        if (!_demo && Settings.AutoSaveOpen && DateTime.Now - _lastScan > TimeSpan.FromSeconds(5)) ScanOpen(running);
        if (_demo || !Settings.CrashGuard) return;
        var (apps, system) = _sampler.Sample(running, heatThrottling);
        if (apps.Count == 0) return;
        foreach (var e in _guard.Feed(DateTime.Now, apps, system))
        {
            if (!e.App.Equals("Rhino", StringComparison.OrdinalIgnoreCase)) continue;
            var files = new List<string>();
            var names = new List<string>();
            if (RhinoRunning().Count > 0)
            {
                // The plug-in saves each open model as it is now, unsaved work and models never saved included.
                try { RhinoLink.WriteRequest(RhinoFolder, e.Why, [], DateTime.Now, crash: true); names.Add("what is open in Rhino"); }
                catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            }
            else
            {
                // Without the plug-in: the open models as last saved, and Rhino's own AutoSave, which holds unsaved work.
                files.AddRange(OpenNow.Where(f => f.App.Equals("Rhino", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).OfType<string>().Where(File.Exists));
                names.AddRange(files.Select(f => Path.GetFileName(f)));
                if (CrashSampler.NewestAutosave(e.App) is { } autosave) { files.Add(autosave); names.Add("Rhino's AutoSave"); }
            }
            System.Diagnostics.Debug.WriteLine($"Crash guard: {e.Why}; backing up {files.Count} file(s)");
            if (names.Count == 0) continue;
            lock (_pending)
                foreach (var f in files.Distinct(StringComparer.OrdinalIgnoreCase)) _crashPending[f] = (DateTime.Now, 0);
            LastGuard = $"{e.At:HH:mm} · {e.Why}: saved a backup of {string.Join(" and ", names)}.";
            _timer.Dispatcher.BeginInvoke(() => Changed?.Invoke());
        }
    }

    /// <summary>Looks again at what is open; tells the page when that changed.</summary>
    private void ScanOpen(IReadOnlyList<Noctera.Core.WorkModes.RunningProcess> running)
    {
        _lastScan = DateTime.Now;
        try
        {
            var plugIns = RhinoRunning();
            var root = Store.Root;
            var exact = plugIns.SelectMany(r => r.Docs).Where(d => d.Length > 0)
                .Select(d => new OpenFile(OpenFiles.FileName(d), d, "Rhino"))
                // Models never saved: the plug-in copies them too, listed under "Rhino (not saved yet)".
                .Concat(plugIns.SelectMany(r => r.New).Distinct(StringComparer.OrdinalIgnoreCase).Select(n => new OpenFile(n, RhinoLink.NotSaved(root, n), "Rhino")))
                .ToList();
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
    /// The Rhino plug-in also copies the work on screen, unsaved work and models never saved included.
    /// </summary>
    private void QueueAutoSaves()
    {
        var now = DateTime.Now;
        var plugIns = RhinoRunning();
        var root = Store.Root;
        var inRhino = plugIns.SelectMany(r => r.Docs.Concat(r.New.Select(n => RhinoLink.NotSaved(root, n)))).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var opened = OpenNow.Select(f => f.Path).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in AutoSaveTargets())
        {
            // Models in a Rhino with the plug-in are copied here too: after you press Save the plug-in has nothing new,
            // but the saved file does (an unchanged file is skipped, so nothing is copied twice).
            if (_autoSaved.TryGetValue(f, out var last)) { if (!AutoSaveIntervals.IsDue(last, now, Settings.IntervalMinutes)) continue; }
            // A file just opened is copied straight away (unchanged files are skipped); one chosen by hand, one interval on.
            else if (!opened.Contains(f)) { _autoSaved[f] = now; continue; }
            _autoSaved[f] = now;
            if (!File.Exists(f)) continue;
            lock (_pending) _pending[f] = (now, 0);
        }

        if (_demo || plugIns.Count == 0 && !_rhinoOpen) return;
        // One request each interval; the plug-in copies only models changed since their last copy.
        if (_autoSaved.TryGetValue(RhinoKey, out var asked) && !AutoSaveIntervals.IsDue(asked, now, Settings.IntervalMinutes)) return;
        _autoSaved[RhinoKey] = now;
        if (plugIns.Count == 0) { QueueRhinoAutosaves(root); return; }
        var every = $"Every {(Settings.IntervalMinutes == 60 ? "hour" : $"{Settings.IntervalMinutes} minutes")}";
        try
        {
            if (Settings.AutoSaveOpen)
                RhinoLink.WriteRequest(RhinoFolder, every, [], now, skip: Settings.AutoSaveSkipped);
            else if (Settings.AutoSaveFiles.Where(inRhino.Contains).ToList() is { Count: > 0 } chosen)
                RhinoLink.WriteRequest(RhinoFolder, every, chosen, now);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Rhino without the plug-in: the open models are copied as last saved, which holds nothing new until you press Save.
    /// The work on screen is in Rhino's own AutoSave file, so each new one is kept as the next copy of its model.
    /// </summary>
    private void QueueRhinoAutosaves(string root)
    {
        if (!Settings.AutoSaveOpen) return;
        try
        {
            var fresh = CrashSampler.AutosavesSince("Rhino", DateTime.Now.AddHours(-1));
            var models = OpenNow.Where(f => f.App.Equals("Rhino", StringComparison.OrdinalIgnoreCase)).Select(f => f.Path).OfType<string>()
                .Where(m => !Settings.AutoSaveSkipped.Contains(m, StringComparer.OrdinalIgnoreCase)).ToList();
            foreach (var a in fresh)
            {
                lock (_autosaveDue)
                    if (_autosaveKept.TryGetValue(a.Path, out var kept) && a.SavedAt <= kept) continue;
                // No model found at all means one never saved: it is kept as "Untitled", like the plug-in does.
                var model = models.Count == 0 && fresh.Count == 1 ? RhinoLink.NotSaved(root, "Untitled.3dm")
                    : RhinoAutosaves.Owner(a.Path, models, fresh.Count);
                if (model is null) continue;
                lock (_autosaveDue) { _autosaveDue.Add((a.Path, model)); _autosaveKept[a.Path] = a.SavedAt; }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>Keeps each waiting AutoSave file as the next numbered copy of its model.</summary>
    private bool KeepRhinoAutosaves(SnapshotStore store)
    {
        List<(string Autosave, string Model)> due;
        lock (_autosaveDue) { due = [.. _autosaveDue]; _autosaveDue.Clear(); }
        var took = false;
        foreach (var (autosave, model) in due)
        {
            var temp = Path.Combine(store.Root, $".incoming-{Guid.NewGuid():N}.3dm");
            try
            {
                Directory.CreateDirectory(store.Root);
                File.Copy(autosave, temp);
                store.Adopt(model, temp, DateTime.Now);
                took = true;
                LastActivity = $"Kept {Path.GetFileName(model)} from Rhino's AutoSave at {DateTime.Now:HH:mm}.";
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                try { if (File.Exists(temp)) File.Delete(temp); } catch (IOException) { }
                lock (_autosaveDue) _autosaveKept.Remove(autosave); // Rhino still writing it: next interval
            }
        }
        return took;
    }

    /// <summary>Moves copies the Rhino plug-in made into the snapshot store.</summary>
    private bool AdoptRhinoCopies(SnapshotStore store, SnapshotStore crashStore)
    {
        var took = false;
        foreach (var c in RhinoLink.Waiting(RhinoFolder))
        {
            try
            {
                (c.Crash ? crashStore : store).Adopt(RhinoLink.SourceFor(c, store.Root), c.File, c.At);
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
            var store = Store;
            var crashStore = CrashStore;
            var took = !_demo && await Task.Run(() => AdoptRhinoCopies(store, crashStore) | KeepRhinoAutosaves(store));
            took |= await TakeDueAsync(_pending, store);
            took |= await TakeDueAsync(_crashPending, crashStore);
            if (DateTime.Now - _lastPrune > TimeSpan.FromHours(1) || took)
            {
                _lastPrune = DateTime.Now;
                var budget = Settings.BudgetGb * 1024L * 1024 * 1024;
                await Task.Run(() =>
                {
                    // Crash backups are few and matter most: they are thinned by age, and the budget is spent on auto-save copies first.
                    var crashBytes = crashStore.List().Sum(f => f.Size);
                    store.Prune(DateTime.Now, Math.Max(0, budget - crashBytes));
                    crashStore.Prune(DateTime.Now, budget);
                });
            }
            if (took) Changed?.Invoke();
        }
        finally { _working = false; }
    }

    /// <summary>Copies each file whose turn has come into the given store; a busy file is tried again shortly.</summary>
    private async Task<bool> TakeDueAsync(Dictionary<string, (DateTime Due, int Tries)> pending, SnapshotStore store)
    {
        List<string> due;
        lock (_pending) due = pending.Where(p => p.Value.Due <= DateTime.Now).Select(p => p.Key).ToList();
        var took = false;
        foreach (var path in due)
        {
            SnapshotOutcome outcome;
            try { outcome = await store.TakeAsync(path, DateTime.Now); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { outcome = SnapshotOutcome.Busy; }
            lock (_pending)
            {
                var tries = pending.TryGetValue(path, out var p) ? p.Tries : 0;
                if (outcome == SnapshotOutcome.Busy && tries < 40) pending[path] = (DateTime.Now.AddSeconds(15), tries + 1);
                else pending.Remove(path);
            }
            if (outcome == SnapshotOutcome.Taken)
            {
                took = true;
                LastActivity = $"Kept {Path.GetFileName(path)} at {DateTime.Now:HH:mm}.";
            }
        }
        return took;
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

    /// <summary>
    /// What the demo has open: a model in Documents, one on the studio's shared drive, a new model never saved,
    /// and a render on the desktop.
    /// </summary>
    public static IReadOnlyList<OpenFile> Open(string root) =>
    [
        new("Pavilion facade.3dm", @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm", "Rhino"),
        new("Tower massing.3dm", @"\\studio-nas\Projects\Tower\Tower massing.3dm", "Rhino"),
        new("Untitled.3dm", RhinoLink.NotSaved(root, "Untitled.3dm"), "Rhino"),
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
        Write(root, RhinoLink.NotSaved(root, "Untitled.3dm"), "new-1", 300_000, now,
            [TimeSpan.FromMinutes(3), TimeSpan.FromMinutes(13)]);
        // Crash backups, in their own folder.
        var crash = Path.Combine(root, "Crash backups");
        Write(crash, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dm", "pavilion-1", 1_200_000, now,
            [TimeSpan.FromMinutes(26), TimeSpan.FromDays(2.1)]);
    }

    private static void Write(string root, string source, string id, int size, DateTime now, TimeSpan[] ages)
    {
        var folder = Path.Combine(root, $"{Path.GetFileName(source)}-{id}");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "source.txt"), source);
        var data = new byte[size];
        var n = 0;
        foreach (var age in ages.OrderByDescending(a => a)) // oldest first, so it is _001
        {
            var file = Path.Combine(folder, $"{SnapshotStore.Stem(source)}_{++n:000}{Path.GetExtension(source)}");
            File.WriteAllBytes(file, data);
            File.SetLastWriteTime(file, now - age);
        }
    }
}
