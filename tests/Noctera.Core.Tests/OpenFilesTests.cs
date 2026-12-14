using Noctera.Core.Snapshots;
using Xunit;

namespace Noctera.Core.Tests;

public class OpenFilesTests
{
    private static readonly DateTime Now = new(2026, 12, 14, 15, 0, 0);

    [Theory]
    [InlineData("Pavilion facade.3dm (12 MB) - Rhino 8 Commercial - [Perspective]", "Pavilion facade.3dm")]
    [InlineData("Site plan.psd @ 66.7% (Layer 1, RGB/8) *", "Site plan.psd")]
    [InlineData("Model.skp - SketchUp Pro 2025", "Model.skp")]
    [InlineData("Blender* [C:\\Users\\you\\Desktop\\Hero render.blend]", "C:\\Users\\you\\Desktop\\Hero render.blend")]
    [InlineData("Adobe After Effects 2025 - \\\\studio-nas\\Projects\\Promo - Final\\Promo.aep *", "\\\\studio-nas\\Projects\\Promo - Final\\Promo.aep")]
    [InlineData("Autodesk Maya 2025: C:\\Work\\Scene - v2.mb", "C:\\Work\\Scene - v2.mb")]
    public void A_title_names_its_file(string title, string expected) =>
        Assert.Equal(expected, Assert.Single(OpenFiles.Named(title)));

    [Theory]
    [InlineData("Rhino 8 Commercial")]
    [InlineData("Untitled - Rhino 8")]
    [InlineData("Notes.txt - Notepad")]
    [InlineData("Adobe Photoshop 2025")]
    public void A_title_without_a_project_file_names_none(string title) =>
        Assert.Empty(OpenFiles.Named(title));

    [Fact]
    public void A_name_is_matched_to_the_newest_file_of_that_name_wherever_it_is()
    {
        var known = new List<(string, DateTime)>
        {
            (@"C:\Users\you\Documents\Old\Tower.3dm", Now.AddDays(-30)),
            (@"\\studio-nas\Projects\Tower\Tower.3dm", Now.AddMinutes(-5)),
            (@"C:\Users\you\Desktop\Site plan.psd", Now.AddHours(-1)),
        };
        var open = OpenFiles.Find(
        [
            new AppWindow("Rhino", "Tower.3dm - Rhino 8 Commercial - [Top]"),
            new AppWindow("Photoshop", "Site plan.psd @ 50% (RGB/8)"),
        ], known);
        Assert.Equal(@"\\studio-nas\Projects\Tower\Tower.3dm", open.Single(f => f.App == "Rhino").Path);
        Assert.Equal(@"C:\Users\you\Desktop\Site plan.psd", open.Single(f => f.App == "Photoshop").Path);
    }

    [Fact]
    public void A_name_nobody_has_seen_yet_is_kept_without_a_path()
    {
        var open = Assert.Single(OpenFiles.Find([new AppWindow("Rhino", "Brand new.3dm - Rhino 8")], []));
        Assert.Equal("Brand new.3dm", open.Name);
        Assert.Null(open.Path);
    }

    [Fact]
    public void A_title_without_the_extension_still_finds_the_apps_own_file()
    {
        var known = new List<(string, DateTime)>
        {
            (@"D:\Work\Pavilion facade.3dm", Now),
            (@"D:\Work\Pavilion facade.psd", Now), // same name, but not Rhino's
        };
        var open = Assert.Single(OpenFiles.Find([new AppWindow("Rhino", "Pavilion facade - Rhino 8 - [Perspective]")], known));
        Assert.Equal(@"D:\Work\Pavilion facade.3dm", open.Path);
    }

    [Theory]
    [InlineData("Rhino 9 Commercial - Pavilion facade - Perspective")]
    [InlineData("Rhino 9 Commercial - [Pavilion facade]")]
    public void Rhino_9_puts_the_name_after_the_product(string title)
    {
        var known = new List<(string, DateTime)> { (@"D:\Work\Pavilion facade.3dm", Now) };
        var open = Assert.Single(OpenFiles.Find([new AppWindow("Rhino", title)], known));
        Assert.Equal(@"D:\Work\Pavilion facade.3dm", open.Path);
    }

    [Fact]
    public void The_same_file_in_two_windows_is_listed_once()
    {
        var known = new List<(string, DateTime)> { (@"C:\p\Pavilion.3dm", Now) };
        var open = OpenFiles.Find(
        [
            new AppWindow("Rhino", "Pavilion.3dm - Rhino 8 - [Top]"),
            new AppWindow("Rhino", @"Pavilion.3dm - C:\p\Pavilion.3dm"),
        ], known);
        Assert.Equal(@"C:\p\Pavilion.3dm", Assert.Single(open).Path);
    }

    [Fact]
    public void Autosave_and_backup_copies_are_not_open_projects() =>
        Assert.Empty(OpenFiles.Named(@"Blender [C:\Users\you\AppData\Local\Temp\AutoSave\quit.blend]"));
}
