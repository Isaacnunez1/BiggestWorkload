using Noctera.Core.Crashes;
using Xunit;

public class CrashTests
{
    private const string Ns = "http://schemas.microsoft.com/win/2004/08/events/event";

    private static string Xml(string provider, int id, string time, string data) =>
        $"<Event xmlns='{Ns}'><System><Provider Name='{provider}' /><EventID>{id}</EventID><TimeCreated SystemTime='{time}' /></System><EventData>{data}</EventData></Event>";

    private static readonly DateTimeOffset T = new(2026, 11, 3, 20, 15, 0, TimeSpan.Zero);

    [Fact]
    public void Blue_screen_report_with_code_and_dump()
    {
        var e = CrashEventParser.FromXml(Xml("Microsoft-Windows-WER-SystemErrorReporting", 1001, "2026-11-03T20:15:00.000Z",
            "<Data Name='param1'>0x00000116 (0xffffe00012345678, 0xfffff80123456789, 0xffffffffc000009a, 0x0000000000000004)</Data><Data Name='param2'>C:\\Windows\\Minidump\\110326-9000-01.dmp</Data><Data Name='param3'>abc</Data>"));
        Assert.NotNull(e);
        Assert.Equal(CrashKind.BlueScreen, e!.Kind);
        Assert.Equal(0x116u, e.Code);
        Assert.Equal(@"C:\Windows\Minidump\110326-9000-01.dmp", e.DumpPath);
        Assert.Equal(T, e.When);
        var x = CrashExplainer.Explain(e);
        Assert.Equal("Blue screen: VIDEO_TDR_FAILURE", x.Title);
        Assert.Equal(CrashCause.Graphics, x.Cause);
        Assert.Contains("0x00000116", x.Technical);
    }

    [Fact]
    public void Older_blue_screen_reports_have_unnamed_data()
    {
        var e = CrashEventParser.FromXml(Xml("Microsoft-Windows-WER-SystemErrorReporting", 1001, "2026-11-03T20:15:00Z",
            "<Data>0x1000007e (0xffffffffc0000005, 0x0, 0x0, 0x0)</Data><Data>C:\\Windows\\MEMORY.DMP</Data>"));
        Assert.Equal(0x7Eu, e!.Code);
        Assert.Equal(@"C:\Windows\MEMORY.DMP", e.DumpPath);
    }

    [Theory]
    [InlineData("0", CrashKind.SuddenShutdown, null)]
    [InlineData("159", CrashKind.BlueScreen, 0x9Fu)]
    [InlineData("292", CrashKind.BlueScreen, 0x124u)]
    public void Kernel_power_41(string code, CrashKind kind, uint? expected)
    {
        var e = CrashEventParser.FromXml(Xml("Microsoft-Windows-Kernel-Power", 41, "2026-11-03T20:15:00Z",
            $"<Data Name='BugcheckCode'>{code}</Data><Data Name='BugcheckParameter1'>0x0</Data><Data Name='SleepInProgress'>0</Data>"));
        Assert.Equal(kind, e!.Kind);
        Assert.Equal(expected, e.Code);
    }

    [Fact]
    public void App_crash_by_name_and_by_position()
    {
        var named = CrashEventParser.FromXml(Xml("Application Error", 1000, "2026-11-03T20:15:00Z",
            "<Data Name='AppName'>RobloxPlayerBeta.exe</Data><Data Name='AppVersion'>0.650.0.6500</Data><Data Name='AppTimeStamp'>0</Data>" +
            "<Data Name='ModuleName'>nvwgf2umx.dll</Data><Data Name='ModuleVersion'>32.0.15.6094</Data><Data Name='ModuleTimeStamp'>0</Data>" +
            "<Data Name='ExceptionCode'>c0000005</Data><Data Name='FaultingOffset'>0x1</Data>"));
        Assert.Equal("RobloxPlayerBeta.exe", named!.App);
        Assert.Equal("nvwgf2umx.dll", named.Module);
        Assert.Equal(0xC0000005u, named.Code);

        var plain = CrashEventParser.FromXml(Xml("Application Error", 1000, "2026-11-03T20:15:00Z",
            "<Data>Rhino.exe</Data><Data>8.12</Data><Data>0</Data><Data>KERNELBASE.dll</Data><Data>10.0</Data><Data>0</Data><Data>e0434352</Data><Data>0x1</Data>"));
        Assert.Equal("Rhino.exe", plain!.App);
        Assert.Equal("KERNELBASE.dll", plain.Module);
        Assert.Equal(0xE0434352u, plain.Code);
    }

    [Fact]
    public void Graphics_reset_and_hang_and_unknown_events()
    {
        Assert.Equal(CrashKind.GraphicsReset, CrashEventParser.FromXml(Xml("Display", 4101, "2026-11-03T20:15:00Z", "<Data>nvlddmkm</Data><Data />"))!.Kind);
        var hang = CrashEventParser.FromXml(Xml("Application Hang", 1002, "2026-11-03T20:15:00Z", "<Data>Blender.exe</Data><Data>4.2</Data>"));
        Assert.Equal(CrashKind.AppHang, hang!.Kind);
        Assert.Equal("Blender stopped responding", CrashExplainer.Explain(hang).Title);
        Assert.Null(CrashEventParser.FromXml(Xml("Something Else", 1, "2026-11-03T20:15:00Z", "")));
        Assert.Null(CrashEventParser.FromXml("not xml"));
    }

    [Fact]
    public void A_blue_screen_recorded_twice_counts_once()
    {
        var power = new CrashEvent { Kind = CrashKind.BlueScreen, When = T.AddMinutes(-2), Code = 0x124 };
        var report = new CrashEvent { Kind = CrashKind.BlueScreen, When = T, Code = 0x124, DumpPath = "x.dmp" };
        var other = new CrashEvent { Kind = CrashKind.BlueScreen, When = T.AddDays(-3), Code = 0x124 };
        var merged = CrashEventParser.Merge([power, report, other, report]);
        Assert.Equal(2, merged.Count);
        Assert.Equal(report, merged[0]);
        Assert.Equal(other, merged[1]);
    }

    [Fact]
    public void Stop_codes_with_the_high_bit_are_the_same_stop()
    {
        Assert.Equal(0x0Au, BugCheck.Normalize(0x1000000A));
        Assert.Equal(0xC000021Au, BugCheck.Normalize(0xC000021A));
        Assert.Equal("IRQL_NOT_LESS_OR_EQUAL", BugCheck.Find(0x1000000A)!.Name);
        Assert.Equal(CrashCause.Unknown, CrashExplainer.Explain(new CrashEvent { Kind = CrashKind.BlueScreen, When = T, Code = 0xDEAD }).Cause);
    }

    [Fact]
    public void App_crash_points_at_the_driver_or_overlay_it_happened_in()
    {
        CrashEvent Crash(string module, uint code = 0xC0000005) => new() { Kind = CrashKind.AppCrash, When = T, App = "FortniteClient-Win64-Shipping.exe", Module = module, Code = code };
        var gpu = CrashExplainer.Explain(Crash("nvwgf2umx.dll"));
        Assert.Equal(CrashCause.Graphics, gpu.Cause);
        Assert.Contains("NVIDIA", gpu.LikelyCause);
        Assert.Equal(CrashCause.Graphics, CrashExplainer.Explain(Crash("atiumd64.dll")).Cause);
        var overlay = CrashExplainer.Explain(Crash("DiscordHook64.dll"));
        Assert.Equal(CrashCause.AddOn, overlay.Cause);
        Assert.Contains("Discord overlay", overlay.LikelyCause);
        Assert.Equal(CrashCause.App, CrashExplainer.Explain(Crash("ntdll.dll")).Cause);
        Assert.Equal(CrashCause.Hardware, CrashExplainer.Explain(Crash("game.exe", 0xC000001D)).Cause);
        Assert.Equal("FortniteClient-Win64-Shipping crashed", gpu.Title);
    }

    [Fact]
    public void Patterns_across_crashes()
    {
        var events = new List<CrashEvent>
        {
            new() { Kind = CrashKind.BlueScreen, When = T, Code = 0x1A },
            new() { Kind = CrashKind.BlueScreen, When = T.AddDays(-1), Code = 0x124 },
            new() { Kind = CrashKind.BlueScreen, When = T.AddDays(-2), Code = 0x3B },
            new() { Kind = CrashKind.BlueScreen, When = T.AddDays(-3), Code = 0x124 },
            new() { Kind = CrashKind.GraphicsReset, When = T.AddDays(-4) },
            new() { Kind = CrashKind.SuddenShutdown, When = T.AddDays(-5) },
        };
        var p = CrashPatterns.Find(events);
        Assert.Equal("Different blue screens each time", p[0].Title);
        Assert.Contains(p, x => x.Title == "The same blue screen 2 times" && x.Text.StartsWith("WHEA_UNCORRECTABLE_ERROR"));
        Assert.DoesNotContain(p, x => x.Title.StartsWith("The graphics driver"));
        Assert.DoesNotContain(p, x => x.Title.StartsWith("The PC shut off"));

        var apps = Enumerable.Range(0, 3).Select(i => new CrashEvent { Kind = CrashKind.AppCrash, When = T.AddHours(-i), App = "Rhino.exe", Module = "ntdll.dll", Code = 0xC0000374 })
            .Concat(new[] { "a.exe", "b.exe", "c.exe" }.Select(a => new CrashEvent { Kind = CrashKind.AppCrash, When = T, App = a, Module = "x.dll", Code = 0xC0000005 }))
            .Concat(Enumerable.Range(0, 2).Select(i => new CrashEvent { Kind = CrashKind.AppCrash, When = T, App = "game.exe", Module = "GameOverlayRenderer64.dll", Code = 0xC0000005 }))
            .ToList();
        var q = CrashPatterns.Find(apps);
        Assert.Contains(q, x => x.Title == "Rhino crashed 3 times");
        Assert.Contains(q, x => x.Title == "Many different apps crash");
        Assert.Contains(q, x => x.Title == "An overlay is in 2 crashes" && x.Text.Contains("Steam overlay"));
        Assert.Empty(CrashPatterns.Find([]));
    }
}
