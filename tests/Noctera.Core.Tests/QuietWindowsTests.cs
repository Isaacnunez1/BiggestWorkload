using Noctera.Core.Quiet;
using Xunit;

namespace Noctera.Core.Tests;

public class QuietWindowsTests
{
    [Fact]
    public void Turns_a_tweak_off_and_puts_back_exactly_what_was_there()
    {
        var reg = new MemoryRegistry();
        var quiet = new QuietWindows(reg);
        var tweak = QuietCatalog.Find("start-ads")!;
        reg.Write(tweak.Values[0].Key, tweak.Values[0].Name, 1); // one value set, the others absent

        Assert.False(quiet.IsQuiet(tweak));
        var point = quiet.Apply(tweak);
        Assert.True(quiet.IsQuiet(tweak));

        quiet.Undo(point);
        Assert.Equal(1, reg.Read(tweak.Values[0].Key, tweak.Values[0].Name));
        Assert.Null(reg.Read(tweak.Values[1].Key, tweak.Values[1].Name));
        Assert.False(quiet.IsQuiet(tweak));
    }

    [Fact]
    public void A_protected_value_changes_nothing()
    {
        var reg = new MemoryRegistry();
        var quiet = new QuietWindows(reg);
        var tweak = QuietCatalog.Find("game-dvr")!;
        reg.Protected.Add(tweak.Values[1].Name);

        Assert.Throws<UnauthorizedAccessException>(() => quiet.Apply(tweak));
        Assert.Null(reg.Read(tweak.Values[0].Key, tweak.Values[0].Name));
    }

    [Fact]
    public void Every_tweak_is_under_the_current_user_and_named_once()
    {
        Assert.Equal(QuietCatalog.All.Count, QuietCatalog.All.Select(t => t.Id).Distinct().Count());
        Assert.All(QuietCatalog.All.SelectMany(t => t.Values), v => Assert.DoesNotContain("HKEY", v.Key));
    }
}
