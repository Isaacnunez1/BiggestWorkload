using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class HeatTests
{
    private static readonly DateTime T0 = new(2026, 12, 11, 20, 0, 0);

    [Fact]
    public void Nvidia_smi_lines_are_read()
    {
        var g = NvidiaSmi.Parse("71, 2730, 3105, 412.55, 450.00, 98, 64, Not Active, Active, Not Active, Not Active, Not Active, Not Active\r\n");
        Assert.NotNull(g);
        Assert.Equal(71, g!.TempC);
        Assert.Equal(2730, g.ClockMhz);
        Assert.Equal(412.55, g.PowerW);
        Assert.Equal(GpuLimit.PowerCap, g.Limits);
    }

    [Fact]
    public void Thermal_slowdown_and_missing_values_are_read()
    {
        var g = NvidiaSmi.Parse("88, 2100, 3105, [N/A], 450.00, 99, [N/A], Not Active, Not Active, Active, Active, Not Active, Not Active");
        Assert.Null(g!.PowerW);
        Assert.Equal(GpuLimit.Thermal, g.Limits);
        Assert.Null(NvidiaSmi.Parse("Field \"clocks_event_reasons.gpu_idle\" is not a valid field to query."));
        Assert.Null(NvidiaSmi.Parse(""));
    }

    private static HeatReading R(int sec, double cpuUse, double cpuPerf, GpuReading? gpu = null) =>
        new(T0.AddSeconds(sec), cpuUse, cpuPerf, 3000, false, gpu);

    [Fact]
    public void A_processor_that_slows_as_it_heats_is_flagged()
    {
        var readings = Enumerable.Range(0, 60).Select(i => R(i * 2, 100, i < 20 ? 180 : i < 40 ? 160 : 140)).ToList();
        var s = HeatAnalyzer.Summarise(readings);
        Assert.Contains(s.Verdicts, v => v.Tone == HeatTone.Warning && v.Title.StartsWith("The processor slowed from 5.4 to 4.2 GHz"));
    }

    [Fact]
    public void A_steady_processor_and_a_cool_power_capped_card_are_fine()
    {
        var gpu = new GpuReading(70, 2700, 3105, 445, 450, 99, 60, GpuLimit.PowerCap);
        var readings = Enumerable.Range(0, 60).Select(i => R(i * 2, 95, 175, gpu)).ToList();
        var s = HeatAnalyzer.Summarise(readings);
        Assert.All(s.Verdicts, v => Assert.Equal(HeatTone.Good, v.Tone));
        Assert.Contains(s.Verdicts, v => v.Title == "The graphics card stayed cool: 70 °C at most");
        Assert.Equal(TimeSpan.FromSeconds(118), s.Length);
    }

    [Fact]
    public void A_card_slowing_from_heat_is_flagged()
    {
        var hot = new GpuReading(87, 2200, 3105, 380, 450, 99, 100, GpuLimit.Thermal);
        var s = HeatAnalyzer.Summarise(Enumerable.Range(0, 20).Select(i => R(i * 2, 10, 120, hot)).ToList());
        Assert.Contains(s.Verdicts, v => v.Tone == HeatTone.Warning && v.Title.Contains("from heat most of the time"));
        Assert.Contains(s.Verdicts, v => v.Title.StartsWith("The processor was not busy"));
    }

    [Fact]
    public void Nothing_recorded_says_nothing() => Assert.Empty(HeatAnalyzer.Summarise([]).Verdicts);
}
