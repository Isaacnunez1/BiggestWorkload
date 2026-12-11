using Noctera.Core.Doctor;
using Noctera.Core.Hardware;
using Noctera.Core.Restore;
using Xunit;

namespace Noctera.Core.Tests;

public class HardwareTests
{
    [Theory]
    [InlineData("NVIDIA GeForce RTX 4070", GpuVendor.Nvidia, true)]
    [InlineData("AMD Radeon RX 7800 XT", GpuVendor.Amd, true)]
    [InlineData("AMD Radeon(TM) Graphics", GpuVendor.Amd, false)]
    [InlineData("AMD Radeon 780M Graphics", GpuVendor.Amd, false)]
    [InlineData("Intel(R) Arc(TM) A770 Graphics", GpuVendor.Intel, true)]
    [InlineData("Intel(R) Arc(TM) Graphics", GpuVendor.Intel, false)]
    [InlineData("Intel(R) UHD Graphics 770", GpuVendor.Intel, false)]
    [InlineData("Microsoft Basic Display Adapter", GpuVendor.Unknown, false)]
    public void Gpus_are_classified(string name, GpuVendor vendor, bool discrete)
    {
        Assert.Equal(vendor, GpuClassifier.Vendor(name));
        Assert.Equal(discrete, GpuClassifier.IsDiscrete(name));
    }

    [Fact]
    public void Apps_are_recognised_once_each()
    {
        var apps = AppCatalog.Recognise(["Blender 4.2", "Blender 4.3", "Steam", "Adobe Photoshop 2025", "7-Zip 24.08"]);
        Assert.Equal(["Blender", "Photoshop", "Steam"], apps.Select(a => a.Name));
    }
}

public class RestoreTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "noctera-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder)) Directory.Delete(_folder, recursive: true);
    }

    private sealed class FakeHandler : IFixHandler
    {
        public int Value = 60;
        public string Action => "fake";

        public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default)
        {
            var before = Value;
            Value = 165;
            return Task.FromResult(new RestorePoint
            {
                Action = Action, Title = "Fake", Change = $"{before} → {Value}",
                Previous = new Dictionary<string, string> { ["value"] = before.ToString() },
            });
        }

        public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
        {
            Value = int.Parse(point.Previous["value"]);
            return Task.CompletedTask;
        }
    }

    private static Finding FakeFinding() => new()
    {
        RuleId = "r", Subject = "system", Impact = Impact.Major, Title = "t", Explanation = "e",
        Fix = new Fix { Kind = FixKind.Automatic, Label = "Refine", Action = "fake" },
        Facts = new Dictionary<string, object?>(),
    };

    [Fact]
    public async Task Apply_saves_a_restore_point_and_undo_puts_it_back()
    {
        var store = new RestorePointStore(_folder);
        var handler = new FakeHandler();
        var runner = new FixRunner([handler], store);

        Assert.True(runner.CanApply(FakeFinding()));
        await runner.ApplyAsync(FakeFinding());
        Assert.Equal(165, handler.Value);

        var point = Assert.Single(await store.ListAsync());
        Assert.Equal("60 → 165", point.Change);
        Assert.Null(point.UndoneAt);

        await runner.UndoAsync(point);
        Assert.Equal(60, handler.Value);
        Assert.NotNull(Assert.Single(await store.ListAsync()).UndoneAt);
    }

    [Fact]
    public async Task A_damaged_file_does_not_hide_the_others()
    {
        var store = new RestorePointStore(_folder);
        await store.SaveAsync(new RestorePoint { Action = "fake", Title = "Good", Change = "a → b" });
        await File.WriteAllTextAsync(Path.Combine(_folder, "broken.json"), "{ not json");
        Assert.Equal("Good", Assert.Single(await store.ListAsync()).Title);
    }

    [Fact]
    public void Guides_and_manual_fixes_cannot_be_applied_automatically()
    {
        var runner = new FixRunner([new FakeHandler()], new RestorePointStore(_folder));
        Assert.False(runner.CanApply(FakeFinding() with { Fix = new Fix { Kind = FixKind.Guide, Label = "Guide me", Action = "fake" } }));
    }
}
