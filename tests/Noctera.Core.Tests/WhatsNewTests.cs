using Noctera.Core.Updates;
using Xunit;

public class WhatsNewTests
{
    private static readonly IReadOnlyList<string> Lines = WhatsNewNotes.Lines("• Search\n\n• Tidier homes\n• Create is simpler\n• Rhino names\n• Older\n");

    [Fact]
    public void Blank_lines_are_dropped() => Assert.Equal(5, Lines.Count);

    [Fact]
    public void Only_lines_above_the_last_one_seen_are_new() =>
        Assert.Equal(["• Search", "• Tidier homes"], WhatsNewNotes.Since(Lines, "• Create is simpler"));

    [Fact]
    public void Nothing_is_new_when_the_newest_line_was_seen() =>
        Assert.Empty(WhatsNewNotes.Since(Lines, "• Search"));

    [Fact]
    public void When_unknown_the_newest_few_are_shown() =>
        Assert.Equal(WhatsNewNotes.WhenUnknown, WhatsNewNotes.Since(Lines, null).Count);

    [Fact]
    public void A_line_since_reworded_shows_the_newest_few() =>
        Assert.Equal(WhatsNewNotes.WhenUnknown, WhatsNewNotes.Since(Lines, "• Gone").Count);
}
