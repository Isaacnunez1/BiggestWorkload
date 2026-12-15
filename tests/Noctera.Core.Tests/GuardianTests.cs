using Noctera.Core.Doctor;
using Noctera.Core.Guardian;
using Noctera.Core.Restore;
using Noctera.Core.Startup;
using Xunit;

public class GuardianTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
    private static readonly DefenderStatus Fine = new() { AntivirusOn = true, RealTimeOn = true, DefinitionsAgeDays = 1, LastScanDays = 2 };

    [Theory]
    [InlineData(0x061100u, true, true)]   // on, up to date
    [InlineData(0x061110u, true, false)]  // on, out of date
    [InlineData(0x060100u, false, true)]  // off
    [InlineData(0x041000u, true, true)]
    public void Security_center_state(uint state, bool on, bool current)
    {
        var a = AntivirusProduct.FromState("Some AV", state);
        Assert.Equal(on, a.Enabled);
        Assert.Equal(current, a.UpToDate);
    }

    [Fact]
    public void Defender_on_and_current_is_good()
    {
        var items = Guardian.Check(new() { Defender = Fine, Antivirus = [new("Windows Defender", true, true)], Threats = [] }, Now);
        Assert.Single(items);
        Assert.Equal("Microsoft Defender is protecting this PC", items[0].Title);
        Assert.Equal(GuardLevel.Good, Guardian.Overall(items));
    }

    [Fact]
    public void Another_antivirus_takes_the_lead()
    {
        var items = Guardian.Check(new() { Defender = Fine with { AntivirusOn = false, RealTimeOn = false }, Antivirus = [new("Windows Defender", false, true), new("Bitdefender", true, true)] }, Now);
        Assert.Equal("Bitdefender is protecting this PC", items[0].Title);
    }

    [Fact]
    public void Nothing_on_or_real_time_off_needs_action()
    {
        Assert.Equal("No antivirus is protecting this PC",
            Guardian.Check(new() { Defender = Fine with { AntivirusOn = false, RealTimeOn = false }, Antivirus = [] }, Now)[0].Title);
        var off = Guardian.Check(new() { Defender = Fine with { RealTimeOn = false } }, Now);
        Assert.Equal("Real-time protection is off", off[0].Title);
        Assert.Equal(GuardLevel.Act, Guardian.Overall(off));
        Assert.Equal("Couldn't read the antivirus status", Guardian.Check(new(), Now)[0].Title);
    }

    [Fact]
    public void Old_definitions_and_scans_are_worth_a_look()
    {
        var items = Guardian.Check(new() { Defender = Fine with { DefinitionsAgeDays = 12, LastScanDays = 40 } }, Now);
        Assert.Contains(items, i => i.Title == "Microsoft Defender's threat list is out of date" && i.Text.Contains("12 days"));
        Assert.Contains(items, i => i.Title == "No scan in a while");
        Assert.All(items, i => Assert.Equal(GuardLevel.Watch, i.Level));
    }

    [Fact]
    public void Threats_open_and_stopped()
    {
        ThreatRecord[] threats =
        [
            new("Trojan:Win32/Wacatac", Now.AddDays(-2), false, @"C:\Users\me\Downloads\free.exe", 5),
            new("PUA:Win32/Presenoker", Now.AddDays(-5), true, null, 1),
            new("Old:Thing", Now.AddDays(-90), false, null, 5),
        ];
        var items = Guardian.Check(new() { Defender = Fine, Threats = threats }, Now);
        Assert.Equal("A threat needs your attention: Trojan:Win32/Wacatac", items[0].Title);
        Assert.Equal(GuardLevel.Act, items[0].Level);
        var stopped = Guardian.Check(new() { Defender = Fine, Threats = [threats[1]] }, Now);
        Assert.Contains(stopped, i => i.Title == "1 threat stopped this month");
    }

    [Fact]
    public void New_start_up_apps_since_last_look()
    {
        StartupEntry E(string id, bool on = true) => new() { Id = id, Name = id, ApprovalKey = "k", ApprovalValue = id, Enabled = on };
        var now = new[] { E("Run|Steam"), E("Run|Sneaky"), E("Run|Off", on: false) };
        Assert.Empty(Guardian.NewSince(now, null));
        var added = Guardian.NewSince(now, ["run|steam"]);
        Assert.Equal(["Run|Sneaky"], added.Select(e => e.Id));
        var items = Guardian.Check(new() { Defender = Fine, NewStartup = added }, Now);
        Assert.Equal("New at start-up: Run|Sneaky", items[0].Title);
    }

    [Fact]
    public void Settings_changed_back()
    {
        RestorePoint P(string rule, string subject, bool undone = false) => new()
        {
            Action = "x", Title = rule, Change = "c", RuleId = rule, Subject = subject, UndoneAt = undone ? Now : null,
        };
        Finding F(string rule, string subject) => new()
        {
            RuleId = rule, Subject = subject, Impact = Impact.Moderate, Title = rule, Explanation = "", Fix = new() { Label = "Fix" }, Facts = new Dictionary<string, object?>(),
        };
        var points = new[] { P("game-bar", "system"), P("refresh", @"\\.\DISPLAY1"), P("power", "system", undone: true), new RestorePoint { Action = "cleanup", Title = "c", Change = "c", CanUndo = false } };
        var reverted = Guardian.Reverted(points, [F("game-bar", "system"), F("refresh", @"\\.\DISPLAY2"), F("power", "system")]);
        Assert.Equal(["game-bar"], reverted.Select(r => r.RuleId));
        var items = Guardian.Check(new() { Defender = Fine, Reverted = reverted }, Now);
        Assert.Contains(items, i => i.Title == "Changed back: game-bar" && i.Key == "fixes");
    }
}
