using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class FpsHistoryTests
{
    private static readonly DateTimeOffset Day0 = new(2026, 11, 1, 20, 0, 0, TimeSpan.Zero);

    private static List<FpsPoint> Sessions(params double[] fps) =>
        fps.Select((f, i) => new FpsPoint("Fortnite", Day0.AddDays(i), f, f * 0.7, 30)).ToList();

    [Fact]
    public void Settings_change_shows_the_difference_on_either_side()
    {
        var points = Sessions(96, 98, 94, 97, 140, 142, 138);
        var trend = FpsTrend.Of(points, [new FpsMarker(Day0.AddDays(3.5), "Game settings matched it")]);
        Assert.Equal(7, trend.Sessions);
        Assert.Equal(142, trend.Best);
        Assert.Equal("Since Game settings matched it on 5 November: 45% more frames a second.", trend.SinceChange);
        Assert.Contains("faster than the ones before", trend.Summary);
    }

    [Fact]
    public void Small_wobbles_read_as_steady_and_few_sessions_say_so()
    {
        Assert.StartsWith("Steady", FpsTrend.Of(Sessions(150, 155, 148, 152, 149, 151), []).Summary);
        Assert.Equal("2 sessions so far. A few more and the trend shows.", FpsTrend.Of(Sessions(150, 155), []).Summary);
        Assert.Null(FpsTrend.Of(Sessions(150, 155), [new FpsMarker(Day0.AddDays(-1), "x")]).SinceChange);
    }

    [Fact]
    public void Store_keeps_measured_sessions_once()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-fps-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new FpsHistoryStore(file);
            var measured = new GameSession { Game = "Roblox", Started = Day0, Ended = Day0.AddMinutes(40), Frames = new FrameStats(170, 130, 0, 1000, 2400) };
            var unmeasured = new GameSession { Game = "Roblox", Started = Day0.AddDays(1), Ended = Day0.AddDays(1).AddMinutes(40) };
            store.Add([measured, unmeasured]);
            store.Add([measured]);
            var p = Assert.Single(store.Load());
            Assert.Equal(170, p.AvgFps);
            Assert.Equal(40, p.Minutes);
        }
        finally { File.Delete(file); }
    }
}
