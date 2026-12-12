using Noctera.Core.Render;
using Xunit;

namespace Noctera.Core.Tests;

public class RenderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 12, 12, 9, 0, 0, TimeSpan.Zero);

    [Fact]
    public void A_long_burst_is_a_render_and_it_ends_when_the_app_goes_quiet()
    {
        var d = new RenderDetector();
        Assert.Null(d.Update(new RenderSample("KeyShot", 0.95, 0.2), T0));
        Assert.Null(d.Current);                                                     // not yet: could be a quick operation
        d.Update(new RenderSample("KeyShot", 0.97, 0.2), T0.AddSeconds(21));
        Assert.Equal("KeyShot", d.Current!.App);
        Assert.Equal(T0, d.Current.Started);

        d.Update(new RenderSample("KeyShot", 0.98, 0.3), T0.AddMinutes(30));
        Assert.Null(d.Update(new RenderSample("KeyShot", 0.05, 0.01), T0.AddMinutes(40)));   // quiet, but briefly
        var done = d.Update(new RenderSample("KeyShot", 0.04, 0.01), T0.AddMinutes(40).AddSeconds(21));
        Assert.NotNull(done);
        Assert.Equal(TimeSpan.FromMinutes(40), done!.Length(T0));
        Assert.Equal("processor", done.UsedMost);
        Assert.Null(d.Current);
    }

    [Fact]
    public void A_short_burst_is_not_a_render_and_gpu_renders_count()
    {
        var d = new RenderDetector();
        d.Update(new RenderSample("Rhino", 0.9, 0), T0);
        d.Update(new RenderSample("Rhino", 0.1, 0), T0.AddSeconds(9));
        d.Update(new RenderSample("Rhino", 0.1, 0), T0.AddSeconds(30));
        Assert.Null(d.Current);

        d.Update(new RenderSample("Blender", 0.1, 0.99), T0.AddMinutes(1));
        d.Update(new RenderSample("Blender", 0.1, 0.99), T0.AddMinutes(2));
        Assert.Equal("Blender", d.Current!.App);
        var done = d.Update(null, T0.AddMinutes(5));                                // Blender closed: ends at once
        Assert.Equal("graphics card", done!.UsedMost);
    }

    [Fact]
    public void Render_history_keeps_the_newest_fifty()
    {
        var folder = Path.Combine(Path.GetTempPath(), "noctera-render-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new RenderWatchStore(folder);
            for (var i = 0; i < 55; i++) store.Add(new RenderSession("KeyShot", T0.AddHours(i), T0.AddHours(i).AddMinutes(10)));
            var h = store.LoadHistory();
            Assert.Equal(50, h.Count);
            Assert.Equal(T0.AddHours(54), h[0].Started);
            Assert.True(store.LoadSettings().Enabled);
        }
        finally { Directory.Delete(folder, true); }
    }
}
