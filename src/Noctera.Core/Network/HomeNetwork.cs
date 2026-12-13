using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Noctera.Core.Network;

/// <summary>The router, as it describes itself on the home network (UPnP) or on its own login page.</summary>
public sealed record RouterInfo(string Address, string? Maker, string? Model)
{
    /// <summary>"TP-Link Archer AX55", or "Your router" when it said nothing about itself.</summary>
    public string Name
    {
        get
        {
            var maker = Maker?.Trim() ?? "";
            var model = Model?.Trim() ?? "";
            if (model.Length > 0 && maker.Length > 0 && model.StartsWith(maker.Split(' ')[0], StringComparison.OrdinalIgnoreCase)) return model;
            var name = $"{maker} {model}".Trim();
            return name.Length > 0 ? name : "Your router";
        }
    }

    public string AdminUrl => $"http://{Address}/";
}

/// <summary>
/// The delay to the internet with the line quiet, then while it is full (downloading, then uploading). How much it rises is
/// what everyone at home feels as lag when someone streams or downloads ("bufferbloat").
/// </summary>
public sealed record BusyTest(double IdlePing, double DownloadPing, double UploadPing, double DownloadMbps, double UploadMbps)
{
    public double AddedDown => Math.Max(0, DownloadPing - IdlePing);
    public double AddedUp => Math.Max(0, UploadPing - IdlePing);
    public double Added => Math.Max(AddedDown, AddedUp);
    public string Grade => HomeNetwork.Grade(Added);
    public bool Poor => Grade is "C" or "D" or "F";
}

/// <summary>Where a router keeps the settings that matter, by brand. Menus move between models, so each says "usually".</summary>
public sealed record RouterGuide(string Brand, string[] Keywords, string? App, string? Channel, string? Qos, string? Firmware, bool IspBox = false);

public sealed record HomeNetworkReport(RouterInfo? Router, BusyTest? Busy, int? Devices, WifiLink? Link, IReadOnlyList<WifiNeighbour>? Around);

public static class HomeNetwork
{
    /// <summary>Grades as the common bufferbloat tests do, by the delay added under load.</summary>
    public static string Grade(double addedMs) => addedMs switch
    {
        < 5 => "A+",
        < 30 => "A",
        < 60 => "B",
        < 200 => "C",
        < 400 => "D",
        _ => "F",
    };

    public static IReadOnlyList<RouterGuide> Guides { get; } =
    [
        // Mesh systems run from a phone app.
        new("TP-Link Deco", ["deco"], "Deco app", null, "More › QoS", "More › Update Deco"),
        new("eero", ["eero"], "eero app", null, null, "Settings › Software updates"),
        new("Google Nest Wifi", ["google", "nest wifi", "onhub"], "Google Home app", null, "Wi-Fi › Priority device", null),
        new("Netgear Orbi", ["orbi"], null, "Advanced › Advanced Setup › Wireless Settings", null, "Advanced › Administration › Firmware Update"),
        new("TP-Link", ["tp-link", "tplink", "archer"], null, "Advanced › Wireless › Wireless Settings", "Advanced › QoS", "Advanced › System Tools › Firmware Upgrade"),
        new("ASUS", ["asus", "rt-ax", "rt-ac", "gt-ax", "rog rapture", "zenwifi"], null, "Wireless › General", "Adaptive QoS › QoS (choose Adaptive QoS)", "Administration › Firmware Upgrade"),
        new("Netgear", ["netgear", "nighthawk"], null, "Wireless (under Basic or Settings)", "Advanced › Setup › QoS Setup", "Advanced › Administration › Firmware Update"),
        new("Linksys", ["linksys", "velop"], null, "Wi-Fi Settings › Advanced Settings", "Media Prioritization", "Connectivity › Router Firmware Update"),
        new("D-Link", ["d-link", "dlink"], null, "Settings › Wireless", "Features › QoS Engine", "Management › Upgrade"),
        new("FRITZ!Box", ["fritz", "avm"], null, "Wi-Fi › Radio Channel", "Internet › Filters › Prioritization", "System › Update"),
        new("Ubiquiti UniFi", ["ubiquiti", "unifi", "ubnt"], "UniFi Network app", "Settings › WiFi", "Settings › Internet › Smart Queues", "UniFi Devices › Update"),
        new("MikroTik", ["mikrotik", "routeros"], null, "Wireless › the Wi-Fi interface › Frequency", "Queues", "System › Packages › Check For Updates"),
        new("Xiaomi", ["xiaomi", "mi router", "redmi"], null, "Settings › Wi-Fi settings", "QoS (Smart QoS)", "Settings › Status › Update"),
        new("Tenda", ["tenda"], null, "Wi-Fi Settings › Channel & Bandwidth", "Bandwidth Control", "System Settings › Firmware Upgrade"),
        // Boxes from internet providers: the provider usually updates them and many have no QoS.
        new("Huawei", ["huawei", "hg8", "eg8", "hg6"], null, "Advanced › WLAN › 2.4G Advanced or 5G Advanced", null, null, IspBox: true),
        new("ZTE", ["zte", "zxhn", "f660", "f670", "h298", "h108"], null, "Network › WLAN › WLAN Advanced (or Local Network › WLAN)", null, null, IspBox: true),
        new("Technicolor", ["technicolor", "thomson", "tc7", "cga"], null, "Wireless › Radio", null, null, IspBox: true),
        new("Arris", ["arris", "surfboard", "tg16", "tg24", "tg32"], null, "Gateway › Connection › Wi-Fi (or Wireless › Radio)", null, null, IspBox: true),
        new("Sagemcom", ["sagemcom", "fast"], null, "Wi-Fi › Advanced settings", null, null, IspBox: true),
        new("Xfinity", ["xfinity", "comcast"], "Xfinity app", "Gateway › Connection › Wi-Fi", null, null, IspBox: true),
        // Spectrum's routers (made by Askey and Sagemcom) are run from the customer's account: channels are automatic, there is no QoS.
        new("Spectrum", ["spectrum", "charter", "sax1v1", "sax2v1", "sac2v1", "rac2v1", "askey"], "My Spectrum app", null, null, null, IspBox: true),
        new("Nokia", ["nokia", "g-240", "g-2425"], null, "Network › Wireless (2.4GHz or 5GHz)", null, null, IspBox: true),
        new("Sercomm", ["sercomm"], null, "Wi-Fi › Advanced", null, null, IspBox: true),
    ];

    /// <summary>The guide for this router, by any word it gave about itself; null for a brand Noctera doesn't know.</summary>
    public static RouterGuide? GuideFor(RouterInfo? router)
    {
        if (router is null) return null;
        var text = $"{router.Maker} {router.Model}".ToLowerInvariant();
        if (string.IsNullOrWhiteSpace(text)) return null;
        // "fast" (Sagemcom F@st) is too common a word to match alone.
        return Guides.FirstOrDefault(g => g.Keywords.Any(k => k == "fast" ? Regex.IsMatch(text, @"\bf@?st\s?\d") : text.Contains(k)));
    }

    /// <summary>The maker and model in a UPnP device description (the XML a router's LOCATION header points to).</summary>
    public static (string? Maker, string? Model) ParseDescription(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            var device = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "device");
            if (device is null) return (null, null);
            string? Field(string name) => device.Elements().FirstOrDefault(e => e.Name.LocalName == name)?.Value.Trim() is { Length: > 0 } v ? v : null;
            var maker = Field("manufacturer");
            var model = Field("modelName");
            var number = Field("modelNumber");
            if (model is not null && number is not null && !model.Contains(number, StringComparison.OrdinalIgnoreCase) && number.Any(char.IsLetter))
                model = $"{model} {number}";
            model ??= Field("friendlyName");
            return (Clean(maker), Clean(model));
        }
        catch (System.Xml.XmlException) { return (null, null); }
    }

    /// <summary>The brand in a login page's title ("NETGEAR Router R7000", "FRITZ!Box"), when it names one Noctera knows.</summary>
    public static string? BrandInTitle(string html)
    {
        var m = Regex.Match(html, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (!m.Success) return null;
        var title = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value).Trim();
        return Clean(GuideFor(new RouterInfo("", title, null)) is null ? null : title);
    }

    // Brand words that are safe to look for anywhere in a login page, its headers or its certificate (whole words only).
    private static readonly (string Word, string Brand)[] BrandWords =
    [
        ("deco", "TP-Link Deco"), ("eero", "eero"), ("orbi", "Netgear Orbi"), ("velop", "Linksys"), ("nighthawk", "Netgear"),
        ("tp-link", "TP-Link"), ("tplink", "TP-Link"), ("archer", "TP-Link"), ("asus", "ASUS"), ("asuswrt", "ASUS"), ("netgear", "Netgear"),
        ("linksys", "Linksys"), ("d-link", "D-Link"), ("dlink", "D-Link"), ("fritz", "FRITZ!Box"), ("fritz!box", "FRITZ!Box"),
        ("ubiquiti", "Ubiquiti UniFi"), ("unifi", "Ubiquiti UniFi"), ("mikrotik", "MikroTik"), ("routeros", "MikroTik"), ("xiaomi", "Xiaomi"),
        ("tenda", "Tenda"), ("huawei", "Huawei"), ("zte", "ZTE"), ("zxhn", "ZTE"), ("technicolor", "Technicolor"), ("arris", "Arris"),
        ("surfboard", "Arris"), ("sagemcom", "Sagemcom"), ("xfinity", "Xfinity"), ("spectrum", "Spectrum"), ("charter", "Spectrum"), ("askey", "Spectrum"), ("nokia", "Nokia"), ("sercomm", "Sercomm"),
    ];

    /// <summary>
    /// The brand named in what a router's login page gives away: its title, headers ("Server", the sign-in realm), its
    /// certificate's name, and the page itself. The page's title wins when it names a brand, as it often carries the model too.
    /// </summary>
    public static (string? Maker, string? Model) BrandIn(string? html, IEnumerable<string?> extra)
    {
        if (html is not null && BrandInTitle(html) is { } titled) return (titled, null);
        var text = string.Join("\n", extra.Where(e => !string.IsNullOrWhiteSpace(e)).Append(html ?? "")).ToLowerInvariant();
        foreach (var (word, brand) in BrandWords)
            if (Regex.IsMatch(text, $@"(?<![a-z0-9]){Regex.Escape(word)}(?![a-z])")) return (brand, null);
        return (null, null);
    }

    private static string? Clean(string? s)
    {
        if (s is null) return null;
        s = Regex.Replace(s, @"\s+", " ").Trim();
        return s.Length is 0 or > 60 ? null : s;
    }

    /// <summary>Of the 5 GHz channels most routers allow (36, 52, 100, 149), the one with the least signal from other networks.</summary>
    public static int Quietest5(IReadOnlyList<WifiNeighbour> around, string mine)
    {
        // 36 and 149 first: 52 and 100 make the router pause when it hears radar, so they win only when clearly quieter.
        var options = new[] { (Ch: 36, Penalty: 0), (Ch: 149, Penalty: 0), (Ch: 52, Penalty: 40), (Ch: 100, Penalty: 40) };
        int Load(int ch) => around.Where(n => n.Ssid != mine && n.Band == WifiBand.Ghz5 && n.Channel >= ch && n.Channel < ch + 16).Sum(n => n.SignalPercent);
        return options.OrderBy(o => Load(o.Ch) + o.Penalty).First().Ch;
    }

    /// <summary>What to change on the router, for everyone at home, problems first.</summary>
    public static IReadOnlyList<WifiCheck> Steps(HomeNetworkReport r)
    {
        var steps = new List<WifiCheck>();
        var guide = GuideFor(r.Router);
        var brand = guide?.Brand ?? "your router";
        string Where(string? path) => guide?.App is { } app ? $"In the {app}, usually {path}." : $"In the router's settings, usually {path}.";

        // Lag under load: QoS / Smart Queue on the router is the fix that reaches every device.
        if (r.Busy is { Poor: true } b)
        {
            var load = b.AddedDown >= b.AddedUp ? "downloads or streams" : "uploads (cloud backups, video calls, sending files)";
            var intro = $"When someone {load}, the delay rises from {b.IdlePing:0} to {b.IdlePing + b.Added:0} ms for every device at home. ";
            var speeds = b.DownloadMbps > 0 && b.UploadMbps > 0 ? $" If it asks for your speeds, enter about 90% of what Noctera measured: {b.DownloadMbps * 0.9:0} Mbps down and {b.UploadMbps * 0.9:0} Mbps up." : "";
            steps.Add(guide?.Qos is { } qos
                ? new("qos", $"Turn on QoS (grade {b.Grade} when busy)", intro + $"QoS makes the router share the line fairly, so games and calls stay quick while others download. {Where(qos)}{speeds}", WifiCheckState.Problem)
                : guide?.IspBox == true
                    ? new("qos", $"Lag when the line is busy (grade {b.Grade})", intro + "Boxes from internet providers rarely have a setting that fixes this. Schedule big downloads, game updates and cloud backups outside game time, or ask the provider for a box with QoS. A router of your own with Smart Queue (SQM) or Adaptive QoS behind it fixes it for everyone.", WifiCheckState.Problem)
                    : new("qos", $"Lag when the line is busy (grade {b.Grade})", intro + $"Look for QoS, Smart Queue or SQM in {(guide is null ? "the router's settings" : brand + "'s settings")} and turn it on; it makes the router share the line fairly.{speeds} If there's none, schedule big downloads and backups outside game time.", WifiCheckState.Problem));
        }

        // Crowded channel: the router can move every device at once.
        if (r.Link is { } link && r.Around is { } around)
        {
            var others = around.Count(n => n.Ssid != link.Ssid && n.SignalPercent >= 30 && Wifi.Overlaps(n.FrequencyMhz, link.FrequencyMhz));
            if (others >= 4 && link.Band is WifiBand.Ghz24 or WifiBand.Ghz5)
            {
                var best = link.Band == WifiBand.Ghz24 ? Wifi.Quietest24(around, link.Ssid) ?? 1 : Quietest5(around, link.Ssid);
                var band = Wifi.BandName(link.Band);
                if (best == link.Channel)
                    steps.Add(new("channel", $"Busy airwaves ({others} networks nearby)", $"Channel {link.Channel} is already the quietest {band} channel here, so changing it won't help. Using 5 GHz, or a cable for the PC or TV, takes load off the air for everyone.", WifiCheckState.Advice));
                else if (guide is { Channel: null })
                    steps.Add(new("channel", $"Crowded channel ({others} networks nearby)", $"Your {brand} shares channel {link.Channel} with {others} neighbors. It picks channels itself: restart it from the {guide.App ?? "app"} so it looks again; channel {best} is the quietest here right now.", WifiCheckState.Problem));
                else
                    steps.Add(new("channel", $"Set the {band} channel to {best}", $"Your router shares channel {link.Channel} with {others} neighbors and every device at home waits its turn. Channel {best} is the quietest here. {Where(guide?.Channel ?? "Wireless or Wi-Fi settings › Channel")} Devices reconnect by themselves within a minute.{(guide is null ? " If there's no channel setting, the router picks channels itself: restart it (unplug it for 30 seconds) so it looks again." : "")}", WifiCheckState.Problem));
            }

            // Only 2.4 GHz: everyone at home is on the slow, crowded band.
            if (link.Band == WifiBand.Ghz24 && !around.Any(n => n.Ssid == link.Ssid && n.Band is WifiBand.Ghz5 or WifiBand.Ghz6))
                steps.Add(new("five", "Turn on 5 GHz", $"Noctera hears {link.Ssid} only on 2.4 GHz, the slow and crowded band. If {brand} can do 5 GHz, turn it on in the Wi-Fi settings with the same name and password (often called dual band or Smart Connect): nearby devices then move to it by themselves.", WifiCheckState.Advice));
        }

        if (r.Devices is >= 20 && r.Busy is { Poor: true })
            steps.Add(new("devices", $"{r.Devices} devices share the network", "Each phone, TV, console and smart plug takes turns on the same Wi-Fi. Plug the ones that don't move (TV, console, PC) into the router with a cable where you can: that frees the air for the rest.", WifiCheckState.Advice));

        if (steps.Count == 0)
            steps.Add(new("fine", "Nothing to change on the router", r.Busy is { } ok
                ? $"Grade {ok.Grade} when the line is busy, and the channel isn't crowded. Everyone at home gets a steady connection from {(guide is null ? "this router" : brand)}."
                : "The channel isn't crowded. Everyone at home gets a steady connection from this router.", WifiCheckState.Good));

        // Software updates fix Wi-Fi bugs and security holes for every device.
        if (guide is { IspBox: true })
            steps.Add(new("firmware", "Router updates come from your provider", "Your internet provider updates this box. If it's several years old, ask them for a newer one: they often replace it for free.", WifiCheckState.Good));
        else
            steps.Add(new("firmware", "Keep the router's software up to date", (guide?.Firmware is { } fw ? Where(fw) : "In the router's settings, look for Firmware or Software update.") + " Updates fix Wi-Fi bugs and security holes for every device at once.", WifiCheckState.Good));

        return steps.OrderByDescending(s => s.State).ToList();
    }
}
