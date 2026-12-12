using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class GameSessionTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 20, 0, 0, TimeSpan.Zero);

    private static HeatReading R(double gpuUse, double temp, double cpu, GpuLimit limits = GpuLimit.PowerCap, bool cpuHot = false) =>
        new(DateTime.Now, cpu, 120, 3000, cpuHot, new GpuReading(temp, 1900, 2100, 200, 220, gpuUse, 50, limits));

    [Fact]
    public void A_session_sums_up_load_and_heat_and_says_what_set_the_pace()
    {
        var rec = new GameSessionRecorder("Roblox", T0);
        rec.Add(R(95, 66, 30));
        rec.Add(R(97, 70, 35));
        rec.Add(R(99, 72, 40));
        var s = rec.Finish(T0.AddMinutes(45));
        Assert.Equal(TimeSpan.FromMinutes(45), s.Length);
        Assert.Equal(97, s.GpuUseAvg);
        Assert.Equal(72, s.GpuTempPeak);
        Assert.Equal(40, s.CpuUsePeak);
        Assert.StartsWith("The graphics card set the pace", s.Verdict);
    }

    [Theory]
    [InlineData(55, 92, false, false, "The processor set the pace")]
    [InlineData(45, 30, false, false, "Both had room to spare")]
    [InlineData(98, 30, true, false, "The graphics card slowed itself down")]
    [InlineData(60, 99, false, true, "The processor slowed itself down")]
    public void Verdicts(double gpu, double cpu, bool gpuHot, bool cpuHot, string start)
    {
        var rec = new GameSessionRecorder("CS2", T0);
        for (var i = 0; i < 5; i++) rec.Add(R(gpu, 70, cpu, gpuHot ? GpuLimit.Thermal : GpuLimit.None, cpuHot));
        Assert.StartsWith(start, rec.Finish(T0.AddMinutes(10)).Verdict);
    }

    [Fact]
    public void Sessions_are_kept_newest_first()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-sessions-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new GameSessionStore(file);
            store.Add(new GameSession { Game = "A", Started = T0 });
            store.Add(new GameSession { Game = "B", Started = T0.AddHours(1) });
            Assert.Equal(["B", "A"], store.Load().Select(s => s.Game));
        }
        finally { File.Delete(file); }
    }
}
