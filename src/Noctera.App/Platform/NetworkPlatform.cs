using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Noctera.Core.Network;

namespace Noctera.App.Platform;

/// <summary>Measures the delay to the router, the internet and game regions, and reads the Wi-Fi.</summary>
public interface INetworkProbe
{
    Task<IReadOnlyList<PingResult>> PingAsync(IReadOnlyList<PingTarget> regions, CancellationToken ct = default);
    /// <summary>The Wi-Fi network this PC is on, or null when it uses a cable (or has no Wi-Fi).</summary>
    WifiLink? Wifi();
    /// <summary>Networks the adapter can hear; null when Windows won't list them (location off).</summary>
    IReadOnlyList<WifiNeighbour>? Around();
    /// <summary>Whether the Wi-Fi adapter saves power while plugged in (null: not readable on this PC).</summary>
    bool? PowerSaving();
    /// <summary>Sets the plugged-in Wi-Fi power saving; returns the previous value to restore, or null if it couldn't be changed.</summary>
    int? SetPowerSaving(int value);
    /// <summary>While on: Windows doesn't scan for other networks in the background, and keeps the link in low-latency mode.</summary>
    void SteadyWifi(bool on);
}

public sealed class WindowsNetworkProbe : INetworkProbe
{
    private const int Samples = 10;

    public async Task<IReadOnlyList<PingResult>> PingAsync(IReadOnlyList<PingTarget> regions, CancellationToken ct = default)
    {
        var targets = new List<PingTarget>();
        if (Gateway() is { } gw) targets.Add(new PingTarget("router", "Your router", gw.ToString(), 0, PingKind.Router));
        targets.AddRange(PingDiagnosis.Internet);
        targets.AddRange(regions);
        var results = await Task.WhenAll(targets.Select(t => MeasureAsync(t, ct)));
        return results;
    }

    private static async Task<PingResult> MeasureAsync(PingTarget t, CancellationToken ct)
    {
        var samples = new List<double?>();
        if (t.Kind == PingKind.Region)
        {
            // Game servers rarely answer pings: time how long the region's endpoint takes to accept a connection, one round trip.
            IPAddress? ip = null;
            try { ip = (await Dns.GetHostAddressesAsync(t.Host, AddressFamily.InterNetwork, ct)).FirstOrDefault(); }
            catch (SocketException) { }
            for (var i = 0; i < Samples && ip is not null; i++)
            {
                samples.Add(await ConnectAsync(ip, t.Port, ct));
                await Task.Delay(200, ct);
            }
            if (ip is null) samples.AddRange(Enumerable.Repeat<double?>(null, Samples));
        }
        else
        {
            using var ping = new Ping();
            for (var i = 0; i < Samples; i++)
            {
                try
                {
                    var reply = await ping.SendPingAsync(t.Host, 1000);
                    samples.Add(reply.Status == IPStatus.Success ? Math.Max(0.5, reply.RoundtripTime) : null);
                }
                catch (PingException) { samples.Add(null); }
                await Task.Delay(200, ct);
            }
        }
        return new PingResult(t, samples);
    }

    private static async Task<double?> ConnectAsync(IPAddress ip, int port, CancellationToken ct)
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(1500);
        var sw = Stopwatch.StartNew();
        try
        {
            await socket.ConnectAsync(ip, port, timeout.Token);
            return sw.Elapsed.TotalMilliseconds;
        }
        catch (Exception e) when (e is SocketException or OperationCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>The router: the default gateway of the connection that is up and carries traffic.</summary>
    internal static IPAddress? Gateway() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().GatewayAddresses)
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any));

    // ---- Wi-Fi, through Windows' native Wi-Fi API (the same on every language of Windows) ----

    public WifiLink? Wifi()
    {
        using var w = WlanClient.Open();
        if (w is null) return null;
        foreach (var iface in w.Interfaces())
        {
            if (w.Query(iface, WlanClient.OpcodeCurrentConnection) is not { } conn) continue;
            using (conn)
            {
                var p = conn.Pointer;
                if (Marshal.ReadInt32(p, 0) != 1) continue; // wlan_interface_state_connected
                var ssidLength = Math.Clamp(Marshal.ReadInt32(p, 520), 0, 32);
                var ssidBytes = new byte[ssidLength];
                Marshal.Copy(p + 524, ssidBytes, 0, ssidLength);
                var phy = Marshal.ReadInt32(p, 568);
                var signal = Marshal.ReadInt32(p, 576);
                var rx = (uint)Marshal.ReadInt32(p, 580) / 1000.0;
                var tx = (uint)Marshal.ReadInt32(p, 584) / 1000.0;
                var ssid = Encoding.UTF8.GetString(ssidBytes);
                var freq = w.Neighbours(iface)?.Where(n => n.Ssid == ssid).OrderByDescending(n => n.SignalPercent).FirstOrDefault()?.FrequencyMhz ?? 0;
                var channel = w.Query(iface, WlanClient.OpcodeChannelNumber) is { } ch ? Read(ch) : 0;
                if (freq == 0 && channel > 0) freq = channel <= 14 ? (channel == 14 ? 2484 : 2407 + channel * 5) : 5000 + channel * 5;
                return new WifiLink(ssid, freq, signal, rx, tx, Standard(phy, freq));
            }
        }
        return null;

        static int Read(WlanClient.Memory m) { using (m) return Marshal.ReadInt32(m.Pointer); }
    }

    /// <summary>802.11 generation names people see on routers.</summary>
    private static string Standard(int phy, int freq) => phy switch
    {
        10 => freq >= 5925 ? "Wi-Fi 6E" : "Wi-Fi 6",
        11 => "Wi-Fi 7",
        8 => "Wi-Fi 5",
        7 => "Wi-Fi 4",
        4 or 6 => "Wi-Fi 3 or older",
        _ => "",
    };

    public IReadOnlyList<WifiNeighbour>? Around()
    {
        using var w = WlanClient.Open();
        if (w is null) return null;
        foreach (var iface in w.Interfaces())
            if (w.Neighbours(iface) is { } list) return list;
        return null;
    }

    // Power saving of the Wi-Fi adapter on mains power: Power Options › Wireless Adapter Settings › Power Saving Mode
    // (0 Maximum Performance, 1 Low, 2 Medium, 3 Maximum Power Saving). Found by its setting id in powercfg's listing.
    private const string PowerSavingSetting = "12bbebe6-58d6-4636-95bb-3217ef867c1a";

    public bool? PowerSaving() => ReadPowerSaving() is { } v ? v > 0 : null;

    private static int? ReadPowerSaving()
    {
        var subgroup = PowerSubgroup();
        if (subgroup is null) return null;
        var output = Powercfg($"/q SCHEME_CURRENT {subgroup} {PowerSavingSetting}");
        // The AC value is the first of the two hex values listed at the end.
        var values = System.Text.RegularExpressions.Regex.Matches(output ?? "", @":\s*0x([0-9a-fA-F]{8})\s*$", System.Text.RegularExpressions.RegexOptions.Multiline);
        return values.Count >= 2 ? Convert.ToInt32(values[^2].Groups[1].Value, 16) : null;
    }

    public int? SetPowerSaving(int value)
    {
        if (PowerSubgroup() is not { } subgroup || ReadPowerSaving() is not { } before) return null;
        if (Powercfg($"/setacvalueindex SCHEME_CURRENT {subgroup} {PowerSavingSetting} {value}") is null) return null;
        Powercfg("/setactive SCHEME_CURRENT");
        return ReadPowerSaving() == value ? before : null;
    }

    private static string? PowerSubgroup()
    {
        var all = Powercfg("/q SCHEME_CURRENT");
        if (all is null) return null;
        string? subgroup = null;
        foreach (var line in all.Split('\n'))
        {
            var m = System.Text.RegularExpressions.Regex.Match(line, @"([0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12})");
            if (!m.Success) continue;
            if (m.Value.Equals(PowerSavingSetting, StringComparison.OrdinalIgnoreCase)) return subgroup;
            // Subgroup lines come before their settings and are not indented as deeply.
            if (line.TrimStart().Length < line.Length && line.Length - line.TrimStart().Length <= 2) subgroup = m.Value;
        }
        return null;
    }

    private static string? Powercfg(string args)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "powercfg.exe"), args)
            {
                RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true,
            });
            if (p is null) return null;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
            return p.ExitCode == 0 ? output : null;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { return null; }
    }

    private WlanClient? _steady;

    public void SteadyWifi(bool on)
    {
        if (!on) { _steady?.Dispose(); _steady = null; return; }
        if (_steady is not null) return;
        _steady = WlanClient.Open();
        if (_steady is null) return;
        // Both hold only while this handle is open: closing it (or Noctera ending) gives Windows its normal behaviour back.
        foreach (var iface in _steady.Interfaces())
        {
            _steady.Set(iface, WlanClient.OpcodeMediaStreamingMode, true);
            _steady.Set(iface, WlanClient.OpcodeBackgroundScanEnabled, false);
        }
    }
}

/// <summary>A thin wrapper over wlanapi.dll.</summary>
internal sealed class WlanClient : IDisposable
{
    public const int OpcodeBackgroundScanEnabled = 2, OpcodeMediaStreamingMode = 3, OpcodeCurrentConnection = 7, OpcodeChannelNumber = 8;
    private IntPtr _handle;

    private WlanClient(IntPtr handle) => _handle = handle;

    public static WlanClient? Open()
    {
        try { return WlanOpenHandle(2, IntPtr.Zero, out _, out var h) == 0 ? new WlanClient(h) : null; }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return null; } // no Wi-Fi service (some desktops)
    }

    public IEnumerable<Guid> Interfaces()
    {
        if (WlanEnumInterfaces(_handle, IntPtr.Zero, out var list) != 0) yield break;
        try
        {
            var count = Marshal.ReadInt32(list, 0);
            for (var i = 0; i < count; i++)
            {
                var bytes = new byte[16];
                Marshal.Copy(list + 8 + i * 532, bytes, 0, 16);
                yield return new Guid(bytes);
            }
        }
        finally { WlanFreeMemory(list); }
    }

    public sealed class Memory(IntPtr pointer) : IDisposable
    {
        public IntPtr Pointer { get; } = pointer;
        public void Dispose() => WlanFreeMemory(Pointer);
    }

    public Memory? Query(Guid iface, int opcode) =>
        WlanQueryInterface(_handle, ref iface, opcode, IntPtr.Zero, out _, out var data, IntPtr.Zero) == 0 ? new Memory(data) : null;

    public bool Set(Guid iface, int opcode, bool value)
    {
        var data = Marshal.AllocHGlobal(4);
        try
        {
            Marshal.WriteInt32(data, value ? 1 : 0);
            return WlanSetInterface(_handle, ref iface, opcode, 4, data, IntPtr.Zero) == 0;
        }
        finally { Marshal.FreeHGlobal(data); }
    }

    /// <summary>Every radio the adapter heard at its last scan; null when Windows refuses (location turned off).</summary>
    public IReadOnlyList<WifiNeighbour>? Neighbours(Guid iface)
    {
        if (WlanGetNetworkBssList(_handle, ref iface, IntPtr.Zero, 3, false, IntPtr.Zero, out var list) != 0) return null;
        try
        {
            var count = Marshal.ReadInt32(list, 4);
            var result = new List<WifiNeighbour>();
            for (var i = 0; i < count; i++)
            {
                var e = list + 8 + i * 360;
                var len = Math.Clamp(Marshal.ReadInt32(e, 0), 0, 32);
                var ssid = new byte[len];
                Marshal.Copy(e + 4, ssid, 0, len);
                var quality = Marshal.ReadInt32(e, 60);
                var khz = (uint)Marshal.ReadInt32(e, 92);
                result.Add(new WifiNeighbour(Encoding.UTF8.GetString(ssid), (int)(khz / 1000), quality));
            }
            return result;
        }
        finally { WlanFreeMemory(list); }
    }

    public void Dispose()
    {
        if (_handle == IntPtr.Zero) return;
        WlanCloseHandle(_handle, IntPtr.Zero);
        _handle = IntPtr.Zero;
    }

    [DllImport("wlanapi.dll")] private static extern int WlanOpenHandle(uint version, IntPtr reserved, out uint negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")] private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);
    [DllImport("wlanapi.dll")] private static extern int WlanSetInterface(IntPtr handle, ref Guid iface, int opcode, int size, IntPtr data, IntPtr reserved);
    [DllImport("wlanapi.dll")] private static extern int WlanGetNetworkBssList(IntPtr handle, ref Guid iface, IntPtr ssid, int bssType, [MarshalAs(UnmanagedType.Bool)] bool securityEnabled, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")] private static extern void WlanFreeMemory(IntPtr memory);
}

/// <summary>Demo mode: a crowded 2.4 GHz connection whose router also has 5 GHz, and a connection that's fine past the Wi-Fi.</summary>
public sealed class DemoNetworkProbe : INetworkProbe
{
    private int _powerSaving = 2;

    public async Task<IReadOnlyList<PingResult>> PingAsync(IReadOnlyList<PingTarget> regions, CancellationToken ct = default)
    {
        await Task.Delay(1800, ct);
        double?[] S(double basis, double spread, int seed) { var r = new Random(seed); return Enumerable.Range(0, 10).Select(_ => (double?)Math.Round(basis + r.NextDouble() * spread, 1)).ToArray(); }
        var list = new List<PingResult>
        {
            new(new PingTarget("router", "Your router", "192.168.1.1", 0, PingKind.Router), [2, 3, 41, 2, 4, 3, 38, 2, 3, 29]),
            new(PingDiagnosis.Internet[0], S(14, 30, 1)),
            new(PingDiagnosis.Internet[1], S(16, 30, 2)),
        };
        var basis = new Dictionary<string, double> { ["us-east"] = 62, ["us-central"] = 48, ["us-west"] = 71, ["mexico"] = 24, ["brazil"] = 138, ["eu-west"] = 141, ["eu-central"] = 155, ["asia"] = 172, ["oceania"] = 205 };
        list.AddRange(regions.Select((t, i) => new PingResult(t, S(basis.GetValueOrDefault(t.Id, 90), 30, 10 + i))));
        return list;
    }

    public WifiLink? Wifi() => new("Casa", 2437, 58, 144.4, 130, "Wi-Fi 6");

    public IReadOnlyList<WifiNeighbour>? Around() =>
    [
        new("Casa", 2437, 58), new("Casa", 5180, 47),
        new("TOTALPLAY-8F21", 2437, 66), new("INFINITUM5C3A", 2442, 51), new("Depto 4B", 2432, 44), new("izzi-77D0", 2437, 38),
        new("HP-Print-2A", 2412, 31), new("Megacable_5G", 5260, 40),
    ];

    public bool? PowerSaving() => _powerSaving > 0;

    public int? SetPowerSaving(int value)
    {
        var before = _powerSaving;
        _powerSaving = value;
        return before;
    }

    public void SteadyWifi(bool on) { }
}

/// <summary>Wi-Fi power saving off while plugged in: a restore point, so Tune-up › History › Undo changes puts it back.</summary>
public sealed class WifiPowerFix(INetworkProbe network) : Noctera.Core.Restore.IFixHandler
{
    public const string Id = "wifi-power-saving";
    public string Action => Id;

    private static readonly string[] Levels = ["Maximum performance", "Low power saving", "Medium power saving", "Maximum power saving"];
    private static string Name(int v) => v is >= 0 and <= 3 ? Levels[v] : $"Level {v}";

    public Noctera.Core.Restore.RestorePoint Apply()
    {
        var before = network.SetPowerSaving(0) ?? throw new InvalidOperationException("Windows didn't let Noctera change the Wi-Fi power setting.");
        return new()
        {
            Action = Id,
            Title = "Wi-Fi power saving",
            Change = $"Plugged in: {Name(before)} → {Name(0)}",
            Previous = new Dictionary<string, string> { ["value"] = before.ToString(System.Globalization.CultureInfo.InvariantCulture) },
        };
    }

    public Task<Noctera.Core.Restore.RestorePoint> ApplyAsync(Noctera.Core.Doctor.Finding finding, CancellationToken ct = default) => Task.Run(Apply, ct);

    public Task UndoAsync(Noctera.Core.Restore.RestorePoint point, CancellationToken ct = default) => Task.Run(() =>
    {
        if (network.SetPowerSaving(int.Parse(point.Previous["value"], System.Globalization.CultureInfo.InvariantCulture)) is null)
            throw new InvalidOperationException("Windows didn't let Noctera change the Wi-Fi power setting back.");
    }, ct);
}
