using Noctera.Core.Cleanup;
using Xunit;

namespace Noctera.Core.Tests;

public class LeftoverTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "noctera-left-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Make(string relative, int bytes = 10)
    {
        var path = Path.Combine(_root, relative.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[bytes]);
        return path;
    }

    private LeftoverPlaces Places() => new(
        Path.Combine(_root, "Local"), Path.Combine(_root, "Temp"), Path.Combine(_root, "Public"), Path.Combine(_root, "Docs"),
        [Path.Combine(_root, "Work")], Path.Combine(_root, "tmp"));

    [Fact]
    public void Backups_autosaves_and_caches_are_found_and_projects_are_not()
    {
        var bak = Make(@"Work/Pavilion/Pavilion.3dmbak", 300);
        var blend1 = Make(@"Docs/Blender/scene.blend1");
        var blend2 = Make(@"Docs/Blender/scene.blend2");
        var rhinoAuto = Make(@"Temp/RhinoAutoSave_12.3dm");
        var quit = Make(@"Temp/quit.blend");
        var auto = Make(@"Temp/1234_autosave.blend");
        var quick = Make(@"Public/ZBrushData2024/QuickSave/QuickSave3.ZPR", 500);
        var render = Make(@"tmp/0001.png");
        Make(@"Local/UnrealEngine/Common/DerivedDataCache/a/b.udd", 2000);
        // Projects and other files that must never be listed:
        Make(@"Work/Pavilion/Pavilion.3dm");
        Make(@"Docs/Blender/scene.blend");
        Make(@"Temp/report.3dm");
        Make(@"Public/ZBrushData2024/QuickSave/readme.txt");
        Make(@"tmp/notes.txt");

        var found = CreativeLeftovers.Find(Places());
        var paths = found.Where(f => !f.IsFolder).Select(f => f.Path).ToHashSet();
        Assert.Equal(new HashSet<string> { bak, blend1, blend2, rhinoAuto, quit, auto, quick, render }, paths);

        var cache = Assert.Single(found, f => f.IsFolder);
        Assert.Equal(CreativeLeftovers.UnrealCache, cache.Kind);
        Assert.Equal(2000, cache.Bytes);
        Assert.Equal(CreativeLeftovers.RhinoBackup, found.Single(f => f.Path == bak).Kind);
    }

    [Fact]
    public void Nothing_is_found_where_there_is_nothing()
    {
        Directory.CreateDirectory(_root);
        Assert.Empty(CreativeLeftovers.Find(Places()));
    }

    [Fact]
    public void Linked_folders_are_not_followed()
    {
        var outside = Path.Combine(_root, "Elsewhere");
        Make(@"Elsewhere/kept.3dmbak");
        Directory.CreateDirectory(Path.Combine(_root, "Work"));
        try { Directory.CreateSymbolicLink(Path.Combine(_root, "Work", "link"), outside); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // no symlink rights here
        Assert.Empty(CreativeLeftovers.Find(Places() with { ProjectFolders = [Path.Combine(_root, "Work")] }));
    }
}
