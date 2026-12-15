using Noctera.Core.Proof;
using Noctera.Core.Recap;
using Noctera.Core.Restore;
using Xunit;

public class AfinaTotalsTests
{
    private static readonly DateTimeOffset Jan = new(2025, 1, 10, 9, 0, 0, TimeSpan.Zero);

    private static ProofReading Startup(DateTimeOffset at, double s) => new() { TakenAt = at, Values = new() { [ProofMetric.Startup] = s } };

    [Fact]
    public void Nothing_recorded_is_empty()
    {
        var t = AfinaTotals.Build([], [], [], [], null, null);
        Assert.True(t.IsEmpty);
        Assert.Null(t.StartupSecondsSaved);
        Assert.Null(t.FpsGained);
        Assert.Null(t.Since);
    }

    [Fact]
    public void Adds_space_freed_and_counts_only_changes_still_in_place()
    {
        RestorePoint[] points =
        [
            new() { Action = "cleanup", Title = "Clean up", Change = "x", CanUndo = false, BytesFreed = 3L << 30, CreatedAt = Jan },
            new() { Action = "cleanup", Title = "Clean up", Change = "x", CanUndo = false, BytesFreed = 1L << 30, CreatedAt = Jan.AddDays(40) },
            new() { Action = "fix", Title = "Power plan", Change = "x", CreatedAt = Jan.AddDays(2) },
            new() { Action = "fix", Title = "Game Bar", Change = "x", CreatedAt = Jan.AddDays(3), UndoneAt = Jan.AddDays(4) },
        ];
        var t = AfinaTotals.Build([], points, [], [], null, null);
        Assert.Equal(4L << 30, t.BytesFreed);
        Assert.Equal(1, t.Changes);
        Assert.Equal(Jan, t.Since);
        Assert.False(t.IsEmpty);
    }

    [Fact]
    public void Start_up_compares_the_first_reading_with_the_latest()
    {
        var t = AfinaTotals.Build([], [], [], [Startup(Jan.AddDays(30), 30), Startup(Jan, 42), Startup(Jan.AddDays(60), 28)], null, null);
        Assert.Equal((42d, 28d), t.Startup);
        Assert.Equal(14, t.StartupSecondsSaved);
    }

    [Fact]
    public void A_slower_start_up_or_a_single_reading_saves_nothing()
    {
        Assert.Null(AfinaTotals.Build([], [], [], [Startup(Jan, 30)], null, null).StartupSecondsSaved);
        Assert.Null(AfinaTotals.Build([], [], [], [Startup(Jan, 30), Startup(Jan.AddDays(1), 33)], null, null).StartupSecondsSaved);
    }

    [Fact]
    public void Frame_rate_spans_years_from_first_to_latest()
    {
        YearStats[] years =
        [
            new() { Year = 2026, Fps = new() { ["Roblox"] = new(150, 165, 170), ["Fortnite"] = new(140, 141, 141) } },
            new() { Year = 2025, Fps = new() { ["Roblox"] = new(110, 140, 150) } },
        ];
        var t = AfinaTotals.Build(years, [], [], [], null, null);
        Assert.Equal(("Roblox", 110d, 165d), t.FpsGain);
        Assert.Equal(55, t.FpsGained);
    }

    [Fact]
    public void Grades_and_copies()
    {
        var copies = new[] { new DateTime(2024, 12, 1), new DateTime(2025, 3, 1) };
        var t = AfinaTotals.Build([], [], copies, [], "D", "A");
        Assert.Equal(2, t.Copies);
        Assert.True(t.GradeImproved);
        Assert.False(AfinaTotals.Build([], [], [], [], "A", "B").GradeImproved);
        Assert.Equal(new DateTimeOffset(new DateTime(2024, 12, 1)), t.Since);
    }
}
