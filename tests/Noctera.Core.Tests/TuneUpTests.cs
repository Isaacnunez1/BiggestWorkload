using Noctera.Core.Cleanup;
using Xunit;

namespace Noctera.Core.Tests;

public class TuneUpTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Runs_once_a_week_and_only_when_turned_on()
    {
        Assert.False(new TuneUpState().IsDue(T0));
        var on = new TuneUpState { Enabled = true };
        Assert.True(on.IsDue(T0));
        Assert.False((on with { LastRun = T0.AddDays(-6) }).IsDue(T0));
        Assert.True((on with { LastRun = T0.AddDays(-7) }).IsDue(T0));
    }

    [Fact]
    public void Summary_reads_plainly()
    {
        Assert.Equal("Freed 3.2 GB · 1 fix to look at", TuneUpState.Summary(3_436_000_000, 1));
        Assert.Equal("Nothing to clear · no new fixes", TuneUpState.Summary(0, 0));
    }

    [Fact]
    public void State_survives_a_restart()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-tune-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            new TuneUpStore(file).Save(new TuneUpState { Enabled = true, LastRun = T0, LastSummary = "x" });
            Assert.Equal(T0, new TuneUpStore(file).Load().LastRun);
        }
        finally { File.Delete(file); }
    }
}
