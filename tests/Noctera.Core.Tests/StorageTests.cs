using Noctera.Core.Storage;
using Xunit;

namespace Noctera.Core.Tests;

public class StorageTests
{
    [Fact]
    public void Folders_add_up_their_contents_and_list_largest_first()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-storage-" + Guid.NewGuid().ToString("N"));
        void Make(string path, int bytes)
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllBytes(full, new byte[bytes]);
        }
        try
        {
            Make(Path.Combine("Renders", "a.png"), 5000);
            Make(Path.Combine("Renders", "Old", "b.exr"), 20000);
            Make(Path.Combine("Docs", "c.txt"), 100);
            Make("big.zip", 9000);
            for (var i = 0; i < 20; i++) Make(Path.Combine("Many", $"f{i}.txt"), 10 + i);

            var map = StorageMap.Scan(root);
            Assert.Equal(25000 + 100 + 9000 + Enumerable.Range(10, 20).Sum(), map.Bytes);
            Assert.Equal(["Renders", "big.zip", "Many", "Docs"], map.Children.Select(c => c.Name));
            var many = map.Children.Single(c => c.Name == "Many");
            Assert.Equal(20, many.Files);
            Assert.Equal(StorageMap.FilesKeptPerFolder, many.Children.Count);      // small files counted, not all listed

            var old = map.Children[0].Children.Single(c => c.Name == "Old");
            old.Remove();
            Assert.Equal(5000, map.Children[0].Bytes);
            Assert.Equal(9000 + 5000 + 100 + Enumerable.Range(10, 20).Sum(), map.Bytes);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Windows_programs_and_drives_are_never_offered_for_the_recycle_bin()
    {
        var sep = Path.DirectorySeparatorChar;
        var root = Path.GetPathRoot(Path.GetTempPath())!;
        string P(params string[] parts) => Path.Combine([root, .. parts]);
        var win = P("Windows");
        string[] guarded = [P("Program Files"), P("Users", "isaac", "AppData")];
        Assert.False(StorageMap.CanRecycle(root, win, guarded));
        Assert.False(StorageMap.CanRecycle(P("Windows", "System32"), win, guarded));
        Assert.False(StorageMap.CanRecycle(P("Program Files", "Rhino 8"), win, guarded));
        Assert.False(StorageMap.CanRecycle(P("Users", "isaac"), win, guarded));          // holds AppData
        Assert.True(StorageMap.CanRecycle(P("Users", "isaac", "Downloads"), win, guarded));
        Assert.True(StorageMap.CanRecycle(P("Renders") + sep, win, guarded));
    }
}
