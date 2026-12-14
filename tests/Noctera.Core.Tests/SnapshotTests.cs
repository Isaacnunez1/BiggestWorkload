using Noctera.Core.Snapshots;
using Xunit;

namespace Noctera.Core.Tests;

public class SnapshotTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "noctera-snap-" + Guid.NewGuid().ToString("N"));
    private readonly string _projects;
    private readonly SnapshotStore _store;
    private static readonly DateTime T0 = new(2026, 12, 11, 14, 0, 0);

    public SnapshotTests()
    {
        _projects = Path.Combine(_dir, "Projects");
        Directory.CreateDirectory(_projects);
        _store = new SnapshotStore(Path.Combine(_dir, "Snapshots"));
    }

    public void Dispose()
    {
        if (Directory.Exists(_dir)) Directory.Delete(_dir, true);
    }

    private string Save(string name, string content, DateTime? written = null)
    {
        var path = Path.Combine(_projects, name);
        File.WriteAllText(path, content);
        File.SetLastWriteTimeUtc(path, (written ?? DateTime.UtcNow).ToUniversalTime());
        return path;
    }

    [Theory]
    [InlineData(@"C:\Work\Pavilion.3dm", true)]
    [InlineData(@"C:\Work\Pavilion.gh", true)]
    [InlineData(@"C:\Work\Head.ZPR", true)]
    [InlineData(@"C:\Work\scene.blend", true)]
    [InlineData(@"C:\Work\scene.blend1", false)]
    [InlineData(@"C:\Work\Pavilion.3dmbak", false)]
    [InlineData(@"C:\Work\~$Pavilion.3dm", false)]
    [InlineData(@"C:\Program Files\Maxon ZBrush 2025\ZBrushData\QuickSave\QuickSave1.ZPR", false)]
    [InlineData(@"C:\Work\notes.txt", false)]
    public void Project_files_are_told_apart_from_backups_and_temporary_files(string path, bool expected) =>
        Assert.Equal(expected, SnapshotRules.IsProjectFile(path));

    [Fact]
    public async Task Each_save_is_kept_and_the_original_is_untouched()
    {
        var file = Save("Pavilion.3dm", "first", T0.AddHours(-1));
        Assert.Equal(SnapshotOutcome.Taken, await _store.TakeAsync(file, T0));
        File.WriteAllText(file, "second");
        File.SetLastWriteTimeUtc(file, T0.ToUniversalTime());
        Assert.Equal(SnapshotOutcome.Taken, await _store.TakeAsync(file, T0.AddMinutes(30)));

        var kept = Assert.Single(_store.List());
        Assert.Equal(file, kept.Source);
        Assert.Equal(["second", "first"], kept.Versions.Select(v => File.ReadAllText(v.Path)));
        Assert.Equal("second", File.ReadAllText(file));
    }

    [Fact]
    public async Task Copies_are_numbered_and_a_number_is_never_used_twice()
    {
        var file = Save("Tower massing.3dm", "a", T0.AddHours(-1));
        await _store.TakeAsync(file, T0);
        File.WriteAllText(file, "b");
        File.SetLastWriteTimeUtc(file, T0.ToUniversalTime());
        Assert.Equal(SnapshotOutcome.Taken, await _store.TakeAsync(file, T0.AddMinutes(4)));
        var copy = Path.Combine(_dir, "from-rhino.3dm");
        File.WriteAllText(copy, "c");
        _store.Adopt(file, copy, T0.AddMinutes(10));

        var kept = _store.List()[0];
        Assert.Equal(["Tower massing_003.3dm", "Tower massing_002.3dm", "Tower massing_001.3dm"], kept.Versions.Select(v => Path.GetFileName(v.Path)));
        Assert.Equal(T0.AddMinutes(10), kept.Versions[0].TakenAt);

        File.Delete(kept.Versions[0].Path.Replace("_003", "_001"));
        Assert.EndsWith("Tower massing_004.3dm", SnapshotStore.NextName(kept.Folder, file, ".3dm"));
    }

    [Fact]
    public void A_model_never_saved_is_numbered_as_Untitled()
    {
        var copy = Path.Combine(_dir, "from-rhino.3dm");
        File.WriteAllText(copy, "c");
        _store.Adopt(Path.Combine(_store.Root, "Rhino (not saved yet)", "Untitled.3dm"), copy, T0);
        Assert.Equal("Untitled_001.3dm", Path.GetFileName(_store.List()[0].Versions[0].Path));
    }

    [Fact]
    public void Copies_from_before_the_numbering_still_count()
    {
        var folder = Path.Combine(_store.Root, "Pavilion.3dm-OLD");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "source.txt"), Path.Combine(_projects, "Pavilion.3dm"));
        File.WriteAllText(Path.Combine(folder, "2026-12-10 09-30-00.3dm"), "old");
        var v = Assert.Single(_store.List()[0].Versions);
        Assert.Equal(new DateTime(2026, 12, 10, 9, 30, 0), v.TakenAt);
    }

    [Fact]
    public void A_new_model_saved_under_a_name_keeps_its_copies_in_order()
    {
        var untitled = Path.Combine(_store.Root, "Rhino (not saved yet)", "Untitled 2.3dm");
        for (var i = 1; i <= 3; i++)
        {
            var copy = Path.Combine(_dir, $"c{i}.3dm");
            File.WriteAllText(copy, $"v{i}");
            _store.Adopt(untitled, copy, T0.AddMinutes(5 * i));
        }
        var pavilion = Path.Combine(_projects, "Pavilion.3dm");
        Assert.Equal(3, _store.MoveCopies(untitled, pavilion));
        var file = Assert.Single(_store.List());
        Assert.Equal(pavilion, file.Source);
        Assert.Equal(["Pavilion_003.3dm", "Pavilion_002.3dm", "Pavilion_001.3dm"], file.Versions.Select(v => Path.GetFileName(v.Path)));
        Assert.Equal("v1", File.ReadAllText(file.Versions[2].Path));
        Assert.Equal(T0.AddMinutes(15), file.Versions[0].TakenAt);
        // The next copy goes on from there.
        File.WriteAllText(pavilion, "v4");
        _store.TakeAsync(pavilion, T0.AddMinutes(20)).GetAwaiter().GetResult();
        Assert.Equal("Pavilion_004.3dm", Path.GetFileName(_store.List()[0].Versions[0].Path));
    }

    [Fact]
    public void The_copies_folder_holds_only_copies()
    {
        var file = Path.Combine(_projects, "Pavilion.3dm");
        File.WriteAllText(file, "v1");
        _store.TakeAsync(file, T0).GetAwaiter().GetResult();
        var folder = _store.List()[0].Folder;
        Assert.Equal(["Pavilion_001.3dm"], Directory.GetFiles(folder).Select(Path.GetFileName));
        // Notes an earlier version left beside the copies are moved away.
        File.WriteAllText(Path.Combine(folder, "source.txt"), file);
        File.WriteAllText(Path.Combine(folder, "last-write.txt"), "1");
        Assert.Equal(file, _store.List()[0].Source);
        Assert.Equal(["Pavilion_001.3dm"], Directory.GetFiles(folder).Select(Path.GetFileName));
    }

    [Fact]
    public async Task An_unchanged_file_is_not_copied_again()
    {
        var file = Save("scene.blend", "x", T0.AddHours(-1));
        await _store.TakeAsync(file, T0);
        Assert.Equal(SnapshotOutcome.Unchanged, await _store.TakeAsync(file, T0.AddHours(2)));
        Assert.Single(_store.List()[0].Versions);
    }

    [Fact]
    public async Task Old_copies_thin_to_one_a_day_then_one_a_week()
    {
        var file = Save("Pavilion.3dm", "v", T0.AddDays(-100));
        var times = new List<DateTime>();
        // Two saves a day for 60 days, plus three in the last few hours.
        for (var d = 60; d >= 1; d--) { times.Add(T0.AddDays(-d).AddHours(-3)); times.Add(T0.AddDays(-d)); }
        times.AddRange([T0.AddHours(-3), T0.AddHours(-2), T0.AddHours(-1)]);
        var i = 0;
        foreach (var t in times)
        {
            File.WriteAllText(file, "v" + i);
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(-1000 + i++));
            await _store.TakeAsync(file, t);
        }

        _store.Prune(T0, long.MaxValue);
        var versions = _store.List()[0].Versions;
        var recent = versions.Count(v => T0 - v.TakenAt <= TimeSpan.FromDays(1));
        var month = versions.Where(v => T0 - v.TakenAt > TimeSpan.FromDays(1) && T0 - v.TakenAt <= TimeSpan.FromDays(30)).ToList();
        var older = versions.Where(v => T0 - v.TakenAt > TimeSpan.FromDays(30)).ToList();
        Assert.Equal(4, recent);                                  // every copy from the last day (incl. the one at exactly a day)
        Assert.Equal(month.Count, month.Select(v => v.TakenAt.Date).Distinct().Count()); // one a day
        Assert.InRange(older.Count, 4, 6);                        // about one a week for days 31 to 60
    }

    [Fact]
    public async Task Over_the_budget_the_oldest_go_but_never_a_files_newest_copy()
    {
        var a = Save("a.3dm", new string('a', 1000), T0.AddDays(-10));
        var b = Save("b.3dm", new string('b', 1000), T0.AddDays(-10));
        for (var h = 5; h >= 0; h--)
            foreach (var f in new[] { a, b })
            {
                File.WriteAllText(f, new string('x', 1000) + h);
                File.SetLastWriteTimeUtc(f, DateTime.UtcNow.AddMinutes(-h * 30 - (f == a ? 1 : 2)));
                await _store.TakeAsync(f, T0.AddHours(-h));
            }

        _store.Prune(T0, budgetBytes: 1);
        var files = _store.List();
        Assert.Equal(2, files.Count);
        Assert.All(files, f => Assert.Single(f.Versions));
        Assert.All(files, f => Assert.Equal(T0, f.Versions[0].TakenAt));
    }

    [Fact]
    public async Task Restoring_puts_a_copy_beside_the_original_without_replacing_it()
    {
        var file = Save("Pavilion.3dm", "old", T0.AddHours(-1));
        await _store.TakeAsync(file, T0);
        File.WriteAllText(file, "new");
        var kept = _store.List()[0];
        var restored = _store.RestoreCopy(kept, kept.Versions[0]);
        Assert.Equal("new", File.ReadAllText(file));
        Assert.Equal("old", File.ReadAllText(restored));
        Assert.Equal(_projects, Path.GetDirectoryName(restored));
        Assert.Equal("Pavilion_001.3dm", Path.GetFileName(restored));
        Assert.NotEqual(restored, _store.RestoreCopy(kept, kept.Versions[0])); // a second restore gets its own name
    }

    [Theory]
    [InlineData(@"C:\Users\isaac\Desktop\Pavilion.3dm", false)]
    [InlineData(@"D:\Clients\Windows\Facade windows.3dm", false)]
    [InlineData(@"E:\Temp\study.zpr", true)]
    [InlineData(@"C:\Windows\System32\x.3dm", true)]
    [InlineData(@"C:\Program Files\Rhino 8\Samples\Teapot.3dm", true)]
    [InlineData(@"C:\Users\isaac\AppData\Local\Temp\RhinoAutoSave.3dm", true)]
    [InlineData(@"D:\$Recycle.Bin\S-1-5\$R1.3dm", true)]
    [InlineData(@"D:\Projects\Temp\idea.3dm", false)]
    public void Watching_everywhere_skips_system_and_app_places(string path, bool skipped) =>
        Assert.Equal(skipped, SnapshotPlaces.IsSkippedWhenEverywhere(path));

    [Fact]
    public void Files_open_or_opened_on_this_pc_count_as_mine()
    {
        string[] titles = ["Pavilion facade.3dm (1.2 GB) - Rhino 8 Commercial - [Perspective]", "ZBrush 2024 - Bust study", "Inbox - Outlook"];
        string[] recent = ["Ring band.3dm"];
        Assert.True(SnapshotOwnership.IsMine(@"Z:\Clients\Pavilion facade.3dm", titles, recent));
        Assert.True(SnapshotOwnership.IsMine(@"Z:\Sculpt\Bust study.zpr", titles, recent));
        Assert.True(SnapshotOwnership.IsMine(@"Z:\Jewelry\Ring band.3dm", titles, recent));
        Assert.False(SnapshotOwnership.IsMine(@"Z:\Clients\Lobby.3dm", titles, recent));      // a colleague's save
        Assert.False(SnapshotOwnership.IsMine(@"Z:\Clients\Pavilion.3dm", titles, recent));   // only part of a name
        Assert.False(SnapshotOwnership.IsMine(@"Z:\Clients\facade.3dm", titles, recent));
        Assert.True(SnapshotOwnership.IsMine(@"Z:\Shots\scene.blend", ["Blender [Z:\\Shots\\scene.blend]"], []));
        Assert.True(SnapshotOwnership.IsMine(@"Z:\Art\poster.psd", ["poster.psd @ 66.7% (Layer 1, RGB/8)"], []));
        Assert.False(SnapshotOwnership.IsMine(@"Z:\Clients\Inbox.3dm", titles, recent));      // too short to trust without .3dm
    }
}
