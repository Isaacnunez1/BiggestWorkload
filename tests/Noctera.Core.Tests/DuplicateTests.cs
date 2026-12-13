using Xunit;
using Noctera.Core.Storage;

namespace Noctera.Core.Tests;

public class DuplicateTests
{
    private static byte[] Bytes(int size, int seed)
    {
        var b = new byte[size];
        new Random(seed).NextBytes(b);
        return b;
    }

    [Fact]
    public void Finds_identical_files_only_and_skips_small_and_excluded_ones()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-dup-" + Guid.NewGuid().ToString("N"));
        try
        {
            void Write(string rel, byte[] data)
            {
                var f = Path.Combine(root, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                File.WriteAllBytes(f, data);
            }
            var render = Bytes(1_500_000, 1);
            Write(@"Documents/render.png", render);
            Write(@"Downloads/render (1).png", render);
            Write(@"Desktop/render copy.png", render);
            // Same size, same first 64 KB, different ending: not a duplicate.
            var nearly = (byte[])render.Clone();
            nearly[^1] ^= 0xFF;
            Write(@"Downloads/render-edited.png", nearly);
            // Same contents but under the minimum.
            Write(@"Documents/small.txt", Bytes(1000, 2));
            Write(@"Downloads/small.txt", Bytes(1000, 2));
            // Noctera's own project copies are meant to be copies.
            Write(@"Snapshots/render.png", render);

            var sets = DuplicateFinder.Find([root], skip: [Path.Combine(root, "Snapshots")]);

            var set = Assert.Single(sets);
            Assert.Equal(3, set.Files.Count);
            Assert.Equal(1_500_000L * 2, set.Wasted);
            Assert.DoesNotContain(set.Files, f => f.Path.Contains("edited") || f.Path.Contains("Snapshots"));

            // A copy can be removed while another is still there; never the last one.
            Assert.True(DuplicateFinder.SafeToRemove(set, set.Files[1]));
            File.Delete(set.Files[0].Path);
            File.Delete(set.Files[2].Path);
            Assert.False(DuplicateFinder.SafeToRemove(set, set.Files[1]));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Small_duplicates_are_found_when_the_minimum_allows()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-dup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllBytes(Path.Combine(root, "a.txt"), Bytes(5000, 3));
            File.WriteAllBytes(Path.Combine(root, "b.txt"), Bytes(5000, 3));
            File.WriteAllBytes(Path.Combine(root, "c.txt"), Bytes(5000, 4));
            var set = Assert.Single(DuplicateFinder.Find([root, root], minimum: 1));
            Assert.Equal(2, set.Files.Count);
        }
        finally { Directory.Delete(root, true); }
    }
}
