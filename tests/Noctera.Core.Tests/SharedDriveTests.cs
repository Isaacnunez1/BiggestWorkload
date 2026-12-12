using Noctera.Core.Network;
using Xunit;

namespace Noctera.Core.Tests;

public class SharedDriveTests
{
    private static SharedDriveResult R(params int[] ms) => new("P:", @"\\srv\cadcam", ms.Select(m => TimeSpan.FromMilliseconds(m)).ToList(), true);

    [Fact]
    public void Speed_is_judged_on_the_middle_listing_so_one_hiccup_does_not_count()
    {
        Assert.Equal(DriveSpeed.Fast, R(30, 2000, 40).Speed);
        Assert.Equal(DriveSpeed.Fine, R(120, 90, 200).Speed);
        Assert.Equal(DriveSpeed.Slow, R(700, 900, 600).Speed);
        Assert.Equal(DriveSpeed.VerySlow, R(3000, 2500, 4000).Speed);
        Assert.Equal(DriveSpeed.Offline, new SharedDriveResult("P:", "x", [], false).Speed);
        Assert.Equal("Not reachable", new SharedDriveResult("P:", "x", [], false).Verdict);
    }
}
