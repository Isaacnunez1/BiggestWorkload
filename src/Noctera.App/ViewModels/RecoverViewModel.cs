using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using Noctera.Core.Recovery;

namespace Noctera.App.ViewModels;

/// <summary>Recover: the automatic saves apps left behind, to open after a crash. Nothing is moved or deleted.</summary>
public sealed class RecoverViewModel : ObservableObject
{
    private readonly RecoveryPlaces _places;
    private readonly string _keepFolder;
    private string _summary = "";

    public RecoverViewModel(bool demo, string demoFolder)
    {
        if (demo)
        {
            _places = new RecoveryPlaces(demoFolder, demoFolder, Path.Combine(demoFolder, "Temp"), demoFolder);
            _keepFolder = Path.Combine(demoFolder, "Recovered");
            DemoAutosaves(demoFolder);
        }
        else
        {
            _places = new RecoveryPlaces(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), Path.GetTempPath(),
                Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
            _keepFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Noctera", "Recovered");
        }
        RefreshCommand = new RelayCommand(_ => _ = LoadAsync());
    }

    public ObservableCollection<AutosaveItem> Items { get; } = [];
    public bool HasItems => Items.Count > 0;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public ICommand RefreshCommand { get; }

    public async Task LoadAsync()
    {
        var found = await Task.Run(() => Autosaves.Find(_places, DateTime.Now));
        Items.Clear();
        foreach (var a in found) Items.Add(new AutosaveItem(a, _keepFolder));
        Summary = found.Count == 0
            ? "No automatic saves from the last two weeks. When an app crashes, its last automatic save shows up here."
            : $"{Format.Count(found.Count)} automatic saves from the last two weeks, newest first. Open one to carry on, or keep a copy before the app replaces it with its next automatic save.";
        Raise(nameof(HasItems));
    }

    private static void DemoAutosaves(string folder)
    {
        void Make(string path, TimeSpan ago)
        {
            var full = Path.Combine(folder, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (!File.Exists(full)) File.WriteAllText(full, "sample");
            File.SetLastWriteTime(full, DateTime.Now - ago);
        }
        Make(Path.Combine("McNeel", "Rhinoceros", "8.0", "AutoSave", "Pavilion facade.3dm"), TimeSpan.FromMinutes(12));
        Make(Path.Combine("ZBrushData2025", "QuickSave", "QuickSave3.ZPR"), TimeSpan.FromHours(3));
    }
}

public sealed class AutosaveItem : ObservableObject
{
    private readonly Autosave _a;
    private readonly string _keepFolder;
    private string? _message;

    public AutosaveItem(Autosave a, string keepFolder)
    {
        _a = a;
        _keepFolder = keepFolder;
        OpenCommand = new RelayCommand(_ => Run(() => Process.Start(new ProcessStartInfo(_a.Path) { UseShellExecute = true })));
        ShowCommand = new RelayCommand(_ => Run(() => Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{_a.Path}\"") { UseShellExecute = true })));
        KeepCommand = new RelayCommand(_ => Run(Keep));
    }

    public string App => _a.App;
    public string Name => _a.Name;
    public string When => $"{Format.Ago(new DateTimeOffset(_a.SavedAt))} · {Format.Bytes(_a.Bytes)}";
    public string Folder => Path.GetDirectoryName(_a.Path) ?? "";
    public string KeepName => $"Keep a copy of {Name}";
    public string OpenName => $"Open {Name}";
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public ICommand OpenCommand { get; }
    public ICommand ShowCommand { get; }
    public ICommand KeepCommand { get; }

    private void Keep()
    {
        var folder = Path.Combine(_keepFolder, _a.App);
        Directory.CreateDirectory(folder);
        var stamp = _a.SavedAt.ToString("yyyy-MM-dd HH.mm");
        var target = Path.Combine(folder, $"{Path.GetFileNameWithoutExtension(_a.Name)} ({stamp}){Path.GetExtension(_a.Name)}");
        File.Copy(_a.Path, target, overwrite: true);
        Message = $"Copied to {target}";
    }

    private void Run(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            Message = e.Message;
        }
    }
}
