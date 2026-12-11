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

    [Theory]
    [InlineData("Rhino 8", "Rhino")]
    [InlineData("Rhinoceros 7", "Rhino")]
    [InlineData("Maxon ZBrush 2025", "ZBrush")]
    [InlineData("ZBrush 2024", "ZBrush")]
    [InlineData("Autodesk Maya 2025", "Maya")]
    [InlineData("Maxon Cinema 4D 2025", "Cinema 4D")]
    [InlineData("SketchUp 2024", "SketchUp")]
    [InlineData("Adobe Substance 3D Painter", "Substance 3D Painter")]
    [InlineData("SOLIDWORKS 2024 SP3", "SolidWorks")]
    [InlineData("Unity 2022.3.20f1", "Unity")]
    public void Three_d_apps_are_recognised(string installedName, string app)
    {
        var found = Assert.Single(AppCatalog.Recognise([installedName]));
        Assert.Equal(app, found.Name);
        Assert.Equal(AppCategory.ThreeD, found.Category);
    }

    [Theory]
    [InlineData("Unity Hub")]
    [InlineData("Steamworks Common Redistributables")]
    [InlineData("Rhinestone Editor")]
    public void Look_alikes_are_not_recognised(string installedName) =>
        Assert.Empty(AppCatalog.Recognise([installedName]));

    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0);

    [Fact]
    public void The_app_open_right_now_is_the_main_one()
    {
        var apps = AppCatalog.Merge(
            AppCatalog.Recognise(["Blender 4.2", "Rhino 8", "Maxon ZBrush 2025"]),
            [@"C:\Program Files\Maxon ZBrush 2025\ZBrush.exe"],
            [new AppCatalog.Usage(@"C:\Program Files\Rhino 8\System\Rhino.exe", Now.AddHours(-2), TimeSpan.FromHours(300), 400)]);
        Assert.Equal("ZBrush", AppCatalog.MainCreativeApp(apps, Now)!.Name);
        Assert.True(apps.Single(a => a.Name == "ZBrush").IsRunning);
    }

    [Fact]
    public void Otherwise_the_most_recently_used_app_is_the_main_one()
    {
        var apps = AppCatalog.Merge(
            AppCatalog.Recognise(["Blender 4.2", "Rhino 8"]),
            [],
            [
                new AppCatalog.Usage(@"C:\Program Files\Blender Foundation\Blender 4.2\blender.exe", Now.AddDays(-20), TimeSpan.FromHours(500), 900),
                new AppCatalog.Usage(@"C:\Program Files\Rhino 8\System\Rhino.exe", Now.AddDays(-1), TimeSpan.FromHours(40), 60),
            ]);
        var main = AppCatalog.MainCreativeApp(apps, Now)!;
        Assert.Equal("Rhino", main.Name);
        Assert.Equal(@"C:\Program Files\Rhino 8\System\Rhino.exe", main.ExePath);
    }

    [Fact]
    public void Apps_seen_in_use_count_even_without_an_installer_entry()
    {
        var apps = AppCatalog.Merge([], [], [new AppCatalog.Usage(@"D:\Tools\Houdini\bin\houdinifx.exe", Now.AddDays(-3), TimeSpan.FromHours(2), 5)]);
        Assert.Equal("Houdini", Assert.Single(apps).Name);
    }

    [Fact]
    public void Switching_from_zbrush_to_rhino_makes_rhino_the_main_app()
    {
        var zbrush = @"C:\Program Files\Maxon ZBrush 2025\ZBrush.exe";
        var rhino = @"C:\Program Files\Rhino 8\System\Rhino.exe";
        var apps = AppCatalog.Merge(AppCatalog.Recognise(["Rhino 8", "Maxon ZBrush 2025"]), [zbrush], []);
        Assert.Equal("ZBrush", AppCatalog.MainCreativeApp(apps, Now)!.Name);

        apps = AppCatalog.WithRunning(apps, [], Now.AddMinutes(5));          // ZBrush closed
        Assert.Equal("ZBrush", AppCatalog.MainCreativeApp(apps, Now)!.Name);
        Assert.False(apps.Single(a => a.Name == "ZBrush").IsRunning);

        apps = AppCatalog.WithRunning(apps, [rhino], Now.AddMinutes(6));     // Rhino opened
        Assert.Equal("Rhino", AppCatalog.MainCreativeApp(apps, Now)!.Name);

        apps = AppCatalog.WithRunning(apps, [rhino, zbrush], Now.AddMinutes(9)); // ZBrush opened again alongside
        Assert.Equal("ZBrush", AppCatalog.MainCreativeApp(apps, Now)!.Name);

        apps = AppCatalog.WithRunning(apps, [rhino], Now.AddMinutes(12));    // ZBrush closed, Rhino still open
        Assert.Equal("Rhino", AppCatalog.MainCreativeApp(apps, Now)!.Name);
    }

    [Fact]
    public void An_app_opened_between_scans_is_added()
    {
        var apps = AppCatalog.WithRunning([], [@"D:\Portable\blender.exe"], Now);
        Assert.Equal("Blender", Assert.Single(apps).Name);
        Assert.True(apps[0].IsRunning);
    }

    [Fact]
    public void Games_are_never_the_main_creative_app()
    {
        var apps = AppCatalog.Merge(AppCatalog.Recognise(["Steam", "Blender 4.2"]), [@"C:\Steam\steam.exe"], []);
        Assert.Equal("Blender", AppCatalog.MainCreativeApp(apps, Now)!.Name);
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

    [Theory]
    [InlineData("32.0.15.6094", "560.94")]
    [InlineData("31.0.15.5222", "552.22")]
    [InlineData("32.0.15.6614", "566.14")]
    [InlineData("", null)]
    public void Nvidia_release_numbers_come_from_the_windows_version(string version, string? release) =>
        Assert.Equal(release, Noctera.Core.Doctor.NvidiaDriver.Release(version));

    [Fact]
    public void Creators_with_a_few_months_old_nvidia_driver_hear_about_studio_drivers()
    {
        var today = new DateTime(2026, 12, 11);
        var p = SampleProfiles.HealthyDesktop(today) with
        {
            Gpus = [new GpuInfo { Name = "NVIDIA GeForce RTX 4090", Vendor = GpuVendor.Nvidia, IsDiscrete = true, DriverVersion = "32.0.15.6094", DriverDate = today.AddDays(-90) }],
        };
        var findings = new Noctera.Core.Doctor.DoctorEngine(Noctera.Core.Doctor.RuleSet.BuiltIn()).Examine(p, today);
        var f = Assert.Single(findings, f => f.RuleId == "gpu-studio-driver");
        Assert.Equal("NVIDIA driver 560.94 is 90 days old", f.Title);
        Assert.DoesNotContain(findings, f => f.RuleId == "gpu-driver-old");
    }
}
