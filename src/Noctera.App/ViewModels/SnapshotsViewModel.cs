using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Snapshots;

namespace Noctera.App.ViewModels;

/// <summary>The Auto-save page: what is copied and how often, where the copies go, and every kept version.</summary>
public sealed class SnapshotsViewModel : ObservableObject
{
    private static readonly int[] Budgets = [5, 10, 25, 50, 100, 250, 500];
    private readonly SnapshotService _service;
    private readonly bool _demo;
    private string? _message;
    private string? _error;

    public SnapshotsViewModel(SnapshotService service, bool demo)
    {
        _service = service;
        _demo = demo;
        service.Changed += Refresh;
        ChangeRootCommand = new RelayCommand(ChangeRoot, () => !_demo);
        MoreSpaceCommand = new RelayCommand(() => StepBudget(+1), () => S.BudgetGb < Budgets[^1]);
        LessSpaceCommand = new RelayCommand(() => StepBudget(-1), () => S.BudgetGb > Budgets[0]);
        OpenRootCommand = new RelayCommand(() => Open(_service.Store.Root), () => !_demo);
        AddFilesCommand = new RelayCommand(AddFiles);
        AddToRhinoCommand = new RelayCommand(AddToRhino);
        Intervals = AutoSaveIntervals.Minutes.Select(m => new IntervalItem(m, this)).ToList();
        Refresh();
    }

    private SnapshotSettings S => _service.Settings;

    public ObservableCollection<SnapshotFileItem> Files { get; } = [];
    /// <summary>Rhino crash backups, kept apart from the auto-save copies.</summary>
    public ObservableCollection<SnapshotFileItem> CrashFiles { get; } = [];
    public bool HasCrashFiles => CrashFiles.Count > 0;
    public bool HasFiles => Files.Count > 0;
    public string RootText => _demo ? @"C:\Users\you\AppData\Local\Noctera\Snapshots" : _service.Store.Root;
    public string BudgetText => $"{S.BudgetGb} GB";
    public string Summary { get; private set; } = "";
    /// <summary>"This month: 42 copies kept · 1 file brought back". Empty before the first copy of the month.</summary>
    public string MonthText { get; private set; } = "";
    public bool HasMonth => MonthText.Length > 0;
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public ICommand ChangeRootCommand { get; }
    public ICommand MoreSpaceCommand { get; }
    public ICommand LessSpaceCommand { get; }
    public ICommand OpenRootCommand { get; }

    // Auto-save: whatever is open (and any files added by hand) copied on an interval, and straight away when an app
    // looks like it may crash.
    public bool AutoSaveOpen { get => S.AutoSaveOpen; set => _service.Update(S with { AutoSaveOpen = value }); }
    public ObservableCollection<OpenFileItem> OpenFiles { get; } = [];
    public bool ShowOpenFiles => S.AutoSaveOpen && OpenFiles.Count > 0;
    public bool ShowNothingOpen => S.AutoSaveOpen && OpenFiles.Count == 0;
    public ObservableCollection<FolderItem> AutoFiles { get; } = [];
    public bool HasAutoFiles => AutoFiles.Count > 0;
    public IReadOnlyList<IntervalItem> Intervals { get; }
    public int IntervalMinutes
    {
        get => AutoSaveIntervals.Normalize(S.IntervalMinutes);
        set => _service.Update(S with { IntervalMinutes = AutoSaveIntervals.Normalize(value) });
    }
    public bool CrashGuard { get => S.CrashGuard; set => _service.Update(S with { CrashGuard = value }); }
    public string AutoSummary => S.AutoSaveOpen
        ? $"Whatever you have open is copied every {IntervalText(IntervalMinutes)} while it changes, wherever it's saved: this PC, the desktop or a shared drive."
        : AutoFiles.Count == 0
            ? "Turn on Files I have open, or add the files you're working on. Noctera copies them on a timer, like Rhino's AutoSave, and skips a copy when nothing changed."
            : $"{Format.Count(AutoFiles.Count)} {(AutoFiles.Count == 1 ? "file is" : "files are")} copied every {IntervalText(IntervalMinutes)} while {(AutoFiles.Count == 1 ? "it changes" : "they change")}.";
    public string GuardText => _service.LastGuard is { } g ? "Last backup: " + g : "Nothing unusual so far.";
    public ICommand AddFilesCommand { get; }

    // The Rhino plug-in: copies unsaved work, and keeps a copy before heavy commands.
    private IReadOnlyList<string> _rhinos = [];
    private bool _rhinoRunning;

    /// <summary>A Rhino model never saved: its copies are listed from "Rhino (not saved yet)" in the copies folder.</summary>
    private bool IsNotSaved(string? path) =>
        path is not null && path.StartsWith(Path.Combine(_service.Store.Root, "Rhino (not saved yet)"), StringComparison.OrdinalIgnoreCase);
    private bool _rhinoAdded;
    public bool HasRhino => _rhinos.Count > 0;
    public bool CanAddToRhino => HasRhino && !_rhinoAdded && (_demo || RhinoPlugIn.IsCarried);
    private bool _rhinoOlder;
    public string RhinoTitle => _rhinoAdded ? "Rhino plug-in" : _rhinoOlder ? "Update the Rhino plug-in" : "Save unsaved Rhino work too";
    public string AddToRhinoText => _rhinoOlder ? "UPDATE" : "ADD TO RHINO";
    public string RhinoText { get; private set; } = "";
    public ICommand AddToRhinoCommand { get; }

    /// <summary>"7", "7 and 8", "7, 8 and 9".</summary>
    private static string Versions(IEnumerable<string> v)
    {
        var l = v.Select(x => x.Split('.')[0]).ToList();
        return l.Count <= 2 ? string.Join(" and ", l) : string.Join(", ", l.Take(l.Count - 1)) + " and " + l[^1];
    }

    private void RefreshRhino()
    {
        _rhinos = _demo ? ["7.0", "8.0"] : RhinoPlugIn.RhinoVersions();
        var running = _service.RhinoRunning();
        _rhinoRunning = running.Count > 0;
        _rhinoAdded = _demo ? _service.DemoRhinoAdded : _rhinos.Count > 0 && _rhinos.All(RhinoPlugIn.IsInstalled);
        _rhinoOlder = !_demo && !_rhinoAdded && _rhinos.Any(RhinoPlugIn.HasOlder);
        var heavy = "It copies every open model, unsaved work and new models included, and saves a crash backup just before heavy commands like Booleans, Make2D and meshing.";
        RhinoText = !HasRhino ? ""
            : running.FirstOrDefault() is { } r ? $"Connected to Rhino {r.Rhino}. {heavy}"
            : _rhinoAdded && System.Diagnostics.Process.GetProcessesByName("Rhino").Length > 0 ? "Added. Close Rhino and open it again to finish."
            : _rhinoAdded ? $"Added to Rhino {Versions(_rhinos)}. It starts with Rhino. {heavy}"
            : _rhinoOlder ? "A newer plug-in is ready: when you first save a new model, its Untitled copies move under its name, and each new model gets its own list. Close Rhino, click Update, then open Rhino again."
            : !_demo && !RhinoPlugIn.IsCarried ? "This copy of Noctera was built without the Rhino plug-in."
            : $"A small plug-in for Rhino {Versions(_rhinos)} lets Noctera copy work you haven't saved yet, even a new model that has no name, and save a crash backup just before heavy commands like Booleans and Make2D. Uninstalling Noctera takes it out of Rhino too.";
        foreach (var n in new[] { nameof(HasRhino), nameof(CanAddToRhino), nameof(RhinoTitle), nameof(RhinoText), nameof(AddToRhinoText) }) Raise(n);
    }

    private void AddToRhino()
    {
        if (_demo) { _service.DemoRhinoAdded = true; RefreshRhino(); Message = "Demo mode: the plug-in is not really added to Rhino."; return; }
        try
        {
            var done = RhinoPlugIn.Install(_rhinos);
            Error = null;
            Message = $"Added to Rhino {Versions(done)}. Open Rhino (or close and open it again): the command line says \"Noctera Save is on\". Type NocteraCopy in Rhino to test it.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Rhino keeps the plug-in it is running locked, so an update needs Rhino closed.
            Error = System.Diagnostics.Process.GetProcessesByName("Rhino").Length > 0
                ? "Rhino is using the plug-in right now. Close Rhino, then click this again."
                : "Could not add the plug-in to Rhino: " + e.Message;
        }
        RefreshRhino();
    }

    public static string IntervalText(int minutes) => minutes == 60 ? "hour" : $"{minutes} minutes";

    public void Open()
    {
        Message = null;
        Error = null;
        if (_demo) { Refresh(); return; }
        Refresh();
    }

    private void Refresh()
    {
        AutoFiles.Clear();
        foreach (var f in S.AutoSaveFiles) AutoFiles.Add(new FolderItem(f, "REMOVE", () => _service.Update(S with { AutoSaveFiles = S.AutoSaveFiles.Where(x => x != f).ToList() })));
        foreach (var i in Intervals) i.Refresh();
        RefreshRhino();

        var files = _service.Store.List();
        var kept = files.GroupBy(f => f.Source, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        OpenFiles.Clear();
        foreach (var o in _service.OpenNow)
        {
            var skipped = o.Path is { } p && S.AutoSaveSkipped.Contains(p, StringComparer.OrdinalIgnoreCase);
            var byPlugIn = o.App == "Rhino" && (_rhinoRunning || _demo);
            var status = o.Path is null ? "Save it once and Noctera finds where it is."
                : skipped ? "Skipped. Not copied while it's open."
                : kept.TryGetValue(o.Path, out var k) && k.Versions.Count > 0 ? Watching(o.Path, k.Versions[0], byPlugIn)
                : byPlugIn ? "Copied once you change it"
                : "First copy in a moment";
            OpenFiles.Add(new OpenFileItem(o, status, skipped, IsNotSaved(o.Path), () => Skip(o, !skipped)));
        }
        Files.Clear();
        foreach (var f in files) Files.Add(new SnapshotFileItem(f, Restore, Forget, _demo, IsNotSaved(f.Source)));
        CrashFiles.Clear();
        var crashFiles = _service.CrashStore.List();
        foreach (var f in crashFiles) CrashFiles.Add(new SnapshotFileItem(f, Restore, Forget, _demo, IsNotSaved(f.Source), crash: true));
        var size = files.Sum(f => f.Size);
        var copies = files.Sum(f => f.Versions.Count);
        Summary = files.Count == 0 ? "No copies yet." : $"{copies} copies of {Format.Count(files.Count).ToLowerInvariant()} files, using {Format.Bytes(size)}.";
        MonthText = SnapshotMonth.Line(files, crashFiles, S.Restores, DateTime.Now);

        foreach (var n in new[] { nameof(HasFiles), nameof(HasCrashFiles), nameof(RootText), nameof(BudgetText), nameof(Summary), nameof(MonthText), nameof(HasMonth),
                     nameof(HasAutoFiles), nameof(AutoSaveOpen), nameof(ShowOpenFiles), nameof(ShowNothingOpen), nameof(IntervalMinutes), nameof(CrashGuard), nameof(AutoSummary), nameof(GuardText) }) Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>
    /// What auto-save is doing with an open file it has copied: waiting for a change, or about to copy one. A file left
    /// open without changes keeps its last copy, so the row says so rather than looking stuck.
    /// </summary>
    private string Watching(string path, SnapshotVersion last, bool byPlugIn)
    {
        var name = Path.GetFileName(last.Path);
        DateTime written;
        try { written = File.GetLastWriteTime(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return $"Last copy {name} at {last.TakenAt:HH:mm}"; }
        if (!_demo && written > last.TakenAt)
            return $"Saved since {name}: copied again within {IntervalText(S.IntervalMinutes)}.";
        return byPlugIn
            ? $"No changes since {name} at {last.TakenAt:HH:mm}. The next change is copied on your timer."
            : $"No changes since {name} at {last.TakenAt:HH:mm}. Copied again after you save it.";
    }

    /// <summary>Removes every copy of one file (to the Recycle Bin). The original is not touched.</summary>
    private void Forget(SnapshotFile file)
    {
        if (_demo) { Message = "Demo mode: copies are not deleted."; return; }
        try
        {
            Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(file.Folder,
                Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs, Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin);
            Message = $"Deleted the copies of {file.Name}. Your file itself is untouched.";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            Error = $"Could not delete the copies of {file.Name}: {e.Message}";
        }
        Refresh();
    }

    /// <summary>Stops copying one open file (a reference model, say), or starts again.</summary>
    private void Skip(OpenFile file, bool skip)
    {
        if (file.Path is not { } path) return;
        var rest = S.AutoSaveSkipped.Where(x => !x.Equals(path, StringComparison.OrdinalIgnoreCase));
        _service.Update(S with { AutoSaveSkipped = (skip ? rest.Append(path) : rest).ToList() });
    }

    private void AddFiles()
    {
        if (_demo) { Message = "Demo mode: files are not added."; return; }
        var dialog = new Microsoft.Win32.OpenFileDialog { Title = "Choose the files you're working on", Multiselect = true };
        if (dialog.ShowDialog() != true) return;
        var chosen = dialog.FileNames.Where(f => !IsInside(f, _service.Store.Root)).ToList();
        if (chosen.Count == 0) { Error = "Those are copies Noctera made. Choose your own files."; return; }
        Error = null;
        _service.Update(S with { AutoSaveFiles = S.AutoSaveFiles.Concat(chosen).Distinct(StringComparer.OrdinalIgnoreCase).ToList() });
        Message = $"Copying {(chosen.Count == 1 ? Path.GetFileName(chosen[0]) : $"{chosen.Count} files")} every {IntervalText(IntervalMinutes)} while {(chosen.Count == 1 ? "it changes" : "they change")}.";
    }

    private static bool IsInside(string path, string folder)
    {
        var p = Path.GetFullPath(path).TrimEnd('\\') + "\\";
        var f = Path.GetFullPath(folder).TrimEnd('\\') + "\\";
        return p.StartsWith(f, StringComparison.OrdinalIgnoreCase);
    }

    private void ChangeRoot()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog { Title = "Choose where snapshots are kept (another drive is safest)" };
        if (dialog.ShowDialog() != true) return;
        Error = null;
        _service.Update(S with { Root = Path.Combine(dialog.FolderName, "Noctera Snapshots") });
        Message = "New snapshots go to the new place. Earlier ones stay where they were.";
    }

    private void StepBudget(int step)
    {
        var i = Array.IndexOf(Budgets, S.BudgetGb);
        if (i < 0) i = 2;
        _service.Update(S with { BudgetGb = Budgets[Math.Clamp(i + step, 0, Budgets.Length - 1)] });
    }

    private void Restore(SnapshotFile file, SnapshotVersion version)
    {
        if (_demo) { Message = $"Demo mode: would put {Path.GetFileName(version.Path)} next to the original."; return; }
        try
        {
            var path = _service.Store.RestoreCopy(file, version);
            _service.Update(S with { Restores = SnapshotMonth.WithRestore(S.Restores, DateTime.Now) });
            Error = null;
            Message = $"Restored as \"{Path.GetFileName(path)}\" next to the original, which is unchanged.";
            Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\"") { UseShellExecute = true });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = "Could not restore it: " + e.Message;
        }
    }

    private static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{folder}\"") { UseShellExecute = true });
    }
}

/// <summary>One auto-save interval choice: 5, 10, 15, 30 minutes or an hour.</summary>
public sealed class IntervalItem(int minutes, SnapshotsViewModel owner) : ObservableObject
{
    public string Label { get; } = minutes == 60 ? "1 HR" : $"{minutes} MIN";
    public string Name { get; } = minutes == 60 ? "Every hour" : $"Every {minutes} minutes";
    public bool IsSelected
    {
        get => owner.IntervalMinutes == minutes;
        set { if (value) owner.IntervalMinutes = minutes; }
    }
    public void Refresh() => Raise(nameof(IsSelected));
}

/// <summary>A file open in a creative app now, with its last copy, and a way to skip it.</summary>
public sealed class OpenFileItem(OpenFile file, string status, bool skipped, bool notSaved, Action toggle)
{
    public string Name { get; } = file.Name;
    public string Where { get; } = notSaved ? $"{file.App} · new model, not saved yet"
        : file.Path is { } p ? $"{file.App} · {System.IO.Path.GetDirectoryName(p)}" : $"{file.App} · not saved where Noctera can see yet";
    public string Status { get; } = status;
    public bool IsSkipped { get; } = skipped;
    public bool CanSkip { get; } = file.Path is not null && !notSaved;
    public string Action { get; } = skipped ? "INCLUDE" : "SKIP";
    public string ActionName { get; } = SnapshotFileItem.ButtonName($"{(skipped ? "Include" : "Skip")} {file.Name}");
    public ICommand Command { get; } = new RelayCommand(toggle);
}

public sealed class FolderItem(string path, string action, Action run)
{
    public string Path { get; } = path;
    public string Action { get; } = action;
    public string ActionName => SnapshotFileItem.ButtonName($"{Action.ToLowerInvariant()} {Path}");
    public ICommand Command { get; } = new RelayCommand(run);
}

public sealed class SnapshotFileItem : ObservableObject
{
    private bool _expanded;

    private bool _confirmDelete;
    private readonly string _kind;

    public SnapshotFileItem(SnapshotFile file, Action<SnapshotFile, SnapshotVersion> restore, Action<SnapshotFile> forget, bool demo, bool notSaved = false, bool crash = false)
    {
        _kind = crash ? "crash backups" : "copies";
        // Two clicks: the first asks, the second deletes.
        DeleteCommand = new RelayCommand(() => { if (_confirmDelete) forget(file); else { _confirmDelete = true; Raise(nameof(DeleteText)); } });
        Name = file.Name;
        Folder = notSaved ? "New Rhino model, not saved yet" : System.IO.Path.GetDirectoryName(file.Source) ?? "";
        var latest = file.Versions[0].TakenAt;
        Latest = latest.Date == DateTime.Today ? $"Last kept {latest:HH:mm} today"
            : latest.Date == DateTime.Today.AddDays(-1) ? $"Last kept {latest:HH:mm} yesterday"
            : $"Last kept {latest:d MMM}";
        CountText = crash ? $"{file.Versions.Count} {(file.Versions.Count == 1 ? "backup" : "backups")} · {Format.Bytes(file.Size)}"
            : $"{file.Versions.Count} {(file.Versions.Count == 1 ? "copy" : "copies")} · {Format.Bytes(file.Size)}";
        Versions = file.Versions.Select(v => new VersionItem(System.IO.Path.GetFileName(v.Path),
            v.TakenAt.Date == DateTime.Today ? $"Today {v.TakenAt:HH:mm}" : v.TakenAt.Date == DateTime.Today.AddDays(-1) ? $"Yesterday {v.TakenAt:HH:mm}" : v.TakenAt.ToString("ddd d MMM · HH:mm"),
            Format.Bytes(v.Size), () => restore(file, v), ButtonName($"Restore {System.IO.Path.GetFileName(v.Path)}"))).ToList();
        ToggleCommand = new RelayCommand(() => IsExpanded = !IsExpanded);
        OpenFolderCommand = new RelayCommand(() =>
        {
            if (!demo) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{file.Folder}\"") { UseShellExecute = true });
        });
    }

    public string Name { get; }
    public string Folder { get; }
    public string Latest { get; }
    public string CountText { get; }
    public IReadOnlyList<VersionItem> Versions { get; }
    public bool IsExpanded { get => _expanded; set { Set(ref _expanded, value); Raise(nameof(ToggleText)); } }
    public string ToggleText => IsExpanded ? "HIDE" : "SHOW";
    public string ToggleName => ButtonName($"Show {_kind} of {Name}");
    public ICommand DeleteCommand { get; }
    public string DeleteText => _confirmDelete ? "CLICK AGAIN TO DELETE" : "DELETE";
    public string DeleteName => ButtonName($"Delete {_kind} of {Name}");

    /// <summary>A button's name drops a single "_" as a keyboard-shortcut mark ("facade_002" would read "facade002"): doubled, it stays.</summary>
    public static string ButtonName(string name) => name.Replace("_", "__");
    public ICommand ToggleCommand { get; }
    public ICommand OpenFolderCommand { get; }
}

public sealed record VersionItem(string Copy, string When, string Size, Action Restore, string RestoreName)
{
    public ICommand RestoreCommand { get; } = new RelayCommand(Restore);
}
