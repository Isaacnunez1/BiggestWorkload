using Noctera.Core.Games;
using Noctera.Core.Hardware;
using Xunit;

namespace Noctera.Core.Tests;

public class GameTests
{
    private static HardwareProfile Pc(string gpu, int width = 2560, int height = 1440, int hz = 75, int threads = 32, long gb = 64, bool discrete = true) => new()
    {
        System = new SystemInfo(),
        Cpu = new CpuInfo { Name = "CPU", Cores = threads / 2, Threads = threads },
        Gpus = [new GpuInfo { Name = gpu, Vendor = gpu.Contains("NVIDIA") ? GpuVendor.Nvidia : gpu.Contains("AMD") ? GpuVendor.Amd : GpuVendor.Intel, IsDiscrete = discrete }],
        Memory = new MemoryInfo { TotalBytes = gb * 1024 * 1024 * 1024 },
        Drives = [],
        Displays = [new DisplayInfo { IsPrimary = true, Width = width, Height = height, CurrentHz = hz, MaxHz = hz }],
    };

    [Theory]
    [InlineData("NVIDIA GeForce RTX 4090", true, 5)]
    [InlineData("NVIDIA GeForce RTX 3060", true, 3)]
    [InlineData("NVIDIA GeForce RTX 4060 Laptop GPU", true, 2)]
    [InlineData("NVIDIA GeForce GTX 1060 6GB", true, 2)]
    [InlineData("AMD Radeon RX 7900 XTX", true, 5)]
    [InlineData("AMD Radeon RX 9070 XT", true, 4)]
    [InlineData("AMD Radeon RX 580 Series", true, 1)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", true, 3)]
    [InlineData("Intel(R) UHD Graphics 770", false, 0)]
    public void Graphics_cards_are_rated(string name, bool discrete, int tier) =>
        Assert.Equal(tier, GamingPower.GpuTier(name, discrete));

    [Fact]
    public void The_screen_and_memory_move_the_rating()
    {
        Assert.Equal(5, GamingPower.Of(Pc("NVIDIA GeForce RTX 4090")).Tier);
        Assert.Equal(4, GamingPower.Of(Pc("NVIDIA GeForce RTX 4090", 3840, 2160)).Tier);
        Assert.Equal(4, GamingPower.Of(Pc("NVIDIA GeForce RTX 3060", 1920, 1080)).Tier);
        Assert.Equal(2, GamingPower.Of(Pc("NVIDIA GeForce RTX 3060", gb: 8)).Tier);
        var p = GamingPower.Of(Pc("NVIDIA GeForce RTX 4090"));
        Assert.True(p.HasDlss);
        Assert.Equal(75, p.TargetFps);
    }

    private const string RobloxFile = """
        <?xml version="1.0" encoding="utf-8"?>
        <roblox xmlns:xmime="http://www.w3.org/2005/05/xmlmime" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="http://www.roblox.com/roblox.xsd" version="4">
        	<External>null</External>
        	<Item class="UserGameSettings" referent="RBX1A2B">
        		<Properties>
        			<int name="FramerateCap">-1</int>
        			<int name="GraphicsQualityLevel">8</int>
        			<float name="MasterVolume">0.7</float>
        			<token name="SavedQualityLevel">0</token>
        		</Properties>
        	</Item>
        </roblox>
        """;

    [Fact]
    public void Roblox_gets_full_quality_and_a_cap_at_the_screen_s_refresh_rate()
    {
        var plan = new RobloxProfile().Plan("x.xml", RobloxFile, GamingPower.Of(Pc("NVIDIA GeForce RTX 4090")));
        Assert.Equal(("Automatic", "10"), (plan.Settings[0].Before, plan.Settings[0].After));
        Assert.Equal(("Default (60)", "75"), (plan.Settings[1].Before, plan.Settings[1].After));
        Assert.Contains("""<token name="SavedQualityLevel">10</token>""", plan.NewContent);
        Assert.Contains("""<int name="FramerateCap">75</int>""", plan.NewContent);
        Assert.Contains("""<float name="MasterVolume">0.7</float>""", plan.NewContent);   // the rest is untouched
        Assert.Contains("""xsi:noNamespaceSchemaLocation="http://www.roblox.com/roblox.xsd" """.Trim(), plan.NewContent);
        Assert.StartsWith("<?xml", plan.NewContent);
    }

    [Fact]
    public void A_light_pc_gets_a_level_it_can_hold()
    {
        var plan = new RobloxProfile().Plan("x.xml", RobloxFile, GamingPower.Of(Pc("Intel(R) UHD Graphics 620", 1366, 768, 60, threads: 4, gb: 8, discrete: false)));
        Assert.Equal("2", plan.Settings[0].After);
        Assert.Equal("60", plan.Settings[1].After);
    }

    [Fact]
    public void The_newest_roblox_settings_file_is_the_one_used()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-roblox-" + Guid.NewGuid().ToString("N"));
        var folder = Path.Combine(root, "Roblox");
        Directory.CreateDirectory(folder);
        try
        {
            File.WriteAllText(Path.Combine(folder, "GlobalBasicSettings_9.xml"), "");
            File.WriteAllText(Path.Combine(folder, "GlobalBasicSettings_13.xml"), "");
            Assert.EndsWith("GlobalBasicSettings_13.xml", new RobloxProfile().FindFile(new GamePlaces(root, root, root)));
        }
        finally { Directory.Delete(root, true); }
    }
}
