using Noctera.Core.Sensors;
using Xunit;

namespace Noctera.Core.Tests;

public class HeatWatchTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 13, 20, 0, 0, TimeSpan.Zero);

    private static HeatReading Gpu(double temp, GpuLimit limits = GpuLimit.None, double use = 95) =>
        new(DateTime.Now, 50, 120, 3000, false, new GpuReading(temp, 1900, 2100, 200, 220, use, 60, limits));

    private static List<HeatAlert> Run(HeatWatch w, IEnumerable<HeatReading> readings, ref DateTimeOffset at)
    {
        var sent = new List<HeatAlert>();
        foreach (var r in readings)
        {
            if (w.Feed(r, at) is { } a) sent.Add(a);
            at = at.AddSeconds(20);
        }
        return sent;
    }

    [Fact]
    public void A_single_spike_sends_nothing()
    {
        var w = new HeatWatch();
        var at = T0;
        Assert.Empty(Run(w, [Gpu(70), Gpu(88), Gpu(70), Gpu(88), Gpu(70)], ref at));
    }

    [Fact]
    public void Staying_hot_notifies_once_not_every_reading()
    {
        var w = new HeatWatch();
        var at = T0;
        var sent = Run(w, Enumerable.Repeat(Gpu(86), 60), ref at);
        var a = Assert.Single(sent);
        Assert.Equal(HeatLevel.Hot, a.Level);
        Assert.NotEmpty(a.Steps);
        Assert.Same(a, w.Latest);
    }

    [Fact]
    public void Getting_clearly_worse_notifies_again_and_small_rises_do_not()
    {
        var w = new HeatWatch();
        var at = T0;
        var sent = Run(w, [.. Enumerable.Repeat(Gpu(86), 5), .. Enumerable.Repeat(Gpu(87, GpuLimit.Thermal), 5),
            .. Enumerable.Repeat(Gpu(90), 5), .. Enumerable.Repeat(Gpu(91), 5), .. Enumerable.Repeat(Gpu(93), 5)], ref at);
        Assert.Equal([HeatLevel.Hot, HeatLevel.Throttling, HeatLevel.Danger, HeatLevel.Danger], sent.Select(a => a.Level));
        Assert.Equal(93, sent[^1].TempC);
    }

    [Fact]
    public void After_cooling_off_for_long_enough_it_can_note_again()
    {
        var w = new HeatWatch();
        var at = T0;
        Assert.Single(Run(w, Enumerable.Repeat(Gpu(86), 5), ref at));
        Assert.Empty(Run(w, [.. Enumerable.Repeat(Gpu(60), 100), .. Enumerable.Repeat(Gpu(86), 5)], ref at));   // 33 min fine, but within 3 h
        at = at.AddHours(3);
        Assert.Empty(Run(w, Enumerable.Repeat(Gpu(60), 100), ref at));
        Assert.Single(Run(w, Enumerable.Repeat(Gpu(86), 5), ref at));
    }

    [Fact]
    public void A_processor_held_back_by_heat_is_noted()
    {
        var w = new HeatWatch();
        var at = T0;
        var hot = new HeatReading(DateTime.Now, 90, 80, 3000, true, null);
        var a = Assert.Single(Run(w, Enumerable.Repeat(hot, 4), ref at));
        Assert.Equal("processor", a.Part);
    }
}
