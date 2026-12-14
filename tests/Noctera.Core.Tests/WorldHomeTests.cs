using Noctera.Core.Recap;
using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class WorldHomeTests
{
    [Theory]
    [InlineData("game-mode-off", true, true)]
    [InlineData("game-mode-off", false, false)]
    [InlineData("low-memory-for-3d", false, true)]
    [InlineData("low-memory-for-3d", true, false)]
    [InlineData("ddr5-default-speed", true, true)]
    [InlineData("ddr5-default-speed", false, true)]
    public void Each_world_shows_its_own_fixes_and_the_shared_ones(string rule, bool gaming, bool shown) =>
        Assert.Equal(shown, WorldHome.Belongs(rule, gaming));

    private static GameSession S(string game, int day, double? fps) => new()
    {
        Game = game,
        Started = new DateTimeOffset(2026, 12, day, 20, 0, 0, TimeSpan.Zero),
        Ended = new DateTimeOffset(2026, 12, day, 21, 0, 0, TimeSpan.Zero),
        Frames = fps is { } f ? new FrameStats(f, f * 0.7, 0, 1000, 60) : null,
    };

    [Fact]
    public void The_last_game_and_the_biggest_frame_rate_gain()
    {
        var sessions = new[] { S("Roblox", 1, 118), S("Fortnite", 2, 142), S("Roblox", 5, 161), S("Fortnite", 6, 150), S("Minecraft", 7, null) };
        Assert.Equal("Minecraft", WorldHome.LastGame(sessions)!.Game);
        var gain = WorldHome.FpsGain(sessions);
        Assert.Equal(("Roblox", 118.0, 161.0), gain);
        Assert.Null(WorldHome.FpsGain([S("Roblox", 1, 120)]));
        Assert.Null(WorldHome.FpsGain([S("Roblox", 1, 120), S("Roblox", 2, 110)]));
    }
}
