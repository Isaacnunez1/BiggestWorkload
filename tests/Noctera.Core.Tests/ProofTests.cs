using Xunit;
using Noctera.Core.Hardware;
using Noctera.Core.Proof;

namespace Noctera.Core.Tests;

public class ProofTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "noctera-proof-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, true);
    }

    private static ProofReading Reading(double startup, double render, double memory) => new()
    {
        Values = { [ProofMetric.Startup] = startup, [ProofMetric.CpuRender] = render, [ProofMetric.Memory] = memory },
    };

    [Fact]
    public void Lower_times_and_higher_speeds_both_count_as_better()
    {
        var changes = ProofComparison.Compare(Reading(30, 2.0, 40), Reading(24, 2.0, 60));
        Assert.Equal(ProofTrend.Better, changes.Single(c => c.Metric.Id == ProofMetric.Startup).Trend);
        Assert.Equal(20, changes.Single(c => c.Metric.Id == ProofMetric.Startup).PercentBetter, 3);
        Assert.Equal(ProofTrend.Same, changes.Single(c => c.Metric.Id == ProofMetric.CpuRender).Trend);
        Assert.Equal(50, changes.Single(c => c.Metric.Id == ProofMetric.Memory).PercentBetter, 3);
    }

    [Fact]
    public void Small_differences_are_noise_and_big_slowdowns_are_worse()
    {
        var changes = ProofComparison.Compare(Reading(30, 2.0, 40), Reading(30.6, 2.6, 39.5));
        Assert.Equal(ProofTrend.Same, changes.Single(c => c.Metric.Id == ProofMetric.Startup).Trend);
        Assert.Equal(ProofTrend.Worse, changes.Single(c => c.Metric.Id == ProofMetric.CpuRender).Trend);
        Assert.Equal(ProofTrend.Same, changes.Single(c => c.Metric.Id == ProofMetric.Memory).Trend);
    }

    [Fact]
    public void Metrics_missing_from_either_reading_are_left_out()
    {
        var before = new ProofReading { Values = { [ProofMetric.CpuRender] = 2 } };
        var after = Reading(25, 1.9, 50);
        Assert.Equal([ProofMetric.CpuRender], ProofComparison.Compare(before, after).Select(c => c.Metric.Id));
    }

    [Fact]
    public void App_renders_in_different_apps_are_not_compared()
    {
        var before = new ProofReading { Values = { [ProofMetric.AppRender] = 60 }, Context = { ["app"] = "Blender" } };
        var after = new ProofReading { Values = { [ProofMetric.AppRender] = 30 }, Context = { ["app"] = "Other" } };
        Assert.Empty(ProofComparison.Compare(before, after));
    }

    [Fact]
    public async Task Readings_are_kept_oldest_first()
    {
        var store = new ProofStore(Path.Combine(_folder, "proof.json"));
        Assert.Empty(await store.ListAsync());
        await store.AddAsync(Reading(30, 2, 40) with { TakenAt = DateTimeOffset.Now });
        await store.AddAsync(Reading(25, 2, 60) with { TakenAt = DateTimeOffset.Now.AddDays(-1) });
        var list = await store.ListAsync();
        Assert.Equal([25.0, 30.0], list.Select(r => r[ProofMetric.Startup]!.Value));
    }

    [Fact]
    public async Task A_damaged_file_reads_as_empty()
    {
        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, "proof.json");
        await File.WriteAllTextAsync(file, "{ not json");
        Assert.Empty(await new ProofStore(file).ListAsync());
    }

    [Fact]
    public void Benchmarks_return_sensible_numbers()
    {
        var render = Benchmarks.CpuRender(runs: 1, width: 320, height: 180);
        Assert.InRange(render, 0.0001, 30);
        var memory = Benchmarks.MemoryCopy(runs: 1, megabytes: 16);
        Assert.InRange(memory, 0.1, 2000);
    }

    private sealed class FakeProbe : IProofProbe
    {
        public Task<StartupTiming?> StartupAsync(CancellationToken ct) =>
            Task.FromResult<StartupTiming?>(new StartupTiming(DateTimeOffset.Now.AddHours(-1), 21.34));
        public bool CanRenderIn(InstalledApp app) => app.Name == "Blender";
        public Task<double?> AppRenderSecondsAsync(InstalledApp app, CancellationToken ct) => Task.FromResult<double?>(48.26);
        public Task<double> RunAsync(Func<double> benchmark, CancellationToken ct) => Task.FromResult(1.234);
    }

    [Fact]
    public async Task A_reading_records_every_metric_and_the_pc_as_it_was()
    {
        var pc = SampleProfiles.CreatorDesktop(DateTime.Today);
        var steps = new List<string>();
        var reading = await new ProofRunner(new FakeProbe()).TakeAsync(pc, new SyncProgress(steps), startupApps: 9);
        Assert.Equal(21.3, reading[ProofMetric.Startup]);
        Assert.Equal(60, reading[ProofMetric.Refresh]);
        Assert.Equal(9, reading[ProofMetric.StartupApps]);
        Assert.Equal(90, reading[ProofMetric.FreeSpace]);
        Assert.Equal(48.3, reading[ProofMetric.AppRender]);
        Assert.Equal("Blender", reading.Context["app"]);
        Assert.Equal("4800", reading.Context["memoryMts"]);
        Assert.Equal("60", reading.Context["displayHz"]);
        Assert.Contains("Rendering a test scene in Blender", steps);
    }

    [Fact]
    public void Fixes_show_up_as_plain_before_and_after_numbers()
    {
        var before = new ProofReading { Values = { [ProofMetric.Refresh] = 60, [ProofMetric.StartupApps] = 14, [ProofMetric.FreeSpace] = 41 } };
        var after = new ProofReading { Values = { [ProofMetric.Refresh] = 165, [ProofMetric.StartupApps] = 6, [ProofMetric.FreeSpace] = 41.5 } };
        var changes = ProofComparison.Compare(before, after).ToDictionary(c => c.Metric.Id);
        Assert.Equal(ProofTrend.Better, changes[ProofMetric.Refresh].Trend);
        Assert.Equal(ProofTrend.Better, changes[ProofMetric.StartupApps].Trend);
        Assert.Equal(ProofTrend.Same, changes[ProofMetric.FreeSpace].Trend);
        Assert.Equal("165 Hz", ProofMetric.Get(ProofMetric.Refresh).FormatValue(165));
        Assert.Equal("1 app", ProofMetric.Get(ProofMetric.StartupApps).FormatValue(1));
    }

    private sealed class SyncProgress(List<string> steps) : IProgress<string>
    {
        public void Report(string value) => steps.Add(value);
    }
}
