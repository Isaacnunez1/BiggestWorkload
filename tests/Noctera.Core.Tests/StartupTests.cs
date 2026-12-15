using Noctera.Core.Startup;
using Xunit;

namespace Noctera.Core.Tests;

public class StartupTests
{
    [Fact]
    public void Windows_on_and_off_switch_is_read_and_written_like_task_manager()
    {
        Assert.True(StartupApproval.IsEnabled(null));
        Assert.True(StartupApproval.IsEnabled([0x02, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.True(StartupApproval.IsEnabled([0x06, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));
        Assert.False(StartupApproval.IsEnabled([0x03, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8]));
        Assert.False(StartupApproval.IsEnabled([0x07, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0]));

        var when = new DateTime(2026, 12, 11, 20, 0, 0, DateTimeKind.Utc);
        var off = StartupApproval.Off(when);
        Assert.Equal(12, off.Length);
        Assert.False(StartupApproval.IsEnabled(off));
        Assert.Equal(when, DateTime.FromFileTimeUtc(BitConverter.ToInt64(off, 4)));
        Assert.True(StartupApproval.IsEnabled(StartupApproval.On()));
    }

    [Theory]
    [InlineData("\"C:\\Program Files\\Spotify\\Spotify.exe\" --autostart --minimized", "C:\\Program Files\\Spotify\\Spotify.exe")]
    [InlineData("C:\\Program Files (x86)\\Steam\\steam.exe -silent", "C:\\Program Files (x86)\\Steam\\steam.exe")]
    [InlineData("C:\\Tools\\thing.EXE", "C:\\Tools\\thing.EXE")]
    [InlineData("", null)]
    public void The_program_is_read_from_a_start_up_command(string command, string? exe) =>
        Assert.Equal(exe, CommandLine.ExeOf(command));

    [Fact]
    public void Advice_is_given_for_well_known_programs()
    {
        Assert.Equal(StartupAdvice.CanWait, StartupAdviceBook.For(@"C:\Program Files (x86)\Steam\steam.exe").Advice);
        Assert.Equal(StartupAdvice.Essential, StartupAdviceBook.For(@"C:\Windows\System32\SecurityHealthSystray.exe").Advice);
        Assert.Equal(StartupAdvice.Unknown, StartupAdviceBook.For(@"C:\Tools\mystery.exe").Advice);
        Assert.Equal(StartupAdvice.Unknown, StartupAdviceBook.For(null).Advice);
    }

    [Theory]
    [InlineData("steam", true)]
    [InlineData("STEAM", true)]
    [InlineData("valve", true)]
    [InlineData("steam valve", true)]
    [InlineData("", true)]
    [InlineData("  ", true)]
    [InlineData("adobe", false)]
    [InlineData("steam adobe", false)]
    public void Search_matches_every_word_in_the_name_or_description(string query, bool expected) =>
        Assert.Equal(expected, StartupSearch.Matches(query, "Steam", "Steam · Valve Corporation"));
}
