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
    public void Balanced_takes_only_what_the_PC_finds_heavy()
    {
        Assert.Empty(RobloxBoost.Flags(RobloxBoostLevel.Balanced, Pc(4)));
        var weak = RobloxBoost.Flags(RobloxBoostLevel.Balanced, Pc(1, threads: 4)).Select(f => f.Name).ToList();
        Assert.Contains("DFIntTextureQualityOverride", weak);
        Assert.Contains("FIntDebugForceMSAASamples", weak);
        Assert.Contains("FIntFRMMaxGrassDistance", weak);
        Assert.DoesNotContain("DFIntDebugFRMQualityLevelOverride", weak);   // only Max FPS changes the looks that much
        Assert.True(RobloxBoost.Helps(Pc(1)));
        Assert.False(RobloxBoost.Helps(Pc(4)));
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
        var (changes, off) = RobloxBoost.Plan(withMine.ToJsonString(), RobloxBoostLevel.Off, Pc(1));
        var json = JsonNode.Parse(off)!.AsObject();
        Assert.Single(json);
        Assert.Equal("False", json["FFlagHandleAltEnterFullscreenManually"]!.ToString());
        Assert.Contains(changes, c => c.Setting == "Lighting and effects" && c.After == "Roblox's choice");
    }

    [Fact]
    public void A_fresh_version_folder_is_noticed_and_bad_json_is_refused()
    {
        Assert.False(RobloxBoost.Carries(null, RobloxBoostLevel.Balanced, Pc(1)));
        Assert.True(RobloxBoost.Carries(null, RobloxBoostLevel.Off, Pc(1)));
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
