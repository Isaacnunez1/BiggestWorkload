using Noctera.Core.Network;
using Xunit;

namespace Noctera.Core.Tests;

public class NetworkTests
{
    private static readonly PingTarget Router = new("router", "Your router", "192.168.1.1", 0, PingKind.Router);
    private static readonly PingTarget Net = PingDiagnosis.Internet[0];
    private static readonly PingTarget East = PingDiagnosis.Regions[0];

    private static PingResult R(PingTarget t, params double?[] ms) => new(t, ms);

    [Fact]
    public void Ping_takes_the_middle_value_and_measures_jumps_and_loss()
    {
        var r = R(Net, 20, 22, null, 21, 80);
        Assert.Equal(21.5, r.Ping);
        Assert.Equal(20, r.LossPercent);
        Assert.Equal((2 + 1 + 59) / 3.0, r.Jitter, 3);
        Assert.Equal("Great", r.Verdict);
    }

    [Fact]
    public void Diagnosis_finds_where_the_delay_starts()
    {
        var wifi = PingDiagnosis.Of([R(Router, 3, 40, 4, 35, 5), R(Net, 30, 60, 28), R(East, 50, 52)], onWifi: true);
        Assert.Equal("Your Wi-Fi is the weak link", wifi.Title);

        var provider = PingDiagnosis.Of([R(Router, 1, 1, 1, 1), R(Net, 20, null, 21, null, 22, 20, 21, 20, 22, 21), R(East, 50)], onWifi: false);
        Assert.Equal("Your connection is dropping packets", provider.Title);

        var fine = PingDiagnosis.Of([R(Router, 1, 1, 2), R(Net, 12, 13, 12), R(East, 30, 30), R(PingDiagnosis.Regions[5], 110)], onWifi: true);
        Assert.Equal("Your connection is ready for online games", fine.Title);
        Assert.Contains("US East (Virginia) at 30 ms", fine.Text);

        Assert.Equal("No internet connection", PingDiagnosis.Of([R(Router, 1), R(Net, null, null)], onWifi: false).Title);
    }

    [Fact]
    public void Bands_and_channels_come_from_the_frequency()
    {
        Assert.Equal((WifiBand.Ghz24, 6), (Wifi.BandOf(2437), Wifi.ChannelOf(2437)));
        Assert.Equal((WifiBand.Ghz5, 36), (Wifi.BandOf(5180), Wifi.ChannelOf(5180)));
        Assert.Equal((WifiBand.Ghz6, 5), (Wifi.BandOf(5975), Wifi.ChannelOf(5975)));
        Assert.True(Wifi.Overlaps(2437, 2447));   // 6 and 8
        Assert.False(Wifi.Overlaps(2412, 2437));  // 1 and 6
        Assert.True(Wifi.Overlaps(5180, 5240));   // 36 and 48: same 80 MHz block
        Assert.False(Wifi.Overlaps(5180, 5260));  // 36 and 52
    }

    [Fact]
    public void Checks_point_to_the_faster_band_and_a_quieter_channel()
    {
        var link = new WifiLink("Casa", 2437, 72, 144, 144, "Wi-Fi 6");
        var around = new List<WifiNeighbour>
        {
            new("Casa", 5180, 61),
            new("Vecino1", 2437, 80), new("Vecino2", 2442, 60), new("Vecino3", 2432, 55), new("Vecino4", 2437, 40),
            new("Vecino5", 2412, 35),
        };
        var checks = Wifi.Check(link, around);
        Assert.Equal(WifiCheckState.Problem, checks[0].State);
        var band = checks.Single(c => c.Id == "band");
        Assert.Contains("Casa on 5 GHz, here at 61% signal", band.Text);
        var crowd = checks.Single(c => c.Id == "crowding");
        Assert.Equal("Crowded channel (4 other networks)", crowd.Title);
        Assert.Contains("Channel 11 is the quietest", crowd.Text);
        Assert.Equal(WifiCheckState.Good, checks.Single(c => c.Id == "signal").State);

        Assert.Equal("Nearby networks not checked", Wifi.Check(link, null).Single(c => c.Id == "crowding").Title);
    }
}
