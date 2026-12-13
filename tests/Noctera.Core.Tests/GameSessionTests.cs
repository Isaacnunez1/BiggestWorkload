using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class GameSessionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);

    private static HeatReading R(double gpuUse, double temp, double thread, GpuLimit limits = GpuLimit.PowerCap, bool cpuHot = false) =>
        new(DateTime.Now, 100, 120, 3000, cpuHot, new GpuReading(temp, 1900, 2100, 200, 220, gpuUse, 50, limits), thread);

    [Fact]
    public void A_session_sums_up_load_and_heat_and_says_what_set_the_pace()
    {
        var rec = new GameSessionRecorder("Roblox", T0);
        rec.Add(R(95, 66, 30));
        rec.Add(R(97, 70, 35));
        rec.Add(R(99, 72, 40));
        var s = rec.Finish(T0.AddMinutes(45));
        Assert.Equal(TimeSpan.FromMinutes(45), s.Length);
        Assert.Equal(97, s.GpuUseAvg);
        Assert.Equal(72, s.GpuTempPeak);
        Assert.Equal(35, s.BusiestThreadAvg);
        Assert.Equal(40, s.BusiestThreadPeak);
        Assert.Equal(GameRating.GpuMaxed, s.Rating);
        Assert.Equal("Working at full power", s.Headline);
    }

    [Theory]
    [InlineData(55, 92, false, false, GameRating.CpuLimited)]
    [InlineData(45, 30, false, false, GameRating.Headroom)]
    [InlineData(80, 50, false, false, GameRating.Balanced)]
    [InlineData(98, 30, true, false, GameRating.TooHot)]
    [InlineData(60, 99, false, true, GameRating.TooHot)]
    public void Ratings(double gpu, double thread, bool gpuHot, bool cpuHot, GameRating expected)
    {
        var rec = new GameSessionRecorder("CS2", T0);
        for (var i = 0; i < 5; i++) rec.Add(R(gpu, 70, thread, gpuHot ? GpuLimit.Thermal : GpuLimit.None, cpuHot));
        var s = rec.Finish(T0.AddMinutes(10));
        Assert.Equal(expected, s.Rating);
        Assert.False(string.IsNullOrWhiteSpace(s.Explanation));
    }

    [Fact]
    public void Older_reports_with_the_boost_inflated_processor_figure_are_never_blamed_on_the_processor()
    {
        // As saved before the fix: processor "100%" all session, graphics card idling at 35%.
        var old = new GameSession { Game = "Roblox", Started = T0, Ended = T0.AddHours(1), Readings = 900, GpuUseAvg = 35, GpuUsePeak = 83, CpuUseAvg = 100, CpuUsePeak = 100 };
        Assert.Equal(GameRating.Headroom, old.Rating);
    }

    [Fact]
    public void Sessions_are_kept_newest_first()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-sessions-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GameSessionStore(file);
            store.Add(new GameSession { Game = "A", Started = T0 });
            store.Add(new GameSession { Game = "B", Started = T0.AddHours(1) });
            Assert.Equal(["B", "A"], store.Load().Select(s => s.Game));
        }
        finally { File.Delete(file); }
    }
}
