using Noctera.Core.Proof;
using Noctera.Core.Recap;
using Noctera.Core.Restore;
using Noctera.Core.Sensors;
using Noctera.Core.WorkModes;
using Xunit;

namespace Noctera.Core.Tests;

public class WrappedTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "noctera-wrapped-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private static GameSession Game(string name, DateTimeOffset end, double minutes, double? fps = null) => new()
    {
        Game = name, Started = end.AddMinutes(-minutes), Ended = end, Readings = 10,
        Frames = fps is { } f ? new FrameStats(f, f * 0.7, 0, (int)(f * minutes * 60), minutes * 60) : null,
    };

    [Fact]
    public void The_year_adds_up_across_sessions_and_work_modes()
    {
        var store = new YearStatsStore(_folder);
        var jan = new DateTimeOffset(2026, 1, 10, 20, 0, 0, TimeSpan.Zero);
        store.Add(Game("Roblox", jan, 120, 118));
        store.Add(Game("Roblox", jan.AddMonths(10), 60, 161));
        store.Add(Game("Fortnite", jan.AddMonths(3), 30));
        store.Add(new WorkModeHistoryEntry("Rhino", jan.AddDays(1), jan.AddDays(1).AddHours(3), WorkModeKind.Creative));
        store.Add(new WorkModeHistoryEntry("Roblox", jan, jan.AddHours(1), WorkModeKind.Gaming)); // play time comes from sessions
        store.Add(Game("Roblox", new DateTimeOffset(2025, 12, 31, 12, 0, 0, TimeSpan.Zero), 600)); // last year

        var y = store.Load(2026);
        Assert.Equal(3, y.Sessions);
        Assert.Equal(180, y.GameMinutes["Roblox"], 3);
        Assert.Equal(new FpsSpan(118, 161, 161), y.Fps["Roblox"]);
        Assert.Equal(180, y.CreativeMinutes["Rhino"], 3);
        Assert.False(y.CreativeMinutes.ContainsKey("Roblox"));
        Assert.Equal(1, store.Load(2025).Sessions);
    }

    [Fact]
    public void Wrapped_shows_what_noctera_did_and_a_frame_chaser_title()
    {
        var y = new YearStats
        {
            Year = 2026, Sessions = 40, HotSessions = 2,
            GameMinutes = new() { ["Roblox"] = 6000, ["Fortnite"] = 600 },
            Fps = new() { ["Roblox"] = new(118, 161, 174) },
            CreativeMinutes = new() { ["Rhino"] = 300 },
        };
        ProofReading R(int month, double startup) => new() { TakenAt = new DateTimeOffset(2026, month, 1, 9, 0, 0, TimeSpan.Zero), Values = new() { [ProofMetric.Startup] = startup } };
        var points = new[] { new RestorePoint { Action = "x", Title = "x", Change = "x", CreatedAt = new DateTimeOffset(2026, 5, 1, 9, 0, 0, TimeSpan.Zero), BytesFreed = 5_000_000_000 } };
        var w = Wrapped.Build(y, points, [new DateTime(2026, 6, 1), new DateTime(2025, 6, 1)], [R(2, 40), R(11, 30)]);

        Assert.Equal(TimeSpan.FromMinutes(6600), w.PlayTime);
        Assert.Equal("Roblox", w.TopGame);
        Assert.Equal(("Roblox", 118.0, 161.0), w.FpsGain);
        Assert.Equal(25, w.StartupFasterPercent!.Value, 3);
        Assert.Equal(5_000_000_000, w.BytesFreed);
        Assert.Equal(1, w.Copies);
        Assert.Equal(Personas.FrameChaser, w.Persona);
    }

    [Theory]
    [InlineData(600, 6000, 0, 0, "Render Monk")]   // more creative time than play
    [InlineData(6000, 0, 0, 0, "Ice Cold")]        // lots of play, no gain, never hot
    [InlineData(6000, 0, 3, 0, "Frame Chaser")]    // lots of play, ran hot sometimes
    [InlineData(10, 0, 0, 12, "Clean Freak")]      // hardly used, but cleaned and tuned
    [InlineData(10, 0, 0, 0, "Fresh Start")]
    public void Each_kind_of_year_gets_its_title(double playMinutes, double creativeMinutes, int hot, int changes, string title)
    {
        var y = new YearStats
        {
            Year = 2026, Sessions = playMinutes > 100 ? 30 : 1, HotSessions = hot,
            GameMinutes = new() { ["Game"] = playMinutes }, CreativeMinutes = new() { ["Rhino"] = creativeMinutes },
        };
        var points = Enumerable.Range(0, changes).Select(_ => new RestorePoint { Action = "x", Title = "x", Change = "x", CreatedAt = new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero) });
        Assert.Equal(title, Wrapped.Build(y, points, [], []).Persona.Title);
    }

    [Theory]
    [InlineData(2026, 11, 30, null)]
    [InlineData(2026, 12, 1, 2026)]
    [InlineData(2027, 1, 15, 2026)]
    [InlineData(2027, 1, 16, null)]
    public void Wrapped_is_offered_in_december_and_early_january(int y, int m, int d, int? year) =>
        Assert.Equal(year, Wrapped.SeasonYear(new DateTime(y, m, d)));
}
