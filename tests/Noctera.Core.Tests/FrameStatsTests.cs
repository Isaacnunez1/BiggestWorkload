using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class FrameStatsTests
{
    [Fact]
    public void A_steady_180_fps_session_is_smooth()
    {
        var b = new FrameStatsBuilder();
        for (var i = 0; i < 18_000; i++) b.Add(1000 / 180.0);
        var s = b.Build()!;
        Assert.InRange(s.AvgFps, 179, 181);
        Assert.InRange(s.LowFps, 175, 185);
        Assert.Equal(0, s.Stutters);
        Assert.Equal("Smooth", s.Smoothness);
    }

    [Fact]
    public void Slow_moments_set_the_1_percent_low_and_hitches_count_as_stutters()
    {
        var b = new FrameStatsBuilder();
        for (var i = 0; i < 10_000; i++)
        {
            b.Add(i % 50 == 0 ? 12.5 : 6.25);         // 2% of frames at 80 FPS, the rest at 160
            if (i % 2000 == 1000) b.Add(60);          // five visible hitches
        }
        var s = b.Build()!;
        Assert.InRange(s.LowFps, 78, 82);
        Assert.Equal(5, s.Stutters);
    }

    [Fact]
    public void Pauses_are_not_frames()
    {
        var b = new FrameStatsBuilder();
        for (var i = 0; i < 1000; i++) b.Add(10);
        b.Add(30_000);                                 // alt-tabbed for half a minute
        var s = b.Build()!;
        Assert.Equal(100, s.AvgFps);
        Assert.Equal(0, s.Stutters);
        Assert.Equal(10, s.Seconds);
    }

    [Fact]
    public void Too_few_frames_say_nothing()
    {
        var b = new FrameStatsBuilder();
        for (var i = 0; i < 50; i++) b.Add(16);
        Assert.Null(b.Build());
    }

    [Fact]
    public void PresentMon_csv_is_read_by_column_name_and_the_busiest_swap_chain_wins()
    {
        var r = new PresentMonReader();
        r.Line("Application,ProcessID,SwapChainAddress,PresentRuntime,SyncInterval,PresentFlags,AllowsTearing,PresentMode,TimeInSeconds,MsBetweenSimulationStart,MsBetweenPresents,MsBetweenDisplayChange");
        for (var i = 0; i < 600; i++) r.Line($"Game.exe,42,0x0000020A,DXGI,0,0,1,Hardware: Independent Flip,{i * 0.01:0.000},NA,10.000,10.000");
        for (var i = 0; i < 400; i++) r.Line($"Game.exe,42,0x0000099B,DXGI,0,0,0,Composed: Flip,{i * 0.05:0.000},NA,50.000,50.000");
        r.Line("Game.exe,42,0x0000020A,DXGI,0,0,1,Hardware: Independent Flip,9.0,NA,NA,NA");   // skipped, not a number
        var s = r.Build()!;
        Assert.Equal(100, s.AvgFps);
        Assert.Equal(600, s.Frames);
    }

    [Fact]
    public void A_choppy_measured_session_is_struggling_and_says_what_to_lower()
    {
        var s = new GameSession { Game = "Fortnite", GpuUseAvg = 98, Readings = 10, Frames = new FrameStats(38, 22, 3, 30_000, 800) };
        Assert.Equal(GameRating.Struggling, s.Rating);
        Assert.Contains("graphics card was the limit", s.Explanation);
    }
}

public class CurrentFpsTests
{
    [Xunit.Fact]
    public void Shows_the_recent_pace_not_the_session_average()
    {
        var b = new Noctera.Core.Sensors.FrameStatsBuilder();
        for (var i = 0; i < 500; i++) b.Add(1000 / 60.0);   // a long stretch at 60
        for (var i = 0; i < 60; i++) b.Add(1000 / 144.0);   // then 144 for the last 60 frames
        Xunit.Assert.Equal(144, b.CurrentFps);
        Xunit.Assert.True(b.Build()!.AvgFps < 80);
    }
}
