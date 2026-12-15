using Noctera.Core.Ask;
using Noctera.Core.Hardware;
using Xunit;
using DriveInfo = Noctera.Core.Hardware.DriveInfo;

namespace Noctera.Core.Tests;

public class AskTests
{
    [Fact]
    public void An_answer_comes_with_the_questions_left()
    {
        var a = AskAnswer.FromServer(200, """{"answer":"  Turn off two start-up apps.  ","left":7,"refused":false}""");
        Assert.Equal(AskOutcome.Answered, a.Outcome);
        Assert.Equal("Turn off two start-up apps.", a.Text);
        Assert.Equal(7, a.Left);
        Assert.True(a.Ok);
    }

    [Fact]
    public void A_declined_answer_is_still_shown()
    {
        var a = AskAnswer.FromServer(200, """{"answer":"I can't help with that one.","left":9,"refused":true}""");
        Assert.Equal(AskOutcome.Declined, a.Outcome);
        Assert.True(a.Ok);
    }

    [Theory]
    [InlineData(429, """{"error":"limit","message":"x","left":0}""", AskOutcome.OutOfQuestions)]
    [InlineData(503, """{"error":"busy","message":"x"}""", AskOutcome.Busy)]
    [InlineData(503, """{"error":"unavailable","message":"x"}""", AskOutcome.NotReady)]
    [InlineData(502, """{"error":"failed","message":"x"}""", AskOutcome.Failed)]
    [InlineData(500, "<html>oops</html>", AskOutcome.Failed)]
    [InlineData(200, """{"answer":""}""", AskOutcome.Failed)]
    [InlineData(200, "[1,2]", AskOutcome.Failed)]
    public void Errors_become_plain_words(int status, string body, AskOutcome outcome)
    {
        var a = AskAnswer.FromServer(status, body);
        Assert.Equal(outcome, a.Outcome);
        Assert.False(a.Ok);
        Assert.False(string.IsNullOrWhiteSpace(a.Text));
        // The server's own message is never shown: only the app's words.
        Assert.NotEqual("x", a.Text);
    }

    private static HardwareProfile Pc() => new()
    {
        System = new SystemInfo { OsName = "Windows 11 Home", OsBuild = "26100", IsLaptop = true, Manufacturer = "ASUS", Model = "TUF Gaming F15", GameMode = true },
        Cpu = new CpuInfo { Name = "Intel Core i7-12700H", Cores = 14, Threads = 20 },
        Gpus = [new GpuInfo { Name = "NVIDIA GeForce RTX 3060 Laptop GPU", IsDiscrete = true, DriverVersion = "560.94", DriverDate = new DateTime(2026, 9, 1) }],
        Memory = new MemoryInfo { TotalBytes = 16L << 30, Type = "DDR4", ConfiguredMts = 2933, ReportedMaxMts = 3200, ModuleCount = 2, SlotCount = 2 },
        Drives = [new DriveInfo { Letter = "C:", Label = "Isaac's stuff", SizeBytes = 512L << 30, FreeBytes = 40L << 30, IsSystem = true, Media = DriveMedia.Nvme, Health = "Warning" }],
        Displays = [new DisplayInfo { Width = 1920, Height = 1080, CurrentHz = 60, MaxHz = 144 }],
    };

    [Fact]
    public void The_summary_names_the_parts_grade_crashes_and_security()
    {
        var now = new DateTimeOffset(2026, 12, 15, 12, 0, 0, TimeSpan.Zero);
        var text = AskContext.Build(new AskFacts
        {
            Pc = Pc(), Side = "Gaming", Grade = "C", Score = 75, GradeReasons = ["5 start-up apps can wait"],
            Fixes = ["Game Mode is off"],
            Crashes = [("Blue screen: driver fault", now.AddDays(-2))],
            CrashPatterns = ["Graphics behind 3 crashes: update the driver"],
            Guardian = ["New at start-up: Updater"],
        }, now);
        Assert.Contains("PC: ASUS TUF Gaming F15, laptop", text);
        Assert.Contains("CPU: Intel Core i7-12700H (14 cores, 20 threads)", text);
        Assert.Contains("driver 560.94 from 105 days ago", text);
        Assert.Contains("16 GB DDR4 at 2933 MT/s (modules rated 3200)", text);
        Assert.Contains("NVMe SSD, 40 GB free of 512 GB, health: Warning", text);
        Assert.Contains("1920x1080 at 60 Hz (can do 144 Hz)", text);
        Assert.Contains("Afina checkup: grade C, 75 out of 100", text);
        Assert.Contains("- 5 start-up apps can wait", text);
        Assert.Contains("- Game Mode is off", text);
        Assert.Contains("Crashes in the last 30 days: 1", text);
        Assert.Contains("Pattern: Graphics behind", text);
        Assert.Contains("- New at start-up: Updater", text);
        // Nothing personal: the drive's own label stays out.
        Assert.DoesNotContain("Isaac", text);
    }

    [Fact]
    public void No_crashes_is_said_and_the_summary_is_capped()
    {
        var now = DateTimeOffset.Now;
        Assert.Contains("Crashes in the last 30 days: none found", AskContext.Build(new AskFacts { Pc = Pc() }, now));
        var many = AskContext.Build(new AskFacts { Pc = Pc(), Fixes = Enumerable.Range(0, 500).Select(i => $"Fix number {i} with a long description").ToList() }, now);
        Assert.True(many.Length <= AskContext.MaxLength);
        var crashes = AskContext.Build(new AskFacts { Crashes = Enumerable.Range(0, 20).Select(i => ($"Crash {i}", now)).ToList() }, now);
        Assert.Contains("- and 8 older", crashes);
    }
}
