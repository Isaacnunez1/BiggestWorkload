using System.Text.Json.Nodes;
using Noctera.Core.Games;
using Xunit;

namespace Noctera.Core.Tests;

public class RobloxBoostTests
{
    private static GamingPower Pc(int tier, int threads = 16, double ram = 32) =>
        new(tier, "Test GPU", false, 1920, 1080, 144, threads, ram, "");

    [Fact]
    public void Every_flag_Noctera_can_write_is_on_Roblox_allowlist()
    {
        foreach (var level in Enum.GetValues<RobloxBoostLevel>())
            foreach (var pc in new[] { Pc(0, 4, 4), Pc(5) })
                Assert.All(RobloxBoost.Flags(level, pc), f => Assert.Contains(f.Name, RobloxBoost.Allowlist));
        Assert.All(RobloxBoost.Managed, n => Assert.Contains(n, RobloxBoost.Allowlist));
        Assert.Equal(18, RobloxBoost.Allowlist.Count);
    }

    [Fact]
    public void Each_level_is_a_real_step_on_any_PC()
    {
        Assert.Empty(RobloxBoost.Flags(RobloxBoostLevel.Optimal, Pc(1)));
        foreach (var pc in new[] { Pc(5), Pc(1, threads: 4, ram: 6) })
        {
            var balanced = RobloxBoost.Flags(RobloxBoostLevel.Balanced, pc).Select(f => f.Name).ToList();
            Assert.Contains("FIntDebugForceMSAASamples", balanced);
            Assert.Contains("FIntFRMMaxGrassDistance", balanced);
            Assert.DoesNotContain("DFIntDebugFRMQualityLevelOverride", balanced);   // only Max FPS changes the looks that much
            Assert.True(RobloxBoost.Flags(RobloxBoostLevel.MaxFps, pc).Count > balanced.Count);
        }
        // Textures: medium on a strong card, low on a weak one, lowest at Max FPS.
        string Tex(RobloxBoostLevel l, GamingPower pc) => RobloxBoost.Flags(l, pc).First(f => f.Name == "DFIntTextureQualityOverride").Value;
        Assert.Equal("2", Tex(RobloxBoostLevel.Balanced, Pc(5)));
        Assert.Equal("1", Tex(RobloxBoostLevel.Balanced, Pc(1)));
        Assert.Equal("0", Tex(RobloxBoostLevel.MaxFps, Pc(5)));
        Assert.True(RobloxBoost.Helps(Pc(1)));
        Assert.False(RobloxBoost.Helps(Pc(4)));
    }

    [Fact]
    public void Graphics_quality_follows_the_level()
    {
        Assert.Equal(10, RobloxProfile.QualityFor(Pc(4)));
        Assert.Equal(8, RobloxProfile.QualityFor(Pc(4), RobloxBoostLevel.Balanced));
        Assert.Equal(1, RobloxProfile.QualityFor(Pc(4), RobloxBoostLevel.MaxFps));
        Assert.Equal(1, RobloxProfile.QualityFor(Pc(0, threads: 4, ram: 4), RobloxBoostLevel.Balanced));   // never below 1
        var level = RobloxBoostLevel.Balanced;
        var profile = new RobloxProfile(() => level);
        var xml = "<roblox><Item><Properties><token name=\"SavedQualityLevel\">0</token><int name=\"FramerateCap\">-1</int></Properties></Item></roblox>";
        Assert.Equal("8", profile.Plan("f", xml, Pc(4)).Settings.First(s => s.Setting == "Graphics Quality").After);
        Assert.Equal("10", profile.PlanFor("f", xml, Pc(4), RobloxBoostLevel.Optimal).Settings.First(s => s.Setting == "Graphics Quality").After);
    }

    [Fact]
    public void Other_flags_in_the_file_are_kept()
    {
        var before = """{ "FFlagSomethingElse": "True", "FIntDebugForceMSAASamples": "4" }""";
        var (changes, text) = RobloxBoost.Plan(before, RobloxBoostLevel.MaxFps, Pc(4));
        var json = JsonNode.Parse(text)!.AsObject();
        Assert.Equal("True", json["FFlagSomethingElse"]!.ToString());
        Assert.Equal("1", json["FIntDebugForceMSAASamples"]!.ToString());
        Assert.Equal("0", json["DFIntCSGLevelOfDetailSwitchingDistanceL34"]!.ToString());
        Assert.Contains(changes, c => c.Setting == "Anti-aliasing" && c.Before == "4" && c.After == "Off");
        Assert.True(RobloxBoost.Carries(text, RobloxBoostLevel.MaxFps, Pc(4)));
    }

    [Fact]
    public void Turning_it_off_takes_back_only_Nocteras_flags()
    {
        var (_, on) = RobloxBoost.Plan(null, RobloxBoostLevel.MaxFps, Pc(1));
        var withMine = JsonNode.Parse(on)!.AsObject();
        withMine["FFlagHandleAltEnterFullscreenManually"] = "False";   // set by the person, not Noctera
        var (changes, off) = RobloxBoost.Plan(withMine.ToJsonString(), RobloxBoostLevel.Optimal, Pc(1));
        var json = JsonNode.Parse(off)!.AsObject();
        Assert.Single(json);
        Assert.Equal("False", json["FFlagHandleAltEnterFullscreenManually"]!.ToString());
        Assert.Contains(changes, c => c.Setting == "Lighting and effects" && c.After == "Roblox's choice");
    }

    [Fact]
    public void A_fresh_version_folder_is_noticed_and_bad_json_is_refused()
    {
        Assert.False(RobloxBoost.Carries(null, RobloxBoostLevel.Balanced, Pc(1)));
        Assert.True(RobloxBoost.Carries(null, RobloxBoostLevel.Optimal, Pc(1)));
        Assert.Throws<FormatException>(() => RobloxBoost.Plan("{ not json", RobloxBoostLevel.Balanced, Pc(1)));
    }

    [Fact]
    public void Targets_are_the_newest_player_folder_and_each_launcher()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-rbx-" + Guid.NewGuid().ToString("N"));
        try
        {
            var old = Directory.CreateDirectory(Path.Combine(root, "Roblox", "Versions", "version-old")).FullName;
            var studio = Directory.CreateDirectory(Path.Combine(root, "Roblox", "Versions", "version-studio")).FullName;
            var neu = Directory.CreateDirectory(Path.Combine(root, "Roblox", "Versions", "version-new")).FullName;
            File.WriteAllText(Path.Combine(old, "RobloxPlayerBeta.exe"), "");
            File.WriteAllText(Path.Combine(neu, "RobloxPlayerBeta.exe"), "");
            File.WriteAllText(Path.Combine(studio, "RobloxStudioBeta.exe"), "");
            Directory.SetLastWriteTimeUtc(old, DateTime.UtcNow.AddDays(-3));
            Directory.SetLastWriteTimeUtc(studio, DateTime.UtcNow.AddDays(1));
            Directory.CreateDirectory(Path.Combine(root, "Bloxstrap", "Modifications"));

            var targets = RobloxBoost.Targets(new GamePlaces(root, root, root));
            Assert.Equal(2, targets.Count);
            Assert.Equal(Path.Combine(neu, "ClientSettings", "ClientAppSettings.json"), targets[0]);
            Assert.Equal("Bloxstrap", RobloxBoost.LauncherOf(targets[1]));
            Assert.Null(RobloxBoost.LauncherOf(targets[0]));
        }
        finally { Directory.Delete(root, true); }
    }
}
