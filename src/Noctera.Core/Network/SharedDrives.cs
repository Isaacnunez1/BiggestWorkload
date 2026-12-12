namespace Noctera.Core.Network;

public enum DriveSpeed { Fast, Fine, Slow, VerySlow, Offline }

/// <summary>How a shared drive answered: the middle of a few timed folder listings.</summary>
public sealed record SharedDriveResult(string Name, string Path, IReadOnlyList<TimeSpan> Times, bool Reached)
{
    public TimeSpan? Typical => Times.Count == 0 ? null : Times.Order().ElementAt(Times.Count / 2);

    public DriveSpeed Speed => !Reached || Typical is not { } t ? DriveSpeed.Offline
        : t.TotalMilliseconds < 60 ? DriveSpeed.Fast
        : t.TotalMilliseconds < 250 ? DriveSpeed.Fine
        : t.TotalMilliseconds < 1500 ? DriveSpeed.Slow
        : DriveSpeed.VerySlow;

    public string Verdict => Speed switch
    {
        DriveSpeed.Fast => "Fast",
        DriveSpeed.Fine => "Fine",
        DriveSpeed.Slow => "Slow",
        DriveSpeed.VerySlow => "Very slow",
        _ => "Not reachable",
    };

    public string Advice => Speed switch
    {
        DriveSpeed.Fast => "Opening and saving files here should feel like a local drive.",
        DriveSpeed.Fine => "Normal for a shared drive over the office network.",
        DriveSpeed.Slow => "Opening folders and saving large files will lag. If it is usually faster, the network or the server is busy; a wired connection helps if you are on Wi-Fi.",
        DriveSpeed.VerySlow => "Apps may freeze while they save here. Save to the PC first and copy across, or ask whoever runs the server; Wi-Fi or VPN is often the cause.",
        _ => "Windows cannot reach it right now: the network, the VPN or the server is down. Noctera's project copies keep working and catch up when it is back.",
    };
}
