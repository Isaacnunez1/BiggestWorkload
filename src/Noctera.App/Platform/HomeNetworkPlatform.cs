using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using Noctera.Core.Network;

namespace Noctera.App.Platform;

/// <summary>The whole home network: the router, the line under load, and how many devices share it. Changes nothing.</summary>
public interface IHomeNetwork
{
    /// <summary>The router, named by what it says about itself; null when there is no router (no network).</summary>
    Task<RouterInfo?> RouterAsync(CancellationToken ct = default);
    /// <summary>Delay with the line quiet, then full; reports each stage. Null when the internet didn't answer.</summary>
    Task<BusyTest?> BusyAsync(IProgress<string> stage, CancellationToken ct = default);
    /// <summary>Devices on the home network right now (this PC included, the router not); null when it can't tell.</summary>
    Task<int?> DevicesAsync(CancellationToken ct = default);
}

public sealed class WindowsHomeNetwork : IHomeNetwork
{
    private static readonly HttpClient Lan = new(new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = TimeSpan.FromSeconds(3) };
    private static readonly HttpClient Web = MakeWeb();

    private static HttpClient MakeWeb()
    {
        var h = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        h.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) Noctera");
        return h;
    }

    // ---- The router ----

    public async Task<RouterInfo?> RouterAsync(CancellationToken ct = default)
    {
        if (WindowsNetworkProbe.Gateway() is not { } gw) return null;
        string? maker = null, model = null;
        // UPnP: most home routers answer a discovery message with the address of a description naming maker and model.
        foreach (var location in await DiscoverAsync(gw, ct))
        {
            try
            {
                var xml = await Lan.GetStringAsync(location, ct);
                (maker, model) = HomeNetwork.ParseDescription(xml);
                if (maker is not null || model is not null) break;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { }
        }
        // Otherwise the login page often names the brand: in its title, its headers, its certificate or the page itself.
        if (maker is null && model is null)
            (maker, model) = await LoginPageAsync(gw, ct);
        return new RouterInfo(gw.ToString(), maker, model);
    }

    /// <summary>
    /// Reads the router's login page (http, then https, following a redirect only to the router itself). Routers sign their page
    /// with their own certificate, so it is read without checking it: nothing is sent, and only the router's own address is asked.
    /// </summary>
    private static async Task<(string? Maker, string? Model)> LoginPageAsync(IPAddress gateway, CancellationToken ct)
    {
        var host = gateway.ToString();
        var clues = new List<string?>();
        using var handler = new SocketsHttpHandler { AllowAutoRedirect = false, UseProxy = false };
        handler.SslOptions.RemoteCertificateValidationCallback = (_, cert, _, _) =>
        {
            if (cert is not null) { clues.Add(cert.Subject); clues.Add(cert.Issuer); }
            return true;
        };
        using var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(4) };
        string? html = null;
        var queue = new Queue<Uri>([new Uri($"http://{host}/"), new Uri($"https://{host}/")]);
        for (var tries = 0; queue.Count > 0 && tries < 4; tries++)
        {
            var url = queue.Dequeue();
            try
            {
                using var response = await http.GetAsync(url, ct);
                clues.AddRange(response.Headers.Server.Select(v => v.ToString()));
                clues.AddRange(response.Headers.WwwAuthenticate.Select(v => v.ToString()));
                if (response.Headers.Location is { } to)
                {
                    var next = to.IsAbsoluteUri ? to : new Uri(url, to);
                    if (next.Host == host && next.Scheme is "http" or "https") queue = new Queue<Uri>([next, .. queue]);
                    continue;
                }
                var body = await response.Content.ReadAsStringAsync(ct);
                html = body.Length > 60000 ? body[..60000] : body;
                if (HomeNetwork.BrandIn(html, clues) is { Maker: not null } found) return found;
            }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidOperationException or IOException) { }
        }
        return HomeNetwork.BrandIn(html, clues);
    }

    /// <summary>SSDP search: description addresses offered by the router itself (never by other devices, never off the home network).</summary>
    private static async Task<List<Uri>> DiscoverAsync(IPAddress gateway, CancellationToken ct)
    {
        var found = new List<Uri>();
        try
        {
            using var udp = new UdpClient(AddressFamily.InterNetwork);
            udp.Client.Bind(new IPEndPoint(IPAddress.Any, 0));
            var target = new IPEndPoint(IPAddress.Parse("239.255.255.250"), 1900);
            foreach (var st in new[] { "urn:schemas-upnp-org:device:InternetGatewayDevice:1", "upnp:rootdevice" })
            {
                var msg = Encoding.ASCII.GetBytes($"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: \"ssdp:discover\"\r\nMX: 2\r\nST: {st}\r\n\r\n");
                await udp.SendAsync(msg, target, ct);
            }
            using var window = CancellationTokenSource.CreateLinkedTokenSource(ct);
            window.CancelAfter(2500);
            while (true)
            {
                UdpReceiveResult r;
                try { r = await udp.ReceiveAsync(window.Token); }
                catch (OperationCanceledException) { break; }
                if (!r.RemoteEndPoint.Address.Equals(gateway)) continue;
                var text = Encoding.ASCII.GetString(r.Buffer);
                var line = text.Split("\r\n").FirstOrDefault(l => l.StartsWith("LOCATION:", StringComparison.OrdinalIgnoreCase));
                if (line is null || !Uri.TryCreate(line[9..].Trim(), UriKind.Absolute, out var uri)) continue;
                if (uri.Scheme != Uri.UriSchemeHttp || uri.Host != gateway.ToString() || found.Contains(uri)) continue;
                found.Add(uri);
            }
        }
        catch (SocketException) { }
        return found;
    }

    // ---- The line under load ----

    private const string PingHost = "1.1.1.1";
    private static readonly TimeSpan LoadTime = TimeSpan.FromSeconds(7);

    public async Task<BusyTest?> BusyAsync(IProgress<string> stage, CancellationToken ct = default)
    {
        stage.Report("Measuring the delay with the line quiet…");
        var idle = await PingsAsync(TimeSpan.FromSeconds(3), ct);
        if (idle.Count < 3) return null;

        stage.Report("Filling the line with a download…");
        var (down, downMbps) = await UnderLoadAsync(Download, ct);
        stage.Report("Filling the line with an upload…");
        var (up, upMbps) = await UnderLoadAsync(Upload, ct);
        if (down.Count < 3 && up.Count < 3) return null;
        return new BusyTest(Median(idle), down.Count > 0 ? Median(down) : Median(idle), up.Count > 0 ? Median(up) : Median(idle), downMbps, upMbps);
    }

    private static async Task<(List<double> Pings, double Mbps)> UnderLoadAsync(Func<long[], int, CancellationToken, Task> load, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var bytes = new long[1];
        var sw = Stopwatch.StartNew();
        var streams = Enumerable.Range(0, 4).Select(i => load(bytes, i, stop.Token)).ToList();
        await Task.Delay(1500, ct); // let the line fill before measuring
        var pings = await PingsAsync(LoadTime - TimeSpan.FromSeconds(1.5), ct);
        var seconds = sw.Elapsed.TotalSeconds;
        var moved = Interlocked.Read(ref bytes[0]);
        stop.Cancel();
        try { await Task.WhenAll(streams); } catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException) { }
        return (pings, seconds > 0 ? moved * 8 / seconds / 1_000_000 : 0);
    }

    // Cloudflare's speed test endpoints: plain files of the size asked for, and a sink for uploads.
    private static async Task Download(long[] bytes, int stream, CancellationToken ct)
    {
        var buffer = new byte[64 * 1024];
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var response = await Web.GetAsync("https://speed.cloudflare.com/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, ct);
                await using var body = await response.Content.ReadAsStreamAsync(ct);
                int n;
                while ((n = await body.ReadAsync(buffer, ct)) > 0) Interlocked.Add(ref bytes[0], n);
            }
            catch (Exception e) when (e is HttpRequestException or IOException && !ct.IsCancellationRequested) { await Task.Delay(300, ct); }
        }
    }

    private static readonly byte[] Chunk = new byte[2 * 1024 * 1024];

    private static async Task Upload(long[] bytes, int stream, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                using var content = new CountingContent(Chunk, bytes);
                using var response = await Web.PostAsync("https://speed.cloudflare.com/__up", content, ct);
            }
            catch (Exception e) when (e is HttpRequestException or IOException && !ct.IsCancellationRequested) { await Task.Delay(300, ct); }
        }
    }

    /// <summary>A body that counts what has left the PC as it goes, so the speed is right even when cut off mid-way.</summary>
    private sealed class CountingContent(byte[] data, long[] bytes) : HttpContent
    {
        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
        {
            for (var at = 0; at < data.Length; at += 64 * 1024)
            {
                var n = Math.Min(64 * 1024, data.Length - at);
                await stream.WriteAsync(data.AsMemory(at, n));
                Interlocked.Add(ref bytes[0], n);
            }
        }

        protected override bool TryComputeLength(out long length) { length = data.Length; return true; }
    }

    private static async Task<List<double>> PingsAsync(TimeSpan duration, CancellationToken ct)
    {
        var list = new List<double>();
        using var ping = new Ping();
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            try
            {
                var reply = await ping.SendPingAsync(PingHost, 1500);
                if (reply.Status == IPStatus.Success) list.Add(Math.Max(0.5, reply.RoundtripTime));
            }
            catch (PingException) { }
            await Task.Delay(200, ct);
        }
        return list;
    }

    private static double Median(List<double> v)
    {
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    // ---- Devices on the network ----

    public async Task<int?> DevicesAsync(CancellationToken ct = default)
    {
        if (WindowsNetworkProbe.Gateway() is not { } gw) return null;
        var mine = NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up && n.GetIPProperties().GatewayAddresses.Any(g => g.Address.Equals(gw)))
            .SelectMany(n => n.GetIPProperties().UnicastAddresses)
            .FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork);
        if (mine is null) return null;
        var prefix = mine.PrefixLength;
        var network = ToUInt(mine.Address) & Mask(prefix);
        // A quick knock on each address of a normal-sized home network, so every device that's awake shows up in Windows'
        // neighbor list. Phones ignore the knock itself but still answer the address lookup it starts.
        if (prefix >= 22)
        {
            var hosts = Enumerable.Range(1, (int)(~Mask(prefix)) - 1).Select(i => FromUInt(network + (uint)i)).ToList();
            using var gate = new SemaphoreSlim(64);
            await Task.WhenAll(hosts.Select(async h =>
            {
                await gate.WaitAsync(ct);
                try { using var p = new Ping(); await p.SendPingAsync(h, 400); }
                catch (PingException) { }
                finally { gate.Release(); }
            }));
        }
        var macs = new HashSet<string>();
        foreach (var (ip, mac) in Neighbours())
            if ((ToUInt(ip) & Mask(prefix)) == network && !ip.Equals(gw) && !ip.Equals(mine.Address) && IsDevice(mac)) macs.Add(mac);
        return macs.Count + 1; // and this PC
    }

    private static bool IsDevice(string mac) =>
        mac.Length == 12 && mac != "000000000000" && mac != "FFFFFFFFFFFF" && !mac.StartsWith("01005E", StringComparison.Ordinal);

    private static uint Mask(int prefix) => prefix == 0 ? 0 : uint.MaxValue << (32 - prefix);
    private static uint ToUInt(IPAddress a) { var b = a.GetAddressBytes(); return (uint)(b[0] << 24 | b[1] << 16 | b[2] << 8 | b[3]); }
    private static IPAddress FromUInt(uint v) => new([(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v]);

    /// <summary>Windows' IPv4 neighbor (ARP) table: addresses it has found on the local network, with their hardware addresses.</summary>
    private static List<(IPAddress Ip, string Mac)> Neighbours()
    {
        var list = new List<(IPAddress, string)>();
        var size = 0;
        GetIpNetTable(IntPtr.Zero, ref size, false);
        if (size <= 0) return list;
        var table = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpNetTable(table, ref size, false) != 0) return list;
            var count = Marshal.ReadInt32(table);
            for (var i = 0; i < count; i++)
            {
                var row = table + 4 + i * 24;
                var macLength = Math.Clamp(Marshal.ReadInt32(row, 4), 0, 8);
                var mac = new byte[macLength];
                Marshal.Copy(row + 8, mac, 0, macLength);
                var addr = (uint)Marshal.ReadInt32(row, 16);
                var type = Marshal.ReadInt32(row, 20);
                if (type is not (3 or 4)) continue; // dynamic or static; not invalid or unresolved
                list.Add((new IPAddress(addr), Convert.ToHexString(mac)));
            }
        }
        finally { Marshal.FreeHGlobal(table); }
        return list;
    }

    [DllImport("iphlpapi.dll")] private static extern int GetIpNetTable(IntPtr table, ref int size, bool order);
}

/// <summary>Demo mode: a TP-Link whose line lags when busy, on a crowded channel, with 14 devices.</summary>
public sealed class DemoHomeNetwork : IHomeNetwork
{
    public async Task<RouterInfo?> RouterAsync(CancellationToken ct = default)
    {
        await Task.Delay(600, ct);
        return new RouterInfo("192.168.1.1", "TP-Link", "Archer AX55");
    }

    public async Task<BusyTest?> BusyAsync(IProgress<string> stage, CancellationToken ct = default)
    {
        stage.Report("Measuring the delay with the line quiet…");
        await Task.Delay(700, ct);
        stage.Report("Filling the line with a download…");
        await Task.Delay(700, ct);
        stage.Report("Filling the line with an upload…");
        await Task.Delay(700, ct);
        return new BusyTest(14, 182, 96, 312, 38);
    }

    public async Task<int?> DevicesAsync(CancellationToken ct = default)
    {
        await Task.Delay(400, ct);
        return 14;
    }
}
