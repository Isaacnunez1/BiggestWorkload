using Noctera.Core.Checkup;
using Xunit;

public class CheckupTests
{
    [Fact]
    public void A_clean_pc_gets_an_A_with_no_reasons()
    {
        var r = Checkup.Grade(new CheckupInputs { SystemFreePercent = 50, SystemFreeGb = 400 });
        Assert.Equal("A", r.Grade);
        Assert.True(r.IsPerfect);
    }

    [Fact]
    public void The_biggest_reason_comes_first()
    {
        var r = Checkup.Grade(new CheckupInputs { MajorFindings = 2, StartupCanWait = 1, JunkBytes = 3L << 30 });
        Assert.Equal("2 settings hold this PC back", r.Reasons[0].Text);
        Assert.Equal(100 - 16 - 6 - 3, r.Score);
        Assert.Equal("C", r.Grade);
    }

    [Fact]
    public void Each_cost_is_capped_so_one_thing_cannot_sink_the_grade()
    {
        var r = Checkup.Grade(new CheckupInputs { StartupCanWait = 40 });
        Assert.Equal(85, r.Score);
    }

    [Fact]
    public void A_full_drive_is_a_reason_afina_cannot_fix_alone()
    {
        var r = Checkup.Grade(new CheckupInputs { SystemFreePercent = 5, SystemFreeGb = 12 });
        Assert.False(Assert.Single(r.Reasons).AfinaCanFix);
        // A big drive with plenty of room in gigabytes isn't "almost full", even under 10%.
        Assert.Empty(Checkup.Grade(new CheckupInputs { SystemFreePercent = 9, SystemFreeGb = 90 }).Reasons);
    }

    [Theory]
    [InlineData(95, "A")]
    [InlineData(80, "B")]
    [InlineData(70, "C")]
    [InlineData(61, "D")]
    [InlineData(10, "F")]
    public void Scores_map_to_grades(int score, string grade) => Assert.Equal(grade, Checkup.GradeFor(score));
}
