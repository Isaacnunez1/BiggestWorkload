using System.Text.Json;

namespace Noctera.Core.Drivers;

/// <summary>A driver Windows Update offers for this PC and has not installed.</summary>
public sealed record DriverUpdate(string Id, string Title, string Class, string Manufacturer, string Model, DateTime? Date, long Bytes)
{
    /// <summary>What the driver is for, in plain words, from the device class Windows reports.</summary>
    public string Kind => KindOf(Class);

    public bool IsGraphics => Kind == "Graphics";

    public static string KindOf(string driverClass) => driverClass.Trim().ToUpperInvariant() switch
    {
        "DISPLAY" => "Graphics",
        "NET" or "NETTRANS" or "NETCLIENT" or "NETSERVICE" => "Network",
        "MEDIA" or "AUDIOENDPOINT" or "AUDIOPROCESSINGOBJECT" => "Sound",
        "BLUETOOTH" => "Bluetooth",
        "MONITOR" => "Monitor",
        "HIDCLASS" or "KEYBOARD" or "MOUSE" => "Keyboard, mouse or controller",
        "USB" or "USBDEVICE" => "USB",
        "PRINTER" or "PRINTQUEUE" => "Printer",
        "CAMERA" or "IMAGE" => "Camera",
        "SYSTEM" or "FIRMWARE" or "SOFTWARECOMPONENT" or "EXTENSION" => "System",
        "HDC" or "SCSIADAPTER" or "DISKDRIVE" => "Storage",
        "BIOMETRIC" => "Fingerprint or face sign-in",
        _ => "Other",
    };

    /// <summary>Graphics first (it matters most for games and creative apps), then by kind and name.</summary>
    public static IReadOnlyList<DriverUpdate> Ordered(IEnumerable<DriverUpdate> updates) =>
        updates.OrderBy(u => u.IsGraphics ? 0 : u.Kind == "System" ? 2 : 1).ThenBy(u => u.Kind).ThenBy(u => u.Title).ToList();
}

/// <summary>What installing came to, written by the administrator copy of Noctera for the one the person sees.</summary>
public sealed record DriverInstallResult
{
    public List<string> Installed { get; init; } = [];
    public List<string> Failed { get; init; } = [];
    public bool RestartNeeded { get; init; }
    /// <summary>Whether Windows made a system restore point first (it makes at most one a day, and can be off).</summary>
    public bool RestorePointMade { get; init; }
    public string? Error { get; init; }

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = false };
    public string ToJson() => JsonSerializer.Serialize(this, Json);
    public static DriverInstallResult FromJson(string json) => JsonSerializer.Deserialize<DriverInstallResult>(json, Json) ?? new() { Error = "No result." };

    /// <summary>One or two sentences for the page.</summary>
    public string Summary
    {
        get
        {
            if (Error is not null && Installed.Count == 0) return Error;
            var parts = new List<string>();
            if (Installed.Count > 0) parts.Add(Installed.Count == 1 ? "1 driver installed." : $"{Installed.Count} drivers installed.");
            if (Failed.Count > 0) parts.Add(Failed.Count == 1 ? $"{Failed[0]} could not be installed; Windows Update will offer it again." : $"{Failed.Count} could not be installed; Windows Update will offer them again.");
            if (RestartNeeded) parts.Add("Restart the PC to finish.");
            if (Installed.Count > 0)
                parts.Add(RestorePointMade
                    ? "Windows made a restore point first. If a device misbehaves, Device Manager › the device › Roll back driver puts the old one back."
                    : "If a device misbehaves, Device Manager › the device › Roll back driver puts the old one back.");
            return string.Join(" ", parts);
        }
    }
}
