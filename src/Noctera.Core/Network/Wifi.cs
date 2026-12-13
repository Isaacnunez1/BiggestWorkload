namespace Noctera.Core.Network;

public enum WifiBand { Unknown, Ghz24, Ghz5, Ghz6 }

/// <summary>The Wi-Fi network this PC is connected to, as the adapter reports it.</summary>
public sealed record WifiLink(string Ssid, int FrequencyMhz, int SignalPercent, double RxMbps, double TxMbps, string Standard)
{
    public WifiBand Band => Wifi.BandOf(FrequencyMhz);
    public int Channel => Wifi.ChannelOf(FrequencyMhz);
}

/// <summary>A network the adapter can hear: one radio of one router (a router with two bands shows up twice).</summary>
public sealed record WifiNeighbour(string Ssid, int FrequencyMhz, int SignalPercent)
{
    public WifiBand Band => Wifi.BandOf(FrequencyMhz);
    public int Channel => Wifi.ChannelOf(FrequencyMhz);
}

public enum WifiCheckState { Good, Advice, Problem }

/// <summary>One finding about the Wi-Fi, with what to do about it.</summary>
public sealed record WifiCheck(string Id, string Title, string Text, WifiCheckState State);

public static class Wifi
{
    public static WifiBand BandOf(int mhz) => mhz switch
    {
        >= 2400 and < 2500 => WifiBand.Ghz24,
        >= 5150 and < 5925 => WifiBand.Ghz5,
        >= 5925 and < 7200 => WifiBand.Ghz6,
        _ => WifiBand.Unknown,
    };

    public static int ChannelOf(int mhz) => BandOf(mhz) switch
    {
        WifiBand.Ghz24 => mhz == 2484 ? 14 : (mhz - 2407) / 5,
        WifiBand.Ghz5 => (mhz - 5000) / 5,
        WifiBand.Ghz6 => (mhz - 5950) / 5,
        _ => 0,
    };

    public static string BandName(WifiBand b) => b switch
    {
        WifiBand.Ghz24 => "2.4 GHz",
        WifiBand.Ghz5 => "5 GHz",
        WifiBand.Ghz6 => "6 GHz",
        _ => "unknown band",
    };

    /// <summary>Whether two radios get in each other's way: 2.4 GHz channels overlap unless 5 apart; 5 and 6 GHz share an 80 MHz block of 4.</summary>
    public static bool Overlaps(int mhzA, int mhzB)
    {
        var band = BandOf(mhzA);
        if (band != BandOf(mhzB) || band == WifiBand.Unknown) return false;
        return band == WifiBand.Ghz24 ? Math.Abs(mhzA - mhzB) < 25 : Block(mhzA) == Block(mhzB);
    }

    private static int Block(int mhz) => BandOf(mhz) == WifiBand.Ghz5 ? (ChannelOf(mhz) - 36) / 16 : (ChannelOf(mhz) - 1) / 16;

    /// <summary>What is worth knowing about this Wi-Fi, problems first.</summary>
    public static IReadOnlyList<WifiCheck> Check(WifiLink link, IReadOnlyList<WifiNeighbour>? around)
    {
        var checks = new List<WifiCheck>();

        // Band: 5 and 6 GHz are faster and far less crowded than 2.4 GHz, at shorter range.
        var sameRouterFaster = around?.Where(n => n.Ssid == link.Ssid && n.Band > link.Band && n.Band != WifiBand.Unknown)
            .OrderByDescending(n => n.SignalPercent).FirstOrDefault();
        if (link.Band == WifiBand.Ghz24)
            checks.Add(sameRouterFaster is { } f
                ? new("band", "On the slow 2.4 GHz band", $"Your router also offers {link.Ssid} on {BandName(f.Band)}, here at {f.SignalPercent}% signal: several times faster and far less crowded. In Device Manager, open your Wi-Fi adapter › Advanced and set Preferred Band to {BandName(f.Band)} (Band Preference on some adapters).", WifiCheckState.Problem)
                : new("band", "On the slow 2.4 GHz band", "2.4 GHz reaches far but is slow and crowded. If your router can do 5 GHz, turn it on in the router's settings (often called dual band) or give it its own name, then connect to it.", WifiCheckState.Advice));
        else if (link.Band != WifiBand.Unknown)
            checks.Add(new("band", $"On the fast {BandName(link.Band)} band", "The best band for games and big downloads.", WifiCheckState.Good));

        // Signal: below about half, the adapter slows down and resends, which shows up as lag spikes.
        checks.Add(link.SignalPercent switch
        {
            < 40 => new("signal", $"Weak signal ({link.SignalPercent}%)", "The adapter slows down and resends at this strength, which games feel as lag spikes. Move the router up and into the open (not in a cabinet or behind the TV), bring the PC closer, or add a mesh point or a network cable.", WifiCheckState.Problem),
            < 65 => new("signal", $"Fair signal ({link.SignalPercent}%)", "Usable, but walls and other devices push it into spikes at busy times. Moving the router higher and out in the open usually helps.", WifiCheckState.Advice),
            _ => new("signal", $"Strong signal ({link.SignalPercent}%)", "The router is close enough for full speed.", WifiCheckState.Good),
        });

        // Crowding: other networks on the same or overlapping channels take turns with yours.
        if (around is null)
            checks.Add(new("crowding", "Nearby networks not checked", "Windows only lists the networks around you when location is on: Settings › Privacy & security › Location, and let desktop apps use it. Noctera doesn't use or keep your location.", WifiCheckState.Advice));
        else
        {
            var others = around.Where(n => n.Ssid != link.Ssid && n.SignalPercent >= 30 && Overlaps(n.FrequencyMhz, link.FrequencyMhz)).ToList();
            if (others.Count >= 4)
            {
                var hint = link.Band == WifiBand.Ghz24 ? Quietest24(around, link.Ssid) is { } q ? $" Channel {q} is the quietest here: choose it in the router's Wi-Fi settings." : "" : " Choose another channel, or Auto, in the router's Wi-Fi settings.";
                checks.Add(new("crowding", $"Crowded channel ({others.Count} other networks)", $"Your router shares channel {link.Channel} with {others.Count} nearby networks, and they take turns to talk.{hint}", WifiCheckState.Problem));
            }
            else
                checks.Add(new("crowding", others.Count == 0 ? "Channel to yourself" : $"Quiet channel ({others.Count} other {(others.Count == 1 ? "network" : "networks")})",
                    $"Channel {link.Channel} isn't crowded by your neighbors' Wi-Fi.", WifiCheckState.Good));
        }
        return checks.OrderByDescending(c => c.State).ToList();
    }

    /// <summary>Of the three 2.4 GHz channels that don't overlap (1, 6, 11), the one with the least signal from other networks.</summary>
    public static int? Quietest24(IReadOnlyList<WifiNeighbour> around, string mine)
    {
        var options = new[] { 1, 6, 11 };
        int Load(int ch) => around.Where(n => n.Ssid != mine && n.Band == WifiBand.Ghz24 && Math.Abs(n.Channel - ch) < 5).Sum(n => n.SignalPercent);
        return options.OrderBy(Load).First();
    }
}
