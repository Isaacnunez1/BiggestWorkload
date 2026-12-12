using Noctera.Core.Recovery;
using Xunit;

namespace Noctera.Core.Tests;

public class RecoveryTests
{
    [Fact]
    public void Autosaves_of_creative_apps_are_found_newest_first_and_old_ones_left_out()
    {
        var root = Path.Combine(Path.GetTempPath(), "noctera-recover-" + Guid.NewGuid().ToString("N"));
        string Make(string path, DateTime when, string text = "data")
        {
            var full = Path.Combine(root, path);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, text);
            File.SetLastWriteTime(full, when);
            return full;
        }
        try
        {
            var now = DateTime.Now;
            Make(Path.Combine("local", "McNeel", "Rhinoceros", "8.0", "AutoSave", "Ring band.3dm"), now.AddHours(-1));
            Make(Path.Combine("public", "ZBrushData2025", "QuickSave", "QuickSave2.ZPR"), now.AddMinutes(-10));
            Make(Path.Combine("temp", "1234_autosave.blend"), now.AddDays(-30));                     // too old
            Make(Path.Combine("temp", "empty.blend"), now, "");                                       // empty
            Make(Path.Combine("roaming", "Adobe", "Adobe Photoshop 2025", "AutoRecover", "Poster.psb"), now.AddDays(-2));

            var places = new RecoveryPlaces(Path.Combine(root, "local"), Path.Combine(root, "roaming"), Path.Combine(root, "temp"), Path.Combine(root, "public"));
            var found = Autosaves.Find(places, now);
            Assert.Equal(["ZBrush", "Rhino", "Photoshop"], found.Select(f => f.App));
            Assert.Equal("Ring band.3dm", found[1].Name);
        }
        finally { Directory.Delete(root, true); }
    }
}
