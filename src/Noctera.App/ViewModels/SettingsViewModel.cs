using Noctera.Core.Localization;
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
    public string VersionTooltip => $"Version {AppInfo.Version.ToString(3)}";
    public string InstallText => _demo ? "Demo mode." : Install.IsInstalled
        ? Elevation.IsElevated
            ? "Installed, with administrator rights, so Noctera never has to ask. Uninstall from Settings › Apps like any other app."
            : "Installed. Uninstall from Settings › Apps like any other app."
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
    public bool WeeklyRecap { get => _s.WeeklyRecap; set => Save(_s with { WeeklyRecap = value }); }
    public bool SessionCards { get => _s.SessionCards; set => Save(_s with { SessionCards = value }); }
    public bool GameWatch { get => _s.GameWatch; set => Save(_s with { GameWatch = value }); }
    public bool GradeWatch { get => _s.GradeWatch; set => Save(_s with { GradeWatch = value }); }
    public bool CompareFps { get => _s.CompareFps; set => Save(_s with { CompareFps = value }); }
    public bool ShareUsage { get => _s.ShareUsage; set => Save(_s with { ShareUsage = value }); }
    /// <summary>Shows an example of the card after a game. Set by the app, which owns the cards.</summary>
    public Action? PreviewCard { get; set; }
    public ICommand PreviewCardCommand => _preview ??= new RelayCommand(() => PreviewCard?.Invoke());
    private ICommand? _preview;
    public bool CheckForUpdates { get => _s.CheckForUpdates; set => Save(_s with { CheckForUpdates = value }); }
    /// <summary>The language Noctera is shown in. Changes straight away.</summary>
    public bool IsSpanish
    {
        get => _s.Language == Translator.Spanish;
        set
        {
            Save(_s with { Language = value ? Translator.Spanish : Translator.English });
            Translator.SetLanguage(_s.Language);
            Raise(nameof(IsEnglish));
        }
    }
    public bool IsEnglish { get => !IsSpanish; set => IsSpanish = !value; }
    public ICommand UseEnglishCommand => new RelayCommand(() => IsSpanish = false);
    public ICommand UseSpanishCommand => new RelayCommand(() => IsSpanish = true);

    /// <summary>A few plain lines on what this version changed.</summary>
    public string WhatsNew => AppInfo.WhatsNew;
    public bool HasWhatsNew => WhatsNew.Length > 0;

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
    public string UpdateTitle => Update is not null ? "A new version of Noctera is ready" : "";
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
        Raise(nameof(WeeklyRecap));
        foreach (var n in new[] { nameof(SessionCards), nameof(GameWatch), nameof(GradeWatch), nameof(CompareFps), nameof(ShareUsage) }) Raise(n);
        Raise(nameof(CheckForUpdates));
        Raise(nameof(IsSpanish));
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
            UpdateStatus = "Couldn't check right now. Noctera will try again later.";
        }
        finally
        {
            _busy = false;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    /// <summary>
    /// As Noctera starts (always: every copy stays on the newest version), when the PC is quiet, downloads and installs a new version
    /// without asking, and Noctera reopens on its own. True when that has begun (Noctera is closing).
    /// </summary>
    public async Task<bool> UpdateOnStartAsync(Func<bool> quiet, bool reopenInTray)
    {
        if (_demo || !Install.IsInstalled) return false;
        await CheckAsync(manual: true);
        if (Update is not { } u || !quiet()) return false;
        var version = u.Version.ToString(3);
        if (_s.AutoUpdateTried == version) return false; // tried once already: the sidebar offer is the way now
        _busy = true;
        try
        {
            UpdateStatus = "Updating Noctera…";
            var file = await Updater.DownloadAsync(u, null);
            if (!quiet()) { UpdateStatus = $"{UpdateTitle}."; return false; }
            Save(_s with { AutoUpdateTried = version });
            Updater.RunInstaller(file, silent: true, unseen: true, reopenInTray: reopenInTray);
            Application.Current.Shutdown();
            return true;
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or TaskCanceledException or System.IO.IOException
                                      or System.IO.InvalidDataException or System.ComponentModel.Win32Exception)
        {
            UpdateStatus = $"{UpdateTitle}.";
            return false;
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
            var progress = new Progress<double>(p => UpdateStatus = $"Downloading the new version… {p:P0}");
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
