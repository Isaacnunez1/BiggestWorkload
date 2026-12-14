using Noctera.Core.Snapshots;
using Xunit;

namespace Noctera.Core.Tests;

public class CrashGuardTests
{
    private static readonly DateTime T0 = new(2026, 12, 14, 14, 0, 0);
    private static readonly SystemSample Calm = new(32L << 30, 16L << 30, false);
    private static AppSample Rhino(double cores = 0.1, long gb = 4, bool hung = false) => new("Rhino", cores, gb << 30, hung);

    [Fact]
    public void A_window_that_stops_answering_for_three_seconds_saves_a_copy_once()
    {
        var g = new CrashGuard();
        Assert.Empty(g.Feed(T0, [Rhino(hung: true)], Calm));
        Assert.Empty(g.Feed(T0.AddSeconds(2), [Rhino(hung: true)], Calm));
        var e = Assert.Single(g.Feed(T0.AddSeconds(3), [Rhino(hung: true)], Calm));
        Assert.Equal(GuardReason.NotResponding, e.Reason);
        Assert.Equal("Rhino stopped responding", e.Why);
        Assert.Empty(g.Feed(T0.AddSeconds(6), [Rhino(hung: true)], Calm)); // not again within ten minutes
    }

    [Fact]
    public void An_operation_much_longer_than_usual_saves_a_copy()
    {
        var g = new CrashGuard();
        var t = T0;
        // Three usual 40-second renders teach what "usual" is.
        for (var i = 0; i < 3; i++)
        {
            for (var s = 0; s <= 40; s += 3) g.Feed(t.AddSeconds(s), [Rhino(cores: 6)], Calm);
            t = t.AddSeconds(43);
            g.Feed(t, [Rhino(cores: 0.1)], Calm);
            t = t.AddSeconds(30);
        }
        Assert.InRange(g.UsualBusy("Rhino").TotalSeconds, 40, 45);
        // Now one runs on: the copy comes at twice the usual stretch, once.
        var events = new List<GuardEvent>();
        for (var s = 0; s <= 120; s += 3) events.AddRange(g.Feed(t.AddSeconds(s), [Rhino(cores: 6)], Calm));
        var e = Assert.Single(events);
        Assert.Equal(GuardReason.LongOperation, e.Reason);
        Assert.InRange((e.At - t).TotalSeconds, 2 * g.UsualBusy("Rhino").TotalSeconds, 2 * g.UsualBusy("Rhino").TotalSeconds + 3);
    }

    [Fact]
    public void Memory_climbing_by_gigabytes_in_a_minute_low_memory_and_heat_each_save_a_copy()
    {
        var g = new CrashGuard();
        Assert.Empty(g.Feed(T0, [Rhino(gb: 4)], Calm));
        Assert.Equal(GuardReason.MemoryClimbing, Assert.Single(g.Feed(T0.AddSeconds(30), [Rhino(gb: 7)], Calm)).Reason);
        Assert.Equal(GuardReason.LowMemory, Assert.Single(g.Feed(T0.AddSeconds(33), [Rhino(gb: 7)], new(32L << 30, 1L << 30, false))).Reason);
        Assert.Equal(GuardReason.Heat, Assert.Single(g.Feed(T0.AddSeconds(36), [Rhino(gb: 7)], new(32L << 30, 16L << 30, true))).Reason);
    }

    [Fact]
    public void Slow_steady_memory_growth_and_ordinary_work_save_nothing()
    {
        var g = new CrashGuard();
        for (var s = 0; s < 600; s += 3)
            Assert.Empty(g.Feed(T0.AddSeconds(s), [Rhino(cores: s % 60 < 30 ? 4 : 0.2, gb: 4 + s / 300)], Calm));
    }

    [Theory]
    [InlineData(null, 0, 10, true)]
    [InlineData(0, 9, 10, false)]
    [InlineData(0, 10, 10, true)]
    [InlineData(0, 5, 5, true)]
    [InlineData(0, 6, 7, false)]   // not an offered interval: 10 minutes
    public void Auto_save_comes_round_at_the_chosen_interval(int? lastMinute, int nowMinute, int interval, bool due) =>
        Assert.Equal(due, AutoSaveIntervals.IsDue(lastMinute is { } l ? T0.AddMinutes(l) : null, T0.AddMinutes(nowMinute), interval));
}
