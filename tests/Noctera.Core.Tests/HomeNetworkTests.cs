using Noctera.Core.Network;
using Xunit;

namespace Noctera.Core.Tests;

public class HomeNetworkTests
{
    [Theory]
    [InlineData(2, "A+")]
    [InlineData(20, "A")]
    [InlineData(45, "B")]
    [InlineData(150, "C")]
    [InlineData(300, "D")]
    [InlineData(900, "F")]
    public void Grades_follow_the_delay_added_under_load(double added, string grade) => Assert.Equal(grade, HomeNetwork.Grade(added));

    [Fact]
    public void Reads_the_router_from_its_upnp_description()
    {
        const string xml = """
            <?xml version="1.0"?>
            <root xmlns="urn:schemas-upnp-org:device-1-0">
              <device>
                <deviceType>urn:schemas-upnp-org:device:InternetGatewayDevice:1</deviceType>
                <friendlyName>Archer AX55</friendlyName>
                <manufacturer>TP-Link</manufacturer>
                <modelName>Archer AX55</modelName>
                <modelNumber>1.0</modelNumber>
              </device>
            </root>
            """;
        var (maker, model) = HomeNetwork.ParseDescription(xml);
        Assert.Equal("TP-Link", maker);
        Assert.Equal("Archer AX55", model);
        var router = new RouterInfo("192.168.0.1", maker, model);
        Assert.Equal("TP-Link Archer AX55", router.Name);
        Assert.Equal("TP-Link", HomeNetwork.GuideFor(router)!.Brand);
        Assert.Equal("http://192.168.0.1/", router.AdminUrl);
    }

    [Fact]
    public void Model_names_that_carry_the_brand_are_not_doubled_and_mesh_wins_over_its_maker()
    {
        Assert.Equal("NETGEAR Nighthawk R7000", new RouterInfo("x", "NETGEAR", "NETGEAR Nighthawk R7000").Name);
        Assert.Equal("Your router", new RouterInfo("x", null, null).Name);
        Assert.Equal("TP-Link Deco", HomeNetwork.GuideFor(new RouterInfo("x", "TP-Link", "Deco X20"))!.Brand);
        Assert.Equal("Netgear Orbi", HomeNetwork.GuideFor(new RouterInfo("x", "NETGEAR", "Orbi RBR750"))!.Brand);
        Assert.Null(HomeNetwork.GuideFor(new RouterInfo("x", "Acme", "Fast Router")));
        Assert.Equal("FRITZ!Box", HomeNetwork.BrandInTitle("<html><head><title>FRITZ!Box</title></head></html>"));
        Assert.Null(HomeNetwork.BrandInTitle("<title>Login</title>"));
    }

    [Fact]
    public void A_laggy_crowded_tp_link_gets_qos_and_a_channel_with_its_menus()
    {
        var link = new WifiLink("Casa", 2437, 58, 144, 130, "Wi-Fi 6");
        WifiNeighbour[] around =
        [
            new("Casa", 2437, 58), new("Casa", 5180, 47),
            new("A", 2437, 66), new("B", 2442, 51), new("C", 2432, 44), new("D", 2437, 38), new("E", 2412, 31),
        ];
        var steps = HomeNetwork.Steps(new(new RouterInfo("192.168.1.1", "TP-Link", "Archer AX55"), new BusyTest(14, 182, 96, 312, 38), 14, link, around));
        var qos = Assert.Single(steps, s => s.Id == "qos");
        Assert.Equal(WifiCheckState.Problem, qos.State);
        Assert.Contains("Advanced › QoS", qos.Text);
        Assert.Contains("281 Mbps down and 34 Mbps up", qos.Text);
        var channel = Assert.Single(steps, s => s.Id == "channel");
        Assert.Equal("Set the 2.4 GHz channel to 11", channel.Title);
        Assert.Contains("Advanced › Wireless › Wireless Settings", channel.Text);
        Assert.DoesNotContain(steps, s => s.Id == "five"); // the router already has 5 GHz
        Assert.Equal("firmware", steps[^1].Id);
    }

    [Fact]
    public void Provider_boxes_and_app_routers_get_advice_they_can_follow()
    {
        var busy = new BusyTest(20, 320, 40, 90, 10);
        var isp = HomeNetwork.Steps(new(new RouterInfo("192.168.1.254", "Huawei", "HG8145V5"), busy, 6, null, null));
        Assert.Contains("rarely have a setting", Assert.Single(isp, s => s.Id == "qos").Text);
        Assert.Equal("Router updates come from your provider", Assert.Single(isp, s => s.Id == "firmware").Title);

        var link = new WifiLink("Home", 5180, 70, 866, 866, "Wi-Fi 6");
        WifiNeighbour[] around = [new("Home", 5180, 70), new("A", 5180, 60), new("B", 5200, 50), new("C", 5220, 45), new("D", 5240, 40), new("E", 5745, 30)];
        var eero = HomeNetwork.Steps(new(new RouterInfo("192.168.4.1", "eero", "eero Pro 6"), null, 4, link, around));
        var channel = Assert.Single(eero, s => s.Id == "channel");
        Assert.Contains("restart it from the eero app", channel.Text);
        Assert.Contains("channel 149", channel.Text);
    }

    [Fact]
    public void A_healthy_network_says_so()
    {
        var steps = HomeNetwork.Steps(new(new RouterInfo("10.0.0.1", "ASUS", "RT-AX86U"), new BusyTest(12, 25, 20, 500, 50), 9, null, null));
        Assert.Equal(["fine", "firmware"], steps.Select(s => s.Id));
        Assert.Contains("Grade A", steps[0].Text);
        Assert.All(steps, s => Assert.Equal(WifiCheckState.Good, s.State));
    }

    [Fact]
    public void Prefers_channels_without_radar_pauses()
    {
        WifiNeighbour[] around = [new("A", 5180, 60), new("B", 5745, 20), new("C", 5260, 5)];
        Assert.Equal(149, HomeNetwork.Quietest5(around, "mine"));
    }

    [Fact]
    public void Finds_the_brand_in_a_login_pages_headers_certificate_or_body()
    {
        Assert.Equal("TP-Link", HomeNetwork.BrandIn("<title>Login</title>", ["CN=tplinkwifi.net, O=TP-Link"]).Maker);
        Assert.Equal("Huawei", HomeNetwork.BrandIn("<title>Login</title>", ["Basic realm=\"HUAWEI HG8145V5\""]).Maker);
        Assert.Equal("ASUS", HomeNetwork.BrandIn("<html><script src=\"/js/asus.js\"></script></html>", []).Maker);
        Assert.Equal("NETGEAR Router R7000", HomeNetwork.BrandIn("<title>NETGEAR Router R7000</title>", []).Maker);
        // Words that only contain a brand don't count.
        Assert.Null(HomeNetwork.BrandIn("<style>a{text-decoration:none}</style><p>Grandeco Teendance</p>", ["nginx"]).Maker);
    }

    [Fact]
    public void Spectrum_gets_steps_its_routers_can_do()
    {
        Assert.Equal("Spectrum", HomeNetwork.BrandIn("<title>Spectrum</title>", []).Maker);
        Assert.Equal("Spectrum", HomeNetwork.GuideFor(new RouterInfo("192.168.1.1", "Askey", "SAX1V1K"))!.Brand);
        var link = new WifiLink("Wifi", 2437, 58, 144, 130, "Wi-Fi 6");
        WifiNeighbour[] around = [new("Wifi", 2437, 58), new("A", 2437, 66), new("B", 2442, 51), new("C", 2432, 44), new("D", 2437, 38)];
        var steps = HomeNetwork.Steps(new(new RouterInfo("192.168.1.1", "Spectrum", null), new BusyTest(13, 48, 83, 458, 25), 6, link, around));
        Assert.Contains("rarely have a setting", Assert.Single(steps, s => s.Id == "qos").Text);
        Assert.Contains("restart it from the My Spectrum app", Assert.Single(steps, s => s.Id == "channel").Text);
        Assert.Equal("Router updates come from your provider", Assert.Single(steps, s => s.Id == "firmware").Title);
    }
}
