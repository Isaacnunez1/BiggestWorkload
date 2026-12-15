using Noctera.Core.Checkup;
using Noctera.Core.Recap;
using Noctera.Core.Sensors;
using Noctera.Core.Snapshots;
using Noctera.Core.Stats;
using Xunit;

namespace Noctera.Core.Tests;

/// <summary>The reasons to come back: after-game and after-work cards, the grade watch, the month in Auto-save, similar PCs, usage counts.</summary>
public class RetentionTests
{
    private static readonly DateTimeOffset End = new(2026, 12, 14, 22, 0, 0, TimeSpan.Zero);

    private static GameSession Session(double avg, double low, double minutes = 60, double? temp = 70) => new()
    {
        Game = "Fortnite", Started = End.AddMinutes(-minutes), Ended = End, Readings = 100, GpuTempPeak = temp, GpuUseAvg = 80,
        Frames = new FrameStats(avg, low, 0, 1000, minutes * 60),
    };

    private static FpsPoint Point(int daysAgo, double avg, double low = 80) => new("Fortnite", End.AddDays(-daysAgo), avg, low, 60);

    [Fact]
    public void Game_card_compares_with_the_usual_once_there_is_one()
    {
        var card = SessionCards.Game(Session(150, 100), [Point(1, 120, 80), Point(2, 120, 80), Point(3, 120, 80)], quieted: 2);
        Assert.Equal("GAME OVER", card.Eyebrow);
        Assert.Equal("1 h 0 min played", card.Subtitle);
        var fps = card.Stats.First(s => s.Label == "AVERAGE FPS");
        Assert.Equal("150", fps.Value);
        Assert.Equal("+25% vs usual", fps.Change);
        Assert.True(fps.Good);
        Assert.Contains(card.Stats, s => s.Label == "APPS KEPT QUIET" && s.Value == "2");
        Assert.Equal("Your smoothest Fortnite session in 30 days.", card.Note);
    }

    [Fact]
    public void Game_card_says_the_usual_when_close_and_nothing_to_compare_the_first_time()
    {
        var close = SessionCards.Game(Session(122, 81), [Point(1, 120), Point(2, 120)], 0);
        Assert.Equal("your usual", close.Stats[0].Change);
        var first = SessionCards.Game(Session(122, 81), [], 0, firstTime: true);
        Assert.Equal("NEW GAME", first.Eyebrow);
        Assert.Null(first.Stats[0].Change);
        Assert.StartsWith("First time Afina has seen Fortnite.", first.Note);
    }

    [Fact]
    public void Work_card_counts_copies_or_says_auto_save_is_off()
    {
        var on = SessionCards.Work("Rhino", TimeSpan.FromMinutes(95), copies: 9, crashCopies: 1, quieted: 0, autoSaveOn: true);
        Assert.Equal("WORK SAVED", on.Eyebrow);
        Assert.Equal("1 h 35 min of work", on.Subtitle);
        Assert.Equal(["COPIES KEPT", "CRASH BACKUP"], on.Stats.Select(s => s.Label));
        var off = SessionCards.Work("Rhino", TimeSpan.FromMinutes(30), 0, 0, 0, autoSaveOn: false);
        Assert.Equal("WORK DONE", off.Eyebrow);
        Assert.StartsWith("Auto-save is off.", off.Note);
    }

    private static CheckupResult Result(string grade, int score, params (string Text, int Points, bool Fix)[] reasons) =>
        new(score, grade, reasons.Select(r => new CheckupReason(r.Text, r.Points, r.Fix)).ToList());

    [Theory]
    [InlineData("A", "B", true)]
    [InlineData("B", "D", true)]
    [InlineData("C", "C", false)]
    [InlineData("C", "A", false)]
    [InlineData(null, "F", false)]
    public void A_drop_is_a_worse_letter(string? before, string now, bool dropped) => Assert.Equal(dropped, GradeWatch.Dropped(before, now));

    [Fact]
    public void Grade_card_names_what_is_new_not_what_was_there()
    {
        var now = Result("B", 81, ("3 start-up apps can wait", 6, true), ("12.4 GB of junk files", 9, true), ("Low free space on C:", 4, false));
        var card = GradeWatch.Card("A", now, ["2 start-up apps can wait"])!;
        Assert.Equal("From A to B", card.Title);
        Assert.Equal("81 out of 100", card.Subtitle);
        Assert.Equal("checkup", card.Link);
        Assert.Equal("12.4 GB of junk files, and 1 more. Afina can fix it in one click.", card.Note);
        Assert.Null(GradeWatch.Card("B", now, []));
    }

    [Fact]
    public void Month_line_counts_this_month_only()
    {
        var now = new DateTime(2026, 12, 15);
        SnapshotFile F(params DateTime[] at) => new("C:/w/a.3dm", "C:/w", at.Select(t => new SnapshotVersion("x", t, 1)).ToList());
        var line = SnapshotMonth.Line([F(new DateTime(2026, 12, 2), new DateTime(2026, 12, 9), new DateTime(2026, 11, 30))], [F(new DateTime(2026, 12, 3))], [new(2026, 12, 10), new(2026, 11, 1)], now);
        Assert.Equal("This month: 2 copies kept · 1 crash backup · 1 file brought back", line);
        Assert.Equal("", SnapshotMonth.Line([F(new DateTime(2026, 11, 2))], [], [], now));
        Assert.Equal([new DateTime(2026, 6, 1), now], SnapshotMonth.WithRestore([new(2025, 6, 1), new(2026, 6, 1)], now));
    }

    [Fact]
    public void Similar_pcs_need_figures_and_say_faster_or_slower()
    {
        Assert.Null(SimilarCompare.Stat(120, new SimilarPcs(2, null, null)));
        var faster = SimilarCompare.Stat(120, new SimilarPcs(40, 100, 70))!;
        Assert.Equal(("100", "you're 20% faster", true), (faster.Value, faster.Change, faster.Good));
        Assert.False(SimilarCompare.Stat(80, new SimilarPcs(40, 100, 70))!.Good);
        Assert.Equal("about the same as you", SimilarCompare.Stat(102, new SimilarPcs(40, 100, 70))!.Change);
        Assert.Equal("40 PCs with the same graphics card average 100 FPS. Yours is slower: the checkup and Game settings may close the gap.",
            SimilarCompare.Line(80, new SimilarPcs(40, 100, 70)));
        Assert.Equal(new SimilarPcs(3, 110, null), SimilarCompare.Parse("""{"pcs":3,"avg":110,"low":null}"""));
        Assert.Null(SimilarCompare.Parse("""{"error":"x"}"""));
    }

    [Fact]
    public void Usage_counts_days_and_plain_page_names_and_is_due_weekly()
    {
        var d0 = new DateTime(2026, 12, 1, 9, 0, 0);
        var log = new UsageLog().Opened(d0).Opened(d0.AddHours(3)).Visited("games").Visited("games").Visited("C:\\Users\\someone");
        Assert.Single(log.Days);
        Assert.Equal(new Dictionary<string, int> { ["games"] = 2 }, log.Pages);
        Assert.False(log.IsDue(d0.AddDays(6)));
        Assert.True(log.IsDue(d0.AddDays(7)));
        log = log.Opened(d0.AddDays(2)).Opened(d0.AddDays(6));
        var week = log.Week("install-1", "0.1.140", d0.AddDays(7));
        Assert.Equal(2, week.Days); // the last 7 days: the 3rd and the 7th, not the 1st
        var sent = log.Sent(d0.AddDays(7));
        Assert.Empty(sent.Pages);
        Assert.False(sent.IsDue(d0.AddDays(10)));
    }
}
