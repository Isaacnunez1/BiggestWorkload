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

    // The home PC: an RTX 3070 on a 1080p 180 Hz screen rates top tier.
    private static GamingPower Home => GamingPower.Of(Pc("NVIDIA GeForce RTX 3070", 1920, 1080, 180, threads: 16, gb: 32));
    private static GamingPower Laptop => GamingPower.Of(Pc("Intel(R) UHD Graphics 620", 1366, 768, 60, threads: 4, gb: 8, discrete: false));

    private const string MinecraftFile = "version:3955\nautoJump:false\nrenderDistance:12\nsimulationDistance:12\ngraphicsMode:1\nao:true\nmaxFps:120\nfov:0.0\nkey_key.jump:key.keyboard.space\n";

    [Fact]
    public void Minecraft_gets_distance_and_frames_for_the_pc_and_nothing_else_changes()
    {
        var plan = new MinecraftProfile().Plan("options.txt", MinecraftFile, Home);
        Assert.Equal("version:3955\nautoJump:false\nrenderDistance:16\nsimulationDistance:12\ngraphicsMode:2\nao:true\nmaxFps:180\nfov:0.0\nkey_key.jump:key.keyboard.space\n", plan.NewContent);
        Assert.Equal("Fabulous!", plan.Settings.Single(c => c.Setting == "Graphics").After);
        Assert.Equal("12 chunks", plan.Settings[0].Before);

        var light = new MinecraftProfile().Plan("options.txt", MinecraftFile, Laptop);
        Assert.Contains("renderDistance:4\n", light.NewContent);       // basic graphics, 4 threads, 8 GB
        Assert.Contains("graphicsMode:0\n", light.NewContent);
        Assert.Contains("ao:false\n", light.NewContent);
        Assert.Contains("maxFps:60\n", light.NewContent);
    }

    [Fact]
    public void Minecraft_frame_cap_rounds_up_to_the_sliders_steps_and_newer_files_keep_their_style()
    {
        var plan = new MinecraftProfile().Plan("options.txt", "renderDistance:8\r\ngraphicsMode:\"fancy\"\r\nmaxFps:260\r\n",
            GamingPower.Of(Pc("NVIDIA GeForce RTX 4090", hz: 75)));
        Assert.Equal("renderDistance:16\r\ngraphicsMode:\"fabulous\"\r\nmaxFps:80\r\n", plan.NewContent);
        Assert.Equal("Unlimited", plan.Settings.Single(c => c.Setting == "Max Framerate").Before);
    }

    private const string FortniteFile = "[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ViewDistanceQuality=1\r\nsg.ShadowQuality=1\r\nsg.GlobalIlluminationQuality=1\r\nsg.TextureQuality=1\r\nsg.EffectsQuality=1\r\n\r\n[/Script/FortniteGame.FortGameUserSettings]\r\nFrameRateLimit=0.000000\r\nbUseVSync=False\r\n";

    [Fact]
    public void Fortnite_top_tier_gets_epic_and_a_limit_at_the_refresh_rate()
    {
        var plan = new FortniteProfile().Plan("GameUserSettings.ini", FortniteFile, Home);
        Assert.Equal(FortniteFile.Replace("Quality=1\r", "Quality=3\r").Replace("FrameRateLimit=0.000000", "FrameRateLimit=180.000000"), plan.NewContent);
        Assert.Contains("sg.ResolutionQuality=100.000000", plan.NewContent);
        Assert.Equal("Unlimited", plan.Settings.Last().Before);
        Assert.Equal(5, plan.Settings.Count(c => c.After == "Epic"));   // only the groups the file has
    }

    [Fact]
    public void Fortnite_mid_range_keeps_lighting_lower_and_textures_higher()
    {
        var pc = GamingPower.Of(Pc("NVIDIA GeForce RTX 3060", hz: 144));   // 1440p: high
        Assert.Equal(3, pc.Tier);
        var plan = new FortniteProfile().Plan("x.ini", FortniteFile, pc);
        Assert.Contains("sg.ShadowQuality=1\r\n", plan.NewContent);
        Assert.Contains("sg.GlobalIlluminationQuality=1\r\n", plan.NewContent);
        Assert.Contains("sg.TextureQuality=3\r\n", plan.NewContent);
        Assert.Contains("sg.EffectsQuality=2\r\n", plan.NewContent);
        Assert.Contains("FrameRateLimit=144.000000", plan.NewContent);
    }

    private const string Cs2File = "\"video.cfg\"\n{\n\t\"Version\"\t\t\"16\"\n\t\"setting.defaultres\"\t\t\"1920\"\n\t\"setting.msaa_samples\"\t\t\"4\"\n\t\"setting.videocfg_shadow_quality\"\t\t\"0\"\n\t\"setting.videocfg_texture_detail\"\t\t\"1\"\n\t\"setting.videocfg_hdr_detail\"\t\t\"3\"\n\t\"setting.r_texturefilteringquality\"\t\t\"1\"\n}\n";

    [Fact]
    public void Counter_strike_uses_valves_preset_for_the_pc()
    {
        var plan = new CounterStrikeProfile().Plan("cs2_video.txt", Cs2File, Home);
        Assert.Equal(3, CounterStrikeProfile.PresetFor(Home));
        Assert.Contains("\"setting.msaa_samples\"\t\t\"8\"", plan.NewContent);
        Assert.Contains("\"setting.videocfg_shadow_quality\"\t\t\"3\"", plan.NewContent);
        Assert.Contains("\"setting.videocfg_texture_detail\"\t\t\"2\"", plan.NewContent);
        Assert.Contains("\"setting.videocfg_hdr_detail\"\t\t\"-1\"", plan.NewContent);
        Assert.Contains("\"setting.r_texturefilteringquality\"\t\t\"5\"", plan.NewContent);
        Assert.Contains("\"setting.defaultres\"\t\t\"1920\"", plan.NewContent);
        Assert.DoesNotContain("parallax", plan.NewContent);      // settings the file lacks are not added
        Assert.Equal("16x anisotropic", plan.Settings.Single(c => c.Setting == "Texture Filtering").After);

        Assert.Equal(0, CounterStrikeProfile.PresetFor(Laptop));
    }

    [Fact]
    public void Counter_strike_settings_of_the_last_steam_account_played_are_used()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-steam-" + Guid.NewGuid().ToString("N"));
        try
        {
            string Make(string account, DateTime when)
            {
                var file = Path.Combine(root, "userdata", account, "730", "local", "cfg", "cs2_video.txt");
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, Cs2File);
                File.SetLastWriteTimeUtc(file, when);
                return file;
            }
            Make("111", DateTime.UtcNow.AddDays(-30));
            var recent = Make("222", DateTime.UtcNow);
            Directory.CreateDirectory(Path.Combine(root, "userdata", "333"));
            Assert.Equal(recent, new CounterStrikeProfile().FindFile(new GamePlaces(root, root, root, root)));
            Assert.Null(new CounterStrikeProfile().FindFile(new GamePlaces(root, root, root)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void A_file_that_is_not_the_games_is_refused()
    {
        Assert.Throws<FormatException>(() => new FortniteProfile().Plan("x", "hello", Home));
        Assert.Throws<FormatException>(() => new MinecraftProfile().Plan("x", "hello", Home));
        Assert.Throws<FormatException>(() => new CounterStrikeProfile().Plan("x", "hello", Home));
    }

    [Fact]
    public void Older_minecraft_as_on_lunar_client_1_8_gets_fancy_and_smooth_lighting()
    {
        const string old = "version:1343\ninvertYMouse:false\nrenderDistance:8\nfancyGraphics:false\nao:0\nmaxFps:260\n";
        var plan = new MinecraftProfile().Plan("options.txt", old, Home);
        Assert.Equal("version:1343\ninvertYMouse:false\nrenderDistance:16\nfancyGraphics:true\nao:2\nmaxFps:180\n", plan.NewContent);
    }

    [Fact]
    public void Automatic_matching_happens_once_per_pc_and_keeps_the_persons_own_changes()
    {
        var plan = new RobloxProfile().Plan("x.xml", RobloxFile, Home);
        var state = new GameAutoState();
        Assert.True(state.ShouldMatch("roblox", Home, plan));

        state = state.With("roblox", Home);
        Assert.False(state.ShouldMatch("roblox", Home, plan));          // changed back in the game: left alone

        var newScreen = GamingPower.Of(Pc("NVIDIA GeForce RTX 3070", 1920, 1080, 240, threads: 16, gb: 32));
        Assert.True(state.ShouldMatch("roblox", newScreen, plan));      // a new screen: worth matching again
        Assert.False((state with { Enabled = false }).ShouldMatch("fortnite", Home, plan));
    }

    [Fact]
    public void Automatic_matching_state_survives_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-auto-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new GameAutoStore(file).Save(new GameAutoState().With("cs2", Home));
            var loaded = new GameAutoStore(file).Load();
            Assert.True(loaded.Enabled);
            Assert.Equal(Home.Signature, loaded.Matched["cs2"]);
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void Marvel_rivals_and_palworld_use_the_unreal_settings_file()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-ue-" + Guid.NewGuid().ToString("N"));
        try
        {
            var file = Path.Combine(root, "Marvel", "Saved", "Config", "Windows", "GameUserSettings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, FortniteFile);
            Assert.Equal(file, new MarvelRivalsProfile().FindFile(new GamePlaces(root, root, root)));
            Assert.Null(new PalworldProfile().FindFile(new GamePlaces(root, root, root)));
            var plan = new MarvelRivalsProfile().Plan(file, FortniteFile, Home);
            Assert.Contains("FrameRateLimit=180.000000", plan.NewContent);
            Assert.Contains("Marvel Rivals", new MarvelRivalsProfile().Note);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Unreal_games_are_found_whatever_their_config_folder_is_called()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-ue-" + Guid.NewGuid().ToString("N"));
        try
        {
            var places = new GamePlaces(root, root, root);
            // PUBG is listed under WindowsNoEditor; a newer build writes WindowsClient.
            var file = Path.Combine(root, "TslGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, FortniteFile);
            Assert.Equal(file, new PubgProfile().FindFile(places));
            Assert.Null(new SatisfactoryProfile().FindFile(places));

            // Both present: the one written last is in use.
            var old = Path.Combine(root, "TslGame", "Saved", "Config", "WindowsNoEditor", "GameUserSettings.ini");
            Directory.CreateDirectory(Path.GetDirectoryName(old)!);
            File.WriteAllText(old, FortniteFile);
            File.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-30));
            Assert.Equal(file, new PubgProfile().FindFile(places));

            Assert.Contains("PUBG", new PubgProfile().Plan(file, FortniteFile, Home).Settings.First(s => s.Setting == "Shadows").Why
                + new PubgProfile().Note);
        }
        finally { Directory.Delete(root, true); }
    }
}
