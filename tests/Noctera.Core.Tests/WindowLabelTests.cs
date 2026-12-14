using Noctera.Core.Snapshots;
using Xunit;

namespace Noctera.Core.Tests;

public class WindowLabelTests
{
    [Theory]
    [InlineData("Chair study.3dm (36 MB) - Rhino 8 Commercial - Top", "Chair study.3dm")]
    [InlineData("Rhino 9 Commercial - Chair study.3dm - [Perspective]", "Chair study.3dm")]
    [InlineData("Rhino 9 Commercial - [Pavilion facade]", "Pavilion facade")]
    [InlineData(@"Rhino 9 Commercial - C:\Users\Ana\Projects - 2026\Tower.3dm", "Tower.3dm")]
    [InlineData("Untitled - Rhino 9 Commercial - Perspective", "Untitled (new model)")]
    [InlineData("Rhino 9 Commercial", "")]
    [InlineData("Rhino 9 Commercial - Perspective", "")]
    public void Reads_the_file_from_the_title(string title, string label) =>
        Assert.Equal(label, WindowLabels.For(title, "Rhino"));

    [Fact]
    public void The_plug_in_beats_the_title()
    {
        Assert.Equal("Site model.3dm", WindowLabels.For("Rhino 9 Commercial", "Rhino", [@"D:\Work\Site model.3dm"]));
        Assert.Equal("Untitled (new model)", WindowLabels.For("Rhino 9 Commercial", "Rhino", ["Untitled.3dm"]));
    }

    [Fact]
    public void Falls_back_to_the_file_it_was_started_with()
    {
        var line = @"""C:\Program Files\Rhino 9\System\Rhino.exe"" /nosplash ""D:\Work\Bridge deck.3dm""";
        Assert.Equal("Bridge deck.3dm", WindowLabels.For("Rhino 9 Commercial", "Rhino", commandLine: line));
        Assert.Equal("", WindowLabels.For("Rhino 9 Commercial", "Rhino", commandLine: @"""C:\Program Files\Rhino 9\System\Rhino.exe"""));
    }

    [Fact]
    public void Rows_that_still_read_the_same_are_numbered()
    {
        var labels = WindowLabels.All(
        [
            ("Rhino 9 Commercial", null, null),
            ("Chair.3dm - Rhino 9 Commercial", null, null),
            ("Rhino 9 Commercial - Perspective", null, null),
            ("Untitled - Rhino 9 Commercial", null, null),
            ("Untitled - Rhino 9 Commercial", null, null),
        ], "Rhino");
        Assert.Equal(["Rhino window 1", "Chair.3dm", "Rhino window 2", "Untitled (new model) 1", "Untitled (new model) 2"], labels);
    }
}

public class RhinoAutosaveTests
{
    [Fact]
    public void An_autosave_goes_to_the_model_it_names_or_the_only_one_open()
    {
        string[] two = [@"D:\Work\Pavilion.3dm", @"D:\Work\Pavilion facade.3dm"];
        Assert.Equal(@"D:\Work\Pavilion facade.3dm", RhinoAutosaves.Owner(@"C:\AutoSave\Pavilion facade_autosave.3dm", two, 2));
        Assert.Null(RhinoAutosaves.Owner(@"C:\AutoSave\RhinoAutosave.3dm", two, 1));
        Assert.Equal(@"D:\Work\Tower.3dm", RhinoAutosaves.Owner(@"C:\AutoSave\RhinoAutosave.3dm", [@"D:\Work\Tower.3dm"], 1));
        Assert.Null(RhinoAutosaves.Owner(@"C:\AutoSave\RhinoAutosave.3dm", [@"D:\Work\Tower.3dm"], 2));
    }
}
