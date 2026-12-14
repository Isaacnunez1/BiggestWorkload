using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Drivers;
using Noctera.Core.Hardware;

namespace Noctera.App.ViewModels;

/// <summary>
/// Drivers: what Windows Update has for this PC, installed from here with one administrator prompt,
/// and the graphics driver's age, whose newest versions come from the card's maker.
/// </summary>
public sealed class DriversViewModel : ObservableObject
{
    private readonly IDriverUpdates _drivers;
    private readonly INvidiaDrivers _nvidia;
    private readonly SettingsViewModel _settings;
    private readonly Func<HardwareProfile?> _profile;
    private NvidiaCheck? _check;
    private bool _nvidiaBusy, _nvidiaChecked;
    private string _nvidiaStatus = "";
    private string? _nvidiaResult;
    private string? _installedNow;   // after an install, before the hardware scan catches up
    private bool _busy, _searched;
    private string _status = "";
    private string? _result;

    public DriversViewModel(IDriverUpdates drivers, INvidiaDrivers nvidia, SettingsViewModel settings, Func<HardwareProfile?> profile)
    {
        _drivers = drivers;
        _nvidia = nvidia;
        _settings = settings;
        _profile = profile;
        NvidiaUpdateCommand = new AsyncCommand(UpdateNvidiaAsync, () => CanUpdateNvidia);
        NvidiaCheckCommand = new AsyncCommand(() => CheckNvidiaAsync(), () => !_nvidiaBusy);
        SearchCommand = new AsyncCommand(SearchAsync, () => !_busy);
        InstallCommand = new AsyncCommand(InstallAsync, () => !_busy && Updates.Any(u => u.IsChosen));
        VendorCommand = new RelayCommand(_ => { if (VendorUrl is { } url) Launcher.Open(url); });
    }

    public ObservableCollection<DriverItem> Updates { get; } = [];
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string? Result { get => _result; private set { Set(ref _result, value); Raise(nameof(HasResult)); } }
    public bool HasResult => Result is not null;
    public bool HasUpdates => Updates.Count > 0;
    public ICommand SearchCommand { get; }
    public ICommand InstallCommand { get; }
    public ICommand VendorCommand { get; }
    public string SearchText => _searched ? "CHECK AGAIN" : "CHECK NOW";

    private GpuInfo? Gpu => _profile()?.Gpus.Where(g => g.IsDiscrete).FirstOrDefault() ?? _profile()?.PrimaryGpu;
    public string GpuTitle => Gpu is { } g ? Format.GpuName(g.Name) : "Graphics card";
    public string GpuDetail
    {
        get
        {
            if (Gpu is not { } g) return "Reading this PC…";
            var age = g.DriverAgeDays(DateTime.Today);
            var version = string.IsNullOrEmpty(g.DriverVersion) ? "" : $"Driver {g.DriverVersion}";
            var when = age switch { null => "", < 45 => "recent", < 180 => $"{age / 30} months old", _ => $"{age} days old" };
            // Windows' details were read when Noctera started; after an install here, show what's in now.
            if (_installedNow is { } fresh && g.Vendor == GpuVendor.Nvidia && fresh != Noctera.Core.Doctor.NvidiaDriver.Release(g.DriverVersion))
                (version, when) = ($"NVIDIA driver {fresh}", "installed just now");
            if (g.Vendor == GpuVendor.Nvidia && InstalledStudio is { } studio && Installed is { } nv)
                version = $"{(studio ? "Studio" : "Game Ready")} driver {nv}";
            var line = string.Join(" · ", new[] { version, when }.Where(s => s.Length > 0));
            var advice = g.Vendor switch
            {
                GpuVendor.Nvidia => "Windows Update offers graphics drivers late, if at all, so Noctera asks NVIDIA directly.",
                GpuVendor.Amd => "Windows Update offers graphics drivers late, if at all. The newest come from AMD Software: Adrenalin Edition, or AMD's site.",
                GpuVendor.Intel => "Windows Update offers graphics drivers late, if at all. The newest come from Intel's Driver & Support Assistant.",
                _ => "The newest graphics drivers come from the card's maker.",
            };
            return line.Length > 0 ? $"{line}. {advice}" : advice;
        }
    }
    private string? VendorUrl => Gpu?.Vendor switch
    {
        GpuVendor.Nvidia => "https://www.nvidia.com/en-us/geforce/drivers/",
        GpuVendor.Amd => "https://www.amd.com/en/support/download/drivers.html",
        GpuVendor.Intel => "https://www.intel.com/content/www/us/en/support/detect.html",
        _ => null,
    };
    public string VendorText => Gpu?.Vendor switch
    {
        GpuVendor.Nvidia => "NVIDIA DRIVERS",
        GpuVendor.Amd => "AMD DRIVERS",
        GpuVendor.Intel => "INTEL DRIVERS",
        _ => "",
    };
    public bool HasVendor => VendorUrl is not null && !IsNvidia;

    // NVIDIA: the newest Game Ready (or Studio) driver from NVIDIA itself, installed with one click.
    public bool IsNvidia => Gpu?.Vendor == GpuVendor.Nvidia;
    private string? Installed => _installedNow ?? Noctera.Core.Doctor.NvidiaDriver.Release(Gpu?.DriverVersion);
    public string NvidiaStatus { get => _nvidiaStatus; private set => Set(ref _nvidiaStatus, value); }
    public string? NvidiaResult { get => _nvidiaResult; private set { Set(ref _nvidiaResult, value); Raise(nameof(HasNvidiaResult)); } }
    public bool HasNvidiaResult => NvidiaResult is not null;
    public bool CanUpdateNvidia => !_nvidiaBusy && Step != NvidiaStep.UpToDate;
    public string NvidiaUpdateText => _check?.Latest is { } l
        ? Step == NvidiaStep.Switch ? $"SWITCH TO {(l.Studio ? "STUDIO" : "GAME READY")} {l.Version}" : $"UPDATE TO {l.Version}"
        : "UPDATE";
    /// <summary>Which kind is installed, when Noctera installed this very version; null when it can't know.</summary>
    private bool? InstalledStudio => _settings.Current.NvidiaInstalledVersion is { } v && v == Installed ? _settings.Current.NvidiaInstalledStudio : null;
    private NvidiaStep Step => _check?.Latest is { } l ? NvidiaCatalog.StepFor(l.Version, l.Studio, Installed, InstalledStudio) : NvidiaStep.UpToDate;
    /// <summary>The Studio switch waits while a driver installs, so the kind can't change under it.</summary>
    public bool CanChangeKind => !_installing;
    private bool _installing;

    /// <summary>For the Lobby and the Atelier: whether this world's graphics driver is the newest. Null until NVIDIA has answered.</summary>
    public (bool? Good, string Text) Readiness
    {
        get
        {
            if (!IsNvidia) return (null, Gpu is null ? "Not scanned yet" : "Kept current by Windows Update");
            var kind = NvidiaStudio ? "Studio" : "Game Ready";
            return (_check, Step) switch
            {
                (null, _) => (null, "Asking NVIDIA…"),
                ({ Problem: not null }, _) => (null, "NVIDIA had no answer"),
                ({ Latest: { } l }, NvidiaStep.Update) => (false, $"{kind} {l.Version} is out"),
                ({ Latest: { } l }, NvidiaStep.Switch) => (false, $"Switch to {kind} {l.Version}"),
                _ => (true, $"{kind} {Installed}, the newest"),
            };
        }
    }

    /// <summary>Asks NVIDIA once, without the Windows Update search the Drivers page also runs.</summary>
    public void EnsureChecked()
    {
        if (!_nvidiaChecked && !_nvidiaBusy && IsNvidia) _ = CheckNvidiaAsync();
    }
    public ICommand NvidiaUpdateCommand { get; }
    public ICommand NvidiaCheckCommand { get; }

    /// <summary>Studio drivers: the same driver tested for creative apps, released a little after each Game Ready.</summary>
    public bool NvidiaStudio
    {
        get => _settings.Current.NvidiaStudio;
        set
        {
            if (value == NvidiaStudio || _installing) return;
            _settings.Save(_settings.Current with { NvidiaStudio = value });
            KindChanged();
        }
    }

    /// <summary>Called when the side changes: Creative uses Studio drivers, Gaming uses Game Ready. Never installs by itself.</summary>
    public void FollowSide(bool creative)
    {
        if (_installing || creative == NvidiaStudio) return;
        _settings.Save(_settings.Current with { NvidiaStudio = creative });
        KindChanged();
    }

    private void KindChanged()
    {
        _check = null; // the last answer was for the other kind
        foreach (var n in new[] { nameof(NvidiaStudio), nameof(StudioText), nameof(CanUpdateNvidia), nameof(NvidiaUpdateText) }) Raise(n);
        CommandManager.InvalidateRequerySuggested();
        if (IsNvidia) _ = CheckNvidiaAsync();
    }

    public string StudioText => NvidiaStudio
        ? "Studio drivers: tested for Blender, Adobe, Rhino and other creative apps, released a little after Game Ready. Games run the same. The Studio uses these."
        : "Game Ready drivers: out first, with fixes for new games. The Arena uses these. Turn on Studio if creative apps matter more to you.";

    private void NvidiaBusy(bool busy)
    {
        _nvidiaBusy = busy;
        Raise(nameof(CanUpdateNvidia));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Asks NVIDIA what's newest of the chosen kind. Returns the release when it's a newer driver (not a switch), for the note by the clock.</summary>
    public async Task<NvidiaRelease?> CheckNvidiaAsync()
    {
        if (!IsNvidia || Gpu is not { } g) return null;
        if (_nvidiaBusy) { _recheck = !_installing; return null; } // the kind changed mid-check: ask again when it ends
        NvidiaBusy(true);
        try
        {
            bool studio;
            do
            {
                _recheck = false;
                studio = NvidiaStudio;
                NvidiaStatus = $"Asking NVIDIA for the newest {(studio ? "Studio" : "Game Ready")} driver for this card…";
                _check = await _nvidia.CheckAsync(g.Name, Installed, studio, _profile()?.System.IsLaptop == true);
            } while (_recheck || studio != NvidiaStudio);
            var kind = studio ? "Studio" : "Game Ready";
            var other = studio ? "Game Ready" : "Studio";
            NvidiaStatus = (_check, Step) switch
            {
                ({ Problem: { } p }, _) => p,
                ({ Latest: { } l }, NvidiaStep.Update) => $"New: {l.Name} {l.Version}" + (l.Released is { } r ? $", released {r}" : "") + (l.Size is { } z ? $" ({z})" : "")
                    + $". You have {Installed ?? "an older driver"}. One click downloads it from NVIDIA, checks NVIDIA's signature and installs it quietly, after a restore point.",
                ({ Latest: { } l }, NvidiaStep.Switch) when NvidiaCatalog.IsNewer(l.Version, Installed) =>
                    $"Your driver {Installed} is {other}. One click switches to {l.Name} {l.Version}" + (l.Size is { } z ? $" ({z})" : "")
                    + ", downloaded from NVIDIA and checked for NVIDIA's signature, after a restore point.",
                ({ Latest: { } l }, NvidiaStep.Switch) =>
                    $"NVIDIA's newest {kind} driver is {l.Version}, a little older than your {Installed}: {kind} drivers come out after Game Ready. "
                    + $"One click switches to it with a clean install, after a restore point. NVIDIA Control Panel settings go back to their defaults.",
                ({ Latest: { } l }, _) when l.Version == Installed => $"Up to date: {Installed} is NVIDIA's newest {kind} driver for this card.",
                ({ Latest: { } l }, _) => $"Up to date: {Installed} is newer than NVIDIA's listed {kind} driver ({l.Version}), so it stays.",
                _ => "NVIDIA had no answer for this card.",
            };
            return Step == NvidiaStep.Update ? _check.Latest : null;
        }
        finally
        {
            _nvidiaChecked = true;
            Raise(nameof(NvidiaUpdateText));
            NvidiaBusy(false);
        }
    }
    private bool _recheck;

    /// <summary>
    /// The Update button on a Fixes item: asks NVIDIA (if it hasn't yet, or for the other kind) and installs the newest
    /// driver straight away, here on the Drivers page where its progress shows. Studio's own item asks for Studio.
    /// </summary>
    public async Task UpdateNowAsync(bool? studio = null)
    {
        if (!IsNvidia || _installing) return;
        while (_nvidiaBusy) await Task.Delay(250);
        if (studio is { } s && s != NvidiaStudio)
        {
            _settings.Save(_settings.Current with { NvidiaStudio = s });
            _check = null;
            foreach (var n in new[] { nameof(NvidiaStudio), nameof(StudioText) }) Raise(n);
        }
        if (_check?.Latest is null || _check.Latest.Studio != NvidiaStudio) await CheckNvidiaAsync();
        if (Step != NvidiaStep.UpToDate) await UpdateNvidiaAsync();
    }

    private async Task UpdateNvidiaAsync()
    {
        if (_check?.Latest is not { } release || release.Studio != NvidiaStudio) return;
        var switching = Step == NvidiaStep.Switch;
        _installing = true;
        Raise(nameof(CanChangeKind));
        NvidiaBusy(true);
        NvidiaResult = null;
        try
        {
            var progress = new Progress<double>(f => NvidiaStatus = f < 1
                ? $"{(switching ? "Switching" : "Updating")}: downloading {release.Title} from NVIDIA… {f:P0}"
                : "Installing… Windows asks for permission once. The screen may go black a few times; close games first.");
            var stage = new Progress<string>(s => NvidiaStatus = s);
            var r = await _nvidia.InstallAsync(release, progress, stage);
            NvidiaResult = r.Message;
            if (r.NowInstalled is { } now)
            {
                _installedNow = now;
                if (now == release.Version) _settings.Save(_settings.Current with { NvidiaInstalledVersion = now, NvidiaInstalledStudio = release.Studio });
            }
        }
        finally
        {
            _installing = false;
            Raise(nameof(CanChangeKind));
            NvidiaBusy(false);
        }
        Raise(nameof(GpuDetail));
        await CheckNvidiaAsync();
    }

    /// <summary>Checks once the first time the page opens; Windows Update can take a minute to answer.</summary>
    public void Open()
    {
        foreach (var n in new[] { nameof(GpuTitle), nameof(GpuDetail), nameof(VendorText), nameof(HasVendor), nameof(IsNvidia), nameof(NvidiaStudio), nameof(StudioText) }) Raise(n);
        if (!_nvidiaChecked && IsNvidia) _ = CheckNvidiaAsync();
        if (!_searched && !_busy) _ = SearchAsync();
    }

    private void Busy(bool busy)
    {
        _busy = busy;
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task SearchAsync()
    {
        Busy(true);
        Status = "Asking Windows Update what it has for this PC… This can take a minute.";
        try
        {
            var found = await _drivers.SearchAsync();
            Updates.Clear();
            foreach (var u in found) Updates.Add(new DriverItem(u, () => CommandManager.InvalidateRequerySuggested()));
            Status = found.Count == 0
                ? "Up to date: Windows Update has no newer drivers for this PC."
                : $"{(found.Count == 1 ? "One driver" : $"{found.Count} drivers")} from Windows Update. Each is signed by Microsoft and made for a device in this PC. Choose which to install.";
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or InvalidOperationException or Microsoft.CSharp.RuntimeBinder.RuntimeBinderException)
        {
            Status = "Windows Update didn't answer: " + e.Message + " Check the internet connection, or Settings › Windows Update.";
        }
        finally
        {
            _searched = true;
            Raise(nameof(SearchText)); Raise(nameof(HasUpdates));
            Busy(false);
        }
    }

    private async Task InstallAsync()
    {
        var chosen = Updates.Where(u => u.IsChosen).ToList();
        Busy(true);
        Result = null;
        Status = $"Installing {(chosen.Count == 1 ? "1 driver" : $"{chosen.Count} drivers")}… Windows asks for permission, then downloads and installs. Graphics drivers take a few minutes; the screen may flicker.";
        try
        {
            var r = await _drivers.InstallAsync(chosen.Select(u => u.Id).ToList());
            Result = r.Summary;
        }
        finally
        {
            Busy(false);
        }
        await SearchAsync();
    }
}

public sealed class DriverItem(DriverUpdate update, Action changed) : ObservableObject
{
    private bool _chosen = true;
    public string Id => update.Id;
    public string Kind => update.Kind.ToUpperInvariant();
    public string Title => string.IsNullOrWhiteSpace(update.Model) ? update.Title : update.Model;
    public string Detail => string.Join(" · ", new[]
    {
        update.Manufacturer,
        update.Date is { } d ? $"dated {d:d MMM yyyy}" : "",
        update.Bytes > 0 ? Format.Bytes(update.Bytes) : "",
    }.Where(s => s.Length > 0));
    public bool IsChosen { get => _chosen; set { Set(ref _chosen, value); changed(); } }
    public string ChooseName => $"Install {Title}";
}
