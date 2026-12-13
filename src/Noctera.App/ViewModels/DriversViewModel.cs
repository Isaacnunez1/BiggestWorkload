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
        NvidiaUpdateCommand = new AsyncCommand(UpdateNvidiaAsync, () => !_nvidiaBusy && _check is { UpdateAvailable: true });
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
    public bool CanUpdateNvidia => !_nvidiaBusy && _check is { UpdateAvailable: true };
    public string NvidiaUpdateText => _check?.Latest is { } l ? $"UPDATE TO {l.Version}" : "UPDATE";
    public ICommand NvidiaUpdateCommand { get; }
    public ICommand NvidiaCheckCommand { get; }

    /// <summary>Studio drivers: the same driver tested for creative apps, released a little after each Game Ready.</summary>
    public bool NvidiaStudio
    {
        get => _settings.Current.NvidiaStudio;
        set
        {
            _settings.Save(_settings.Current with { NvidiaStudio = value });
            Raise(nameof(NvidiaStudio));
            Raise(nameof(StudioText));
            _ = CheckNvidiaAsync();
        }
    }
    public string StudioText => NvidiaStudio
        ? "Studio drivers: tested for Blender, Adobe and other creative apps, released a little after Game Ready. Games run the same."
        : "Game Ready drivers: out first, with fixes for new games. Turn on Studio if creative apps matter more to you.";

    private void NvidiaBusy(bool busy)
    {
        _nvidiaBusy = busy;
        Raise(nameof(CanUpdateNvidia));
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>Asks NVIDIA what's newest for this card. Returns the release when it's newer than the installed one.</summary>
    public async Task<NvidiaRelease?> CheckNvidiaAsync()
    {
        if (!IsNvidia || Gpu is not { } g || _nvidiaBusy) return null;
        NvidiaBusy(true);
        NvidiaStatus = "Asking NVIDIA for the newest driver for this card…";
        try
        {
            _check = await _nvidia.CheckAsync(g.Name, Installed, NvidiaStudio);
            var kind = NvidiaStudio ? "Studio" : "Game Ready";
            NvidiaStatus = _check switch
            {
                { Problem: { } p } => p,
                { UpdateAvailable: true, Latest: { } l } => $"New: {l.Name} {l.Version}" + (l.Released is { } r ? $", released {r}" : "") + (l.Size is { } z ? $" ({z})" : "")
                    + $". You have {Installed ?? "an older driver"}. One click downloads it from NVIDIA, checks NVIDIA's signature and installs it quietly, after a restore point.",
                { Latest: { } l } => $"Up to date: {Installed} is NVIDIA's newest {kind} driver for this card ({l.Version}).",
                _ => "NVIDIA had no answer for this card.",
            };
            return _check.UpdateAvailable ? _check.Latest : null;
        }
        finally
        {
            _nvidiaChecked = true;
            Raise(nameof(NvidiaUpdateText));
            NvidiaBusy(false);
        }
    }

    private async Task UpdateNvidiaAsync()
    {
        if (_check?.Latest is not { } release) return;
        NvidiaBusy(true);
        NvidiaResult = null;
        try
        {
            var progress = new Progress<double>(f => NvidiaStatus = f < 1
                ? $"Downloading {release.Title} from NVIDIA… {f:P0}"
                : "Installing… Windows asks for permission once. The screen may go black a few times; close games first.");
            var stage = new Progress<string>(s => NvidiaStatus = s);
            var r = await _nvidia.InstallAsync(release, progress, stage);
            NvidiaResult = r.Message;
            if (r.NowInstalled is { } now) _installedNow = now;
        }
        finally
        {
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
