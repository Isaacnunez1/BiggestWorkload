using System.Text.Json;
using Noctera.Core.Doctor;
using Noctera.Core.Hardware;
using Xunit;

namespace Noctera.Core.Tests;

public class DoctorEngineTests
{
    private static readonly DateTime Today = new(2026, 12, 11);
    private readonly DoctorEngine _engine = new(RuleSet.BuiltIn());

    [Fact]
    public void Built_in_rules_load()
    {
        var rules = RuleSet.BuiltIn();
        Assert.True(rules.Rules.Count >= 9);
        Assert.Equal(rules.Rules.Count, rules.Rules.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void Every_guide_action_has_a_guide()
    {
        foreach (var rule in RuleSet.BuiltIn().Rules.Where(r => r.Fix.Kind == FixKind.Guide))
            Assert.True(Guides.For(rule.Fix.Action) is not null, $"Rule {rule.Id} points at a missing guide '{rule.Fix.Action}'.");
    }

    [Fact]
    public void Creator_desktop_gets_the_four_findings_from_the_mockup()
    {
        var findings = _engine.Examine(SampleProfiles.CreatorDesktop(Today), Today);

        Assert.Equal(
            ["display-below-max-refresh", "ddr5-default-speed", "gpu-driver-old", "drive-nearly-full"],
            findings.Select(f => f.RuleId));
        Assert.Equal("A 165 Hz display held at 60 Hz", findings[0].Title);
        Assert.Equal("Graphics driver 560.94 is 214 days old", findings[2].Title);
        Assert.Equal("Drive C: is 91% full", findings[3].Title);
        Assert.Equal("C:", findings[3].Subject);
    }

    [Fact]
    public void Major_findings_come_first()
    {
        var findings = _engine.Examine(SampleProfiles.CreatorDesktop(Today), Today);
        Assert.Equal(findings.OrderByDescending(f => f.Impact).Select(f => f.RuleId), findings.Select(f => f.RuleId));
    }

    [Fact]
    public void Healthy_desktop_has_no_findings()
    {
        Assert.Empty(_engine.Examine(SampleProfiles.HealthyDesktop(Today), Today));
    }

    [Fact]
    public void Laptops_are_not_told_to_change_the_bios()
    {
        var p = SampleProfiles.CreatorDesktop(Today);
        p = p with { System = p.System with { IsLaptop = true } };
        Assert.DoesNotContain(_engine.Examine(p, Today), f => f.RuleId == "ddr5-default-speed");
    }

    [Fact]
    public void Display_on_motherboard_is_found()
    {
        var p = SampleProfiles.CreatorDesktop(Today);
        p = p with { Displays = [p.Displays[0] with { AdapterName = "AMD Radeon(TM) Graphics", AdapterIsDiscrete = false, CurrentHz = 165 }] };
        var f = Assert.Single(_engine.Examine(p, Today), f => f.RuleId == "display-on-integrated-graphics");
        Assert.Contains("AMD Radeon(TM) Graphics", f.Explanation);
        Assert.Contains("NVIDIA GeForce RTX 4070", f.Explanation);
    }

    [Theory]
    [InlineData(59, 75, "display-below-75-refresh")]
    [InlineData(60, 144, "display-below-max-refresh")]
    [InlineData(143, 144, null)] // a 1 Hz difference is not worth a finding
    [InlineData(59, 60, null)]   // an ordinary 60 Hz display
    [InlineData(75, 75, null)]
    public void Refresh_rate_findings(int current, int max, string? expected)
    {
        var p = SampleProfiles.HealthyDesktop(Today);
        p = p with { Displays = [p.Displays[0] with { CurrentHz = current, MaxHz = max }] };
        var found = _engine.Examine(p, Today).Select(f => f.RuleId).Where(id => id.StartsWith("display-below")).ToList();
        if (expected is null) Assert.Empty(found);
        else Assert.Equal([expected], found);
    }

    [Fact]
    public void Single_stick_and_hard_drive_are_found()
    {
        var p = SampleProfiles.HealthyDesktop(Today);
        p = p with
        {
            Memory = p.Memory with { ModuleCount = 1 },
            Drives = [p.Drives[0] with { Media = DriveMedia.Hdd }],
        };
        var ids = _engine.Examine(p, Today).Select(f => f.RuleId).ToList();
        Assert.Contains("single-channel-memory", ids);
        Assert.Contains("system-drive-hdd", ids);
    }

    [Fact]
    public void Unknown_facts_never_trigger_findings()
    {
        var p = SampleProfiles.HealthyDesktop(Today);
        p = p with { Gpus = [p.Gpus[0] with { DriverDate = null }], Memory = p.Memory with { Type = "", ConfiguredMts = 0 } };
        Assert.Empty(_engine.Examine(p, Today));
    }

    [Theory]
    [InlineData("eq", "5", true)]
    [InlineData("ne", "5", false)]
    [InlineData("lt", "6", true)]
    [InlineData("lte", "5", true)]
    [InlineData("gt", "5", false)]
    [InlineData("gte", "5", true)]
    [InlineData("in", "[1, 5]", true)]
    public void Operators(string op, string value, bool expected)
    {
        var c = new Condition { Fact = "x", Op = op, Value = JsonDocument.Parse(value).RootElement };
        Assert.Equal(expected, DoctorEngine.Holds(c, new Dictionary<string, object?> { ["x"] = 5d }));
    }

    [Fact]
    public void Fill_formats_numbers_and_keeps_unknown_placeholders()
    {
        var facts = new Dictionary<string, object?> { ["a"] = 165d, ["b"] = 12.25d };
        Assert.Equal("165 / 12.3 / {c}", DoctorEngine.Fill("{a} / {b} / {c}", facts));
    }

    [Fact]
    public void Windows_gaming_settings_and_failing_drives_are_found()
    {
        var pc = SampleProfiles.HealthyDesktop(Today);
        pc = pc with
        {
            System = pc.System with { GameMode = false, GpuScheduling = false },
            Drives = [.. pc.Drives.Select(d => d with { Health = "Warning", Label = "Projects" })],
        };
        var ids = _engine.Examine(pc, Today).Select(f => f.RuleId).ToList();
        Assert.Contains("game-mode-off", ids);
        Assert.Contains("gpu-scheduling-off", ids);
        Assert.Contains("drive-health-warning", ids);
        Assert.Contains("Drive C: (Projects) reports it is failing", _engine.Examine(pc, Today).Select(f => f.Title));

        // Unknown (could not be read) is never a finding.
        pc = SampleProfiles.HealthyDesktop(Today);
        Assert.Empty(_engine.Examine(pc with { System = pc.System with { GameMode = null, GpuScheduling = null } }, Today));
    }
}
