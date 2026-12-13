using Noctera.Core.Drivers;
using Xunit;

namespace Noctera.Core.Tests;

public class DriverUpdateTests
{
    [Fact]
    public void Graphics_comes_first_and_classes_read_plainly()
    {
        var updates = DriverUpdate.Ordered(
        [
            new("1", "Intel - System - 10.1.2.3", "System", "Intel", "Chipset", null, 1),
            new("2", "Realtek - Net - 10.0", "Net", "Realtek", "Ethernet", null, 1),
            new("3", "NVIDIA - Display - 32.0.15.6094", "Display", "NVIDIA", "GeForce RTX 4070", null, 1),
        ]);
        Assert.Equal(["Graphics", "Network", "System"], updates.Select(u => u.Kind));
        Assert.Equal("Other", DriverUpdate.KindOf("SomethingNew"));
    }

    [Fact]
    public void Result_round_trips_and_says_what_happened()
    {
        var r = DriverInstallResult.FromJson(new DriverInstallResult
        {
            Installed = ["NVIDIA - Display"], Failed = ["Realtek - Net"], RestartNeeded = true, RestorePointMade = true,
        }.ToJson());
        Assert.Equal("1 driver installed. Realtek - Net could not be installed; Windows Update will offer it again. Restart the PC to finish. "
            + "Windows made a restore point first. If a device misbehaves, Device Manager › the device › Roll back driver puts the old one back.", r.Summary);
        Assert.Equal("Nothing changed: the administrator prompt was cancelled.",
            new DriverInstallResult { Error = "Nothing changed: the administrator prompt was cancelled." }.Summary);
    }
}
