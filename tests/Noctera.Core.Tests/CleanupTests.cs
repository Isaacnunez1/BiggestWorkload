using Noctera.Core.Cleanup;
using Xunit;

namespace Noctera.Core.Tests;

public class CleanupTests : IDisposable
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);
    private readonly string _root = Path.Combine(Path.GetTempPath(), "noctera-clean-" + Guid.NewGuid().ToString("N"));

    public CleanupTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, recursive: true);
    }

    private string Make(string relative, int bytes, double ageHours = 48)
    {
        var path = Path.Combine(_root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        File.SetLastWriteTimeUtc(path, Now.AddHours(-ageHours));
        return path;
    }

    private CleanupCategory Category(string id, params string[] roots) => new()
    {
        Id = id, Name = id, Description = "", MinimumAge = TimeSpan.FromDays(1),
        Roots = roots.Select(r => Path.Combine(_root, r)).ToList(),
    };

    [Fact]
    public async Task Estimates_and_cleans_only_old_files_inside_the_folder()
    {
        Make("cache/a.tmp", 100);
        Make("cache/deep/b.tmp", 200);
        var fresh = Make("cache/c.tmp", 50, ageHours: 1);
        var outside = Make("keep/d.txt", 400);

        var cleaner = new FileCleaner([Category("temp", "cache")], () => Now);
        var estimate = Assert.Single(await cleaner.EstimateAsync());
        Assert.Equal(300, estimate.Bytes);
        Assert.Equal(2, estimate.Files);

        var result = await cleaner.CleanAsync(["temp"]);
        Assert.Equal(300, result.BytesFreed);
        Assert.Equal(2, result.FilesRemoved);
        Assert.True(File.Exists(fresh));
        Assert.True(File.Exists(outside));
        Assert.True(Directory.Exists(Path.Combine(_root, "cache")), "The folder itself stays.");
        Assert.False(Directory.Exists(Path.Combine(_root, "cache", "deep")), "Emptied sub-folders go.");
    }

    [Fact]
    public async Task Unticked_categories_are_left_alone()
    {
        var a = Make("one/a.tmp", 10);
        var b = Make("two/b.tmp", 10);
        var cleaner = new FileCleaner([Category("one", "one"), Category("two", "two")], () => Now);
        await cleaner.CleanAsync(["one"]);
        Assert.False(File.Exists(a));
        Assert.True(File.Exists(b));
    }

    [Fact]
    public async Task Links_are_never_followed()
    {
        var precious = Make("personal/photo.jpg", 1000);
        Make("cache/a.tmp", 10);
        Directory.CreateSymbolicLink(Path.Combine(_root, "cache", "link"), Path.Combine(_root, "personal"));

        var cleaner = new FileCleaner([Category("temp", "cache")], () => Now);
        Assert.Equal(10, Assert.Single(await cleaner.EstimateAsync()).Bytes);
        await cleaner.CleanAsync(["temp"]);
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public async Task Wildcards_match_every_profile()
    {
        Make("Chrome/User Data/Default/Cache/Cache_Data/f_1", 10);
        Make("Chrome/User Data/Profile 1/Cache/Cache_Data/f_2", 20);
        var cookies = Make("Chrome/User Data/Default/Network/Cookies", 5);

        var cleaner = new FileCleaner([Category("browser", Path.Combine("Chrome", "User Data", "*", "Cache", "Cache_Data"))], () => Now);
        var estimate = Assert.Single(await cleaner.EstimateAsync());
        Assert.Equal(2, estimate.Folders.Count);
        Assert.Equal(30, estimate.Bytes);

        await cleaner.CleanAsync(["browser"]);
        Assert.True(File.Exists(cookies), "Only caches go; sign-ins stay.");
    }

    [Fact]
    public async Task Categories_for_apps_that_are_not_installed_are_not_listed()
    {
        Make("cache/a.tmp", 10);
        var cleaner = new FileCleaner([Category("temp", "cache"), Category("adobe", "Adobe/Media Cache")], () => Now);
        Assert.Equal(["temp"], (await cleaner.EstimateAsync()).Select(e => e.Category.Id));
    }

    [Fact]
    public void Personal_and_system_folders_are_protected()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Assert.True(FileCleaner.IsProtected(home));
        Assert.True(FileCleaner.IsProtected(Path.GetPathRoot(home)!));
        Assert.True(FileCleaner.IsProtected(Path.Combine(home, "Downloads")));
        Assert.True(FileCleaner.IsProtected(Path.Combine(home, "Downloads", "stuff")));
        Assert.False(FileCleaner.IsProtected(_root));
    }

    [Fact]
    public async Task Cleaning_a_protected_folder_is_refused()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var cleaner = new FileCleaner([new CleanupCategory { Id = "bad", Name = "bad", Description = "", Roots = [home] }], () => Now);
        await Assert.ThrowsAsync<InvalidOperationException>(() => cleaner.CleanAsync(["bad"]));
    }

    [Fact]
    public void Windows_catalog_only_points_inside_app_data_and_temp()
    {
        var local = Path.Combine(_root, "AppData", "Local");
        var roaming = Path.Combine(_root, "AppData", "Roaming");
        var temp = Path.Combine(local, "Temp");
        foreach (var category in CleanupCatalog.ForWindows(local, roaming, temp))
        foreach (var root in category.Roots)
            Assert.StartsWith(Path.Combine(_root, "AppData"), root);
    }
}
