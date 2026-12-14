using System.Collections.ObjectModel;
using System.Windows.Input;
using Noctera.App.Platform;
using Noctera.Core.Network;

namespace Noctera.App.ViewModels;

/// <summary>Ping check: how long the router, the internet and game regions take to answer, and where any delay comes from.</summary>
public sealed class PingViewModel : ObservableObject
{
    private readonly INetworkProbe _network;
    private bool _busy, _checked;
    private string _status = "Measures each one ten times, in about five seconds. Close downloads and streams first for a fair reading.";

    public PingViewModel(INetworkProbe network)
    {
        _network = network;
        RunCommand = new AsyncCommand(RunAsync, () => !_busy);
    }

    public ICommand RunCommand { get; }
    public string RunText => _checked ? "CHECK AGAIN" : "CHECK PING";
    public string Status { get => _status; private set => Set(ref _status, value); }
    public string Title { get; private set; } = "";
    public string Text { get; private set; } = "";
    public bool HasResult => Title.Length > 0;
    public ObservableCollection<PingRow> Near { get; } = [];
    public ObservableCollection<PingRow> Regions { get; } = [];

    private async Task RunAsync()
    {
        _busy = true;
        CommandManager.InvalidateRequerySuggested();
        Status = "Measuring…";
        try
        {
            var results = await _network.PingAsync(PingDiagnosis.Regions);
            var onWifi = await Task.Run(_network.Wifi) is not null;
            (Title, Text) = PingDiagnosis.Of(results, onWifi);
            Near.Clear();
            Regions.Clear();
            foreach (var r in results.Where(r => r.Target.Kind != PingKind.Region)) Near.Add(new PingRow(r));
            var bestRegion = results.Where(r => r.Target.Kind == PingKind.Region && r.Reached).MinBy(r => r.Ping);
            foreach (var r in results.Where(r => r.Target.Kind == PingKind.Region).OrderBy(r => r.Reached ? r.Ping : double.MaxValue))
                Regions.Add(new PingRow(r, r == bestRegion));
            _checked = true;
            Status = "Ping is the time for a message to get there and back; jitter is how much it jumps between messages. Lower is better for both.";
        }
        finally
        {
            _busy = false;
            foreach (var n in new[] { nameof(Title), nameof(Text), nameof(HasResult), nameof(RunText) }) Raise(n);
            CommandManager.InvalidateRequerySuggested();
        }
    }
}

public sealed class PingRow(PingResult r, bool best = false)
{
    public string Name => r.Target.Name;
    public string Ping => r.Reached ? $"{r.Ping:0} ms" : "—";
    public string Detail => !r.Reached ? "No answer"
        : $"jitter {r.Jitter:0} ms{(r.LossPercent > 0 ? $" · {r.LossPercent:0}% lost" : "")}";
    public string Verdict => best ? $"{r.Verdict} · CLOSEST".ToUpperInvariant() : r.Verdict.ToUpperInvariant();
    public bool IsBad => !r.Reached || r.Verdict is "High" or "Poor" or "No answer";
    /// <summary>Bar length out of 200 ms, so regions compare at a glance.</summary>
    public double BarWidth => r.Reached ? Math.Clamp(r.Ping / 200 * 220, 3, 220) : 0;
}

/// <summary>Wi-Fi: what the connection is doing, what holds it back, and the two things Noctera can change.</summary>
public sealed class WifiViewModel : ObservableObject
{
    private readonly AppServices _services;
    private readonly SettingsViewModel _settings;
    private readonly WifiPowerFix _powerFix;
    private WifiLink? _link;
    private IReadOnlyList<WifiNeighbour>? _around;
    private bool? _powerSaving;
    private string? _message;

    public WifiViewModel(AppServices services, SettingsViewModel settings)
    {
        _services = services;
        _settings = settings;
        _powerFix = new WifiPowerFix(services.Network);
        RefreshCommand = new AsyncCommand(OpenAsync);
        PowerCommand = new AsyncCommand(TurnOffPowerSavingAsync, () => _powerSaving == true);
        AdapterCommand = new RelayCommand(_ => { if (!_services.IsDemo) Launcher.Open("devmgmt.msc"); });
        LocationCommand = new RelayCommand(_ => { if (!_services.IsDemo) Launcher.Open("ms-settings:privacy-location"); });
        WholeCommand = new AsyncCommand(CheckWholeAsync, () => !_wholeBusy);
        RouterCommand = new RelayCommand(_ => { if (_router is not null && !_services.IsDemo) Launcher.Open(_router.AdminUrl); }, _ => _router is not null);
    }

    // ---- The whole home network ----

    private bool _wholeBusy, _wholeChecked;
    private RouterInfo? _router;
    private BusyTest? _busy;
    private int? _devices;
    private string _wholeStatus = "Finds your router, tests how the connection holds up when the line is busy, and counts the devices sharing it. About 25 seconds; it downloads and uploads up to a few hundred MB on fast connections. Nothing on the router is changed.";

    public ICommand WholeCommand { get; }
    public ICommand RouterCommand { get; }
    public string WholeText => _wholeChecked ? "CHECK AGAIN" : "CHECK WHOLE NETWORK";
    public string WholeStatus { get => _wholeStatus; private set => Set(ref _wholeStatus, value); }
    public bool HasWhole => _wholeChecked;
    public string RouterName => _router?.Name ?? "No router found";
    public string RouterFacts => _router is null ? "" : $"At {_router.Address}. The address and password to sign in are usually on a sticker on the router. If the browser warns that the connection isn't private, that's normal for routers: choose Advanced, then continue to {_router.Address}.";
    public string Grade => _busy?.Grade ?? "—";
    public bool GradePoor => _busy?.Poor ?? false;
    public string GradeText => _busy is not { } b ? "The internet didn't answer, so the busy-line test couldn't run."
        : $"Delay {b.IdlePing:0} ms when quiet, {b.DownloadPing:0} ms while downloading, {b.UploadPing:0} ms while uploading. Measured {b.DownloadMbps:0} Mbps down, {b.UploadMbps:0} Mbps up.";
    public string DevicesText => _devices switch
    {
        null => "Couldn't count the devices on this network.",
        1 => "Only this PC is awake on the network right now.",
        { } n => $"{n} devices are awake on the network right now, this PC included. Sleeping phones may not show up.",
    };
    public ObservableCollection<WifiCheckRow> RouterSteps { get; } = [];

    private async Task CheckWholeAsync()
    {
        _wholeBusy = true;
        CommandManager.InvalidateRequerySuggested();
        try
        {
            WholeStatus = "Looking for your router…";
            var home = _services.Home;
            var routerTask = home.RouterAsync();
            var devicesTask = home.DevicesAsync();
            _router = await routerTask;
            var stage = new Progress<string>(s => WholeStatus = s);
            _busy = await home.BusyAsync(stage);
            WholeStatus = "Counting devices…";
            _devices = await devicesTask;
            RouterSteps.Clear();
            foreach (var step in HomeNetwork.Steps(new HomeNetworkReport(_router, _busy, _devices, _link, _around))) RouterSteps.Add(new WifiCheckRow(step));
            _wholeChecked = true;
            WholeStatus = "The grade shows how much the delay rises when someone downloads or uploads: A is barely at all, F is a lot. Changes on the router apply to every device at home.";
        }
        catch (Exception e) when (e is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException or InvalidOperationException)
        {
            WholeStatus = "The check stopped: " + e.Message;
        }
        finally
        {
            _wholeBusy = false;
            foreach (var n in new[] { nameof(WholeText), nameof(HasWhole), nameof(RouterName), nameof(RouterFacts), nameof(Grade), nameof(GradePoor), nameof(GradeText), nameof(DevicesText) }) Raise(n);
            CommandManager.InvalidateRequerySuggested();
        }
    }

    public ICommand RefreshCommand { get; }
    public ICommand PowerCommand { get; }
    public ICommand AdapterCommand { get; }
    public ICommand LocationCommand { get; }
    public bool OnWifi => _link is not null;
    public bool OnCable => _loaded && _link is null;
    private bool _loaded;
    public string Network => _link?.Ssid ?? "";
    public string Facts => _link is not { } l ? "" : string.Join(" · ", new[]
    {
        Wifi.BandName(l.Band) + (l.Channel > 0 ? $", channel {l.Channel}" : ""),
        $"{l.SignalPercent}% signal",
        l.RxMbps > 0 ? $"{l.RxMbps:0} Mbps link" : "",
        l.Standard,
    }.Where(s => s.Length > 0));
    public ObservableCollection<WifiCheckRow> Checks { get; } = [];
    public string? Message { get => _message; private set { Set(ref _message, value); Raise(nameof(HasMessage)); } }
    public bool HasMessage => Message is not null;
    public bool NeedsLocation { get; private set; }

    public string PowerText => _powerSaving switch
    {
        true => "On. The Wi-Fi adapter naps between messages to save power, even while plugged in, which adds small delays that games feel. Turning it off costs nothing on a desktop; on a laptop it only applies while charging.",
        false => "Off while plugged in: the adapter stays awake and answers at once.",
        _ => "This PC doesn't let Windows' power plan control the Wi-Fi adapter.",
    };
    public string PowerTitle => _powerSaving == true ? "Wi-Fi power saving is on" : "Wi-Fi power saving";

    public bool SteadyWifi
    {
        get => _settings.Current.SteadyWifi;
        set
        {
            _settings.Save(_settings.Current with { SteadyWifi = value });
            Raise();
            Raise(nameof(SteadyText));
        }
    }
    public string SteadyText => SteadyWifi
        ? "On. While a game runs, Windows doesn't scan for other networks in the background (the cause of a lag spike every minute or so on Wi-Fi) and keeps the connection in low-latency mode. It all returns to normal when the game closes."
        : "Off. While a game runs, Noctera can stop Windows scanning for other networks in the background, the cause of a lag spike every minute or so on Wi-Fi. It returns to normal when the game closes.";

    public async Task OpenAsync()
    {
        var (link, around, power) = await Task.Run(() => (_services.Network.Wifi(), _services.Network.Around(), _services.Network.PowerSaving()));
        _link = link;
        _around = around;
        _powerSaving = power;
        _loaded = true;
        Checks.Clear();
        if (link is not null)
            foreach (var c in Wifi.Check(link, around)) Checks.Add(new WifiCheckRow(c));
        NeedsLocation = link is not null && around is null;
        foreach (var n in new[] { nameof(OnWifi), nameof(OnCable), nameof(Network), nameof(Facts), nameof(PowerText), nameof(PowerTitle), nameof(NeedsLocation), nameof(SteadyWifi), nameof(SteadyText) })
            Raise(n);
        CommandManager.InvalidateRequerySuggested();
    }

    private async Task TurnOffPowerSavingAsync()
    {
        try
        {
            var point = await Task.Run(_powerFix.Apply);
            await _services.Store.SaveAsync(point);
            Message = "Done: the Wi-Fi adapter stays awake while plugged in. To go back, use Tune-up › History › Undo changes.";
        }
        catch (InvalidOperationException e) { Message = e.Message; }
        await OpenAsync();
    }
}

public sealed class WifiCheckRow(WifiCheck c)
{
    public string Title => c.Title;
    public string Text => c.Text;
    public string State => c.State switch { WifiCheckState.Problem => "FIX THIS", WifiCheckState.Advice => "WORTH A LOOK", _ => "GOOD" };
    public bool IsProblem => c.State == WifiCheckState.Problem;
}
