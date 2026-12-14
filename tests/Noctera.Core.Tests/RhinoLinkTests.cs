using Noctera.Core.Snapshots;
using Xunit;

namespace Noctera.Core.Tests;

public class RhinoLinkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "noctera-rhino-" + Guid.NewGuid().ToString("N"));
    public void Dispose() { if (Directory.Exists(_dir)) Directory.Delete(_dir, true); }

    [Fact]
    public void A_request_is_written_whole_and_reads_back()
    {
        var path = RhinoLink.WriteRequest(_dir, "Rhino stopped responding", [@"C:\p\Pavilion.3dm", @"D:\x\Site.3dm"], new DateTime(2026, 12, 14, 15, 0, 0));
        Assert.False(File.Exists(path + ".part"));
        var l = RhinoLink.Parse(File.ReadAllText(path));
        Assert.Equal("Rhino stopped responding", Assert.Single(l["reason"]));
        Assert.Equal([@"C:\p\Pavilion.3dm", @"D:\x\Site.3dm"], l["only"]);
    }

    [Fact]
    public void Running_plugins_are_listed_and_ones_whose_Rhino_closed_are_cleared()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "plugin-100.txt"), "pid: 100\nrhino: 8.26\nruntime: net7\ndoc: C:\\p\\Pavilion.3dm\n");
        File.WriteAllText(Path.Combine(_dir, "plugin-200.txt"), "pid: 200\nrhino: 7.36\nruntime: net48\n");
        var p = Assert.Single(RhinoLink.Running(_dir, pid => pid == 100));
        Assert.Equal("8.26", p.Rhino);
        Assert.Equal(@"C:\p\Pavilion.3dm", Assert.Single(p.Docs));
        Assert.False(File.Exists(Path.Combine(_dir, "plugin-200.txt")));
    }

    [Fact]
    public void A_finished_copy_is_adopted_into_the_store_and_an_untitled_model_gets_a_place()
    {
        var copies = RhinoLink.Copies(_dir);
        Directory.CreateDirectory(copies);
        File.WriteAllBytes(Path.Combine(copies, "a.3dm"), [1, 2, 3]);
        File.WriteAllBytes(Path.Combine(copies, "b.3dm"), [4]); // still being written: no note yet
        File.WriteAllText(Path.Combine(copies, "a.txt"), RhinoLink.Format([("source", @"C:\p\Pavilion.3dm"), ("name", "Pavilion.3dm"), ("reason", "Before BooleanUnion"), ("at", "2026-12-14T15:00:00Z")]));
        var c = Assert.Single(RhinoLink.Waiting(_dir));
        Assert.Equal("Before BooleanUnion", c.Reason);

        var store = new SnapshotStore(Path.Combine(_dir, "store"));
        Assert.Equal(SnapshotOutcome.Taken, store.Adopt(RhinoLink.SourceFor(c, store.Root), c.File, c.At));
        Assert.False(File.Exists(c.File));
        var f = Assert.Single(store.List());
        Assert.Equal(@"C:\p\Pavilion.3dm", f.Source);

        var untitled = c with { Source = "", Name = "Untitled.3dm" };
        Assert.EndsWith(Path.Combine("Rhino (not saved yet)", "Untitled.3dm"), RhinoLink.SourceFor(untitled, store.Root));
    }

    [Fact]
    public void Crash_backups_skips_and_models_never_saved_go_both_ways()
    {
        var path = RhinoLink.WriteRequest(_dir, "Every 10 minutes", [], DateTime.Now, skip: [@"C:\p\Reference.3dm"]);
        var l = RhinoLink.Parse(File.ReadAllText(path));
        Assert.Equal("auto", Assert.Single(l["kind"]));
        Assert.Equal(@"C:\p\Reference.3dm", Assert.Single(l["skip"]));
        Assert.Empty(l["only"]);
        Assert.Equal("crash", Assert.Single(RhinoLink.Parse(File.ReadAllText(RhinoLink.WriteRequest(_dir, "Rhino stopped responding", [], DateTime.Now, crash: true)))["kind"]));

        File.WriteAllText(Path.Combine(_dir, "plugin-100.txt"), "pid: 100\nrhino: 8.26\nruntime: net7\nnew: Untitled.3dm\n");
        Assert.Equal("Untitled.3dm", Assert.Single(Assert.Single(RhinoLink.Running(_dir, _ => true)).New));

        var copies = RhinoLink.Copies(_dir);
        Directory.CreateDirectory(copies);
        File.WriteAllBytes(Path.Combine(copies, "c.3dm"), [1]);
        File.WriteAllText(Path.Combine(copies, "c.txt"), RhinoLink.Format([("source", ""), ("name", "Untitled.3dm"), ("reason", "Before Make2D"), ("kind", "crash"), ("at", "2026-12-14T15:00:00Z")]));
        var c = Assert.Single(RhinoLink.Waiting(_dir));
        Assert.True(c.Crash);
        Assert.Equal(RhinoLink.NotSaved(@"C:\Snapshots", "Untitled.3dm"), RhinoLink.SourceFor(c, @"C:\Snapshots"));
    }

    [Fact]
    public void A_model_named_for_the_first_time_is_read_back()
    {
        var dir = Path.Combine(_dir, "renames");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "a.txt"), "from: Untitled.3dm\nto: D:\\Work\\Pavilion.3dm\n");
        File.WriteAllText(Path.Combine(dir, "b.part"), "from: Untitled 2.3dm\n"); // still being written
        var r = Assert.Single(RhinoLink.Renamed(_dir));
        Assert.Equal("Untitled.3dm", r.From);
        Assert.Equal(@"D:\Work\Pavilion.3dm", r.To);
    }
}
