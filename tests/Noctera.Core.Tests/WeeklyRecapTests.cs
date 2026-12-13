using Noctera.Core.Recap;
using Noctera.Core.Restore;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;
using Xunit;

namespace Noctera.Core.Tests;

public class WeeklyRecapTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 13, 19, 0, 0, TimeSpan.Zero);

    private static GameSession Game(string name, double hoursAgo, int minutes, double? fps = null, double hot = 0) => new()
    {
        Game = name, Started = Now.AddHours(-hoursAgo), Ended = Now.AddHours(-hoursAgo).AddMinutes(minutes),
        Frames = fps is { } f ? new FrameStats(f, f * 0.8, 0, 1000, minutes * 60) : null, GpuHotShare = hot,
    };

    [Fact]
    public void Counts_only_the_last_seven_days()
    {
        var games = new[]
        {
            Game("Roblox", 5, 60, fps: 140),
            Game("Roblox", 30, 30, fps: 120),
            Game("Fortnite", 50, 45, fps: 165, hot: 0.2),
            Game("Old game", 24 * 9, 120, fps: 300),
        };
        var points = new[]
        {
            new RestorePoint { Action = "cleanup", Title = "Clean up", Change = "", CanUndo = false, BytesFreed = 3_000_000_000, CreatedAt = Now.AddDays(-2) },
            new RestorePoint { Action = "cleanup", Title = "Clean up", Change = "", CanUndo = false, BytesFreed = 9_000_000_000, CreatedAt = Now.AddDays(-10) },
            new RestorePoint { Action = "refresh", Title = "Refresh", Change = "", CreatedAt = Now.AddDays(-1) },
            new RestorePoint { Action = "refresh", Title = "Refresh", Change = "", CreatedAt = Now.AddDays(-1), UndoneAt = Now },
        };
        var copies = new[] { Now.AddHours(-1).DateTime, Now.AddDays(-3).DateTime, Now.AddDays(-8).DateTime };
        var focus = new[] { new WorkModeHistoryEntry("Blender", Now.AddHours(-10), Now.AddHours(-8)) };

        var r = WeeklyRecap.Build(Now, games, points, copies, focus);

        Assert.Equal(3, r.Sessions);
        Assert.Equal(TimeSpan.FromMinutes(135), r.PlayTime);
        Assert.Equal("Roblox", r.TopGame);
        Assert.Equal(TimeSpan.FromMinutes(90), r.TopGameTime);
        Assert.Equal("Fortnite", r.BestFpsGame);
        Assert.Equal(165, r.BestFps);
        Assert.Equal(1, r.HotSessions);
        Assert.Equal(3_000_000_000, r.BytesFreed);
        Assert.Equal(1, r.Changes);
        Assert.Equal(2, r.Copies);
        Assert.Equal(TimeSpan.FromHours(2), r.FocusTime);
        Assert.False(r.IsEmpty);
    }

    [Fact]
    public void A_quiet_week_is_empty()
    {
        var r = WeeklyRecap.Build(Now, [], [], [], []);
        Assert.True(r.IsEmpty);
        Assert.Null(r.TopGame);
    }

    [Theory]
    [InlineData("2026-12-13 19:00", "2026-12-13 18:00")] // Sunday evening
    [InlineData("2026-12-13 10:00", "2026-12-06 18:00")] // Sunday morning: last week's
    [InlineData("2026-12-16 09:00", "2026-12-13 18:00")] // Wednesday
    public void Last_sunday_evening(string now, string expected) =>
        Assert.Equal(DateTime.Parse(expected), RecapSchedule.LastSundayEvening(DateTime.Parse(now)));

    [Fact]
    public void Due_once_a_week()
    {
        var sunday = new DateTime(2026, 12, 13, 19, 0, 0);
        Assert.True(RecapSchedule.IsDue(sunday, null));
        Assert.True(RecapSchedule.IsDue(sunday, sunday.AddDays(-6)));
        Assert.False(RecapSchedule.IsDue(sunday.AddHours(1), sunday));
        Assert.False(RecapSchedule.IsDue(sunday.AddDays(3), sunday));
        Assert.True(RecapSchedule.IsDue(sunday.AddDays(7), sunday));
    }
}
