using Noctera.Core.Doctor;
using Noctera.Core.Restore;

namespace Noctera.App.Platform;

/// <summary>Sets a display to its highest refresh rate at the current resolution, and back.</summary>
internal sealed class RefreshRateFix : IFixHandler
{
    public string Action => "set-refresh-rate";

    public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) => Task.Run(() =>
    {
        var device = (string)finding.Facts["display.deviceName"]!;
        var target = (int)(double)finding.Facts["display.maxHz"]!;
        var before = DisplayModes.CurrentHz(device);

        DisplayModes.SetRefreshRate(device, target);

        return new RestorePoint
        {
            Action = Action,
            Title = "Display refresh rate",
            Change = $"{before} Hz → {target} Hz",
            Previous = new Dictionary<string, string> { ["device"] = device, ["hz"] = before.ToString() },
        };
    }, ct);

    public Task UndoAsync(RestorePoint point, CancellationToken ct = default) => Task.Run(() =>
        DisplayModes.SetRefreshRate(point.Previous["device"], int.Parse(point.Previous["hz"])), ct);
}

/// <summary>Stands in for real changes in --demo mode: remembers them in memory only.</summary>
internal sealed class DemoFix(string action, string title) : IFixHandler
{
    public string Action => action;

    public async Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default)
    {
        await Task.Delay(600, ct);
        var before = finding.Facts.GetValueOrDefault("display.currentHz");
        var after = finding.Facts.GetValueOrDefault("display.maxHz");
        return new RestorePoint
        {
            Action = Action,
            Title = title + " (demo)",
            Change = $"{before} Hz → {after} Hz",
        };
    }

    public Task UndoAsync(RestorePoint point, CancellationToken ct = default) => Task.Delay(300, ct);
}
