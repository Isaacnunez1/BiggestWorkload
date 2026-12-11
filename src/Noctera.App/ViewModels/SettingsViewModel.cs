using System.Diagnostics;
using System.Windows;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Settings;
using Noctera.Core.Updates;

namespace Noctera.App.ViewModels;

/// <summary>The Settings page, and the update offer shown in the sidebar.</summary>
public sealed class SettingsViewModel : ObservableObject
{
    private readonly AppSettingsStore _store;
    private readonly bool _demo;
    private AppSettings _s;
    private AvailableUpdate? _update;
    private string _updateStatus = "";
    private bool _busy;
    private string? _error;

    public SettingsViewModel(AppSettingsStore store, bool demo)
    {
        _store = store;
        _demo = demo;
        _s = store.Load();
        CheckNowCommand = new AsyncCommand(() => CheckAsync(manual: true), () => !_busy && !_demo);
        InstallCommand = new AsyncCommand(InstallAsync, () => !_busy && _update is not null);
        OpenDataFolderCommand = new RelayCommand(() =>
            Process.Start(new ProcessStartInfo("explorer.exe", $"\"{System.IO.Path.GetDirectoryName(AppSettingsStore.DefaultFile)}\"") { UseShellExecute = true }));
        UpdateStatus = _demo ? "Not checked in demo mode." : _s.LastUpdateCheck is { } t ? $"Last checked {Format.Ago(t)}." : "Not checked yet.";
    }

    public AppSettings Current => _s;
    public bool IsDemo => _demo;
    public bool CanChangeStartup => !_demo;
    public string VersionText => AppInfo.VersionText;
    public string InstallText => _demo ? "Demo mode." : Install.IsInstalled
        ? "Installed for this Windows user. Uninstall from Settings › Apps like any other app."
        : "Running without installing. Install it to get a Start menu entry and updates in one click.";

    public bool StartWithWindows
    {
        get => !_demo && Install.StartsWithWindows;
        set
        {
            if (_demo) return;
            try { Install.StartsWithWindows = value; Error = null; }
            catch (Exception e) when (e is UnauthorizedAccessException or System.Security.SecurityException) { Error = "Windows would not allow it: " + e.Message; }
            Raise();
        }
    }

    public bool CloseToTray { get => _s.CloseToTray; set => Save(_s with { CloseToTray = value }); }
    public bool CheckForUpdates { get => _s.CheckForUpdates; set => Save(_s with { CheckForUpdates = value }); }

    public AvailableUpdate? Update
    {
        get => _update;
        private set
        {
            Set(ref _update, value);
            Raise(nameof(HasUpdate));
            Raise(nameof(UpdateTitle));
            Raise(nameof(UpdateNotes));
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public bool HasUpdate => Update is not null;
    public string UpdateTitle => Update is { } u ? $"Noctera {u.Version.ToString(3)} is ready" : "";
    public string UpdateNotes => Update?.Notes.Trim() ?? "";
    public string UpdateStatus { get => _updateStatus; private set => Set(ref _updateStatus, value); }
    public string? Error { get => _error; private set { Set(ref _error, value); Raise(nameof(HasError)); } }
    public bool HasError => Error is not null;

    public ICommand CheckNowCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand OpenDataFolderCommand { get; }

    public void Save(AppSettings s)
    {
        _s = s;
        try { _store.Save(s); } catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Error = "Could not save settings: " + e.Message; }
        Raise(nameof(CloseToTray));
        Raise(nameof(CheckForUpdates));
    }

    /// <summary>Checks at most about once a day on its own; "Check now" always checks.</summary>
    public async Task CheckAsync(bool manual = false)
    {
        if (_demo || _busy) return;
        if (!manual && (!_s.CheckForUpdates || _s.LastUpdateCheck is { } last && DateTimeOffset.Now - last < TimeSpan.FromHours(20))) return;
        _busy = true;
        Error = null;
        UpdateStatus = "Checking…";
        try
        {
            Update = await Updater.CheckAsync();
            Save(_s with { LastUpdateCheck = DateTimeOffset.Now });
            UpdateStatus = Update is null ? $"Up to date. Checked {Format.Ago(DateTimeOffset.Now)}." : $"{UpdateTitle}.";
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.Text.Json.JsonException)
        {
            UpdateStatus = "Could not reach GitHub to check. It will try again later.";
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private async Task InstallAsync()
    {
        if (Update is not { } u) return;
        _busy = true;
        Error = null;
        try
        {
            var progress = new Progress<double>(p => UpdateStatus = $"Downloading {u.Version.ToString(3)}… {p:P0}");
            var file = await Updater.DownloadAsync(u, progress);
            UpdateStatus = "Installing. Noctera will close and open again in a moment.";
            Updater.RunInstaller(file, silent: Install.IsInstalled);
            Application.Current.Shutdown(); // ends any work mode first, then lets the installer replace the files
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.IO.IOException
                                      or System.IO.InvalidDataException or System.ComponentModel.Win32Exception)
        {
            Error = "The update did not install: " + e.Message;
            UpdateStatus = $"{UpdateTitle}.";
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }
}
