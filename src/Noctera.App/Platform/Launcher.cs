using System.Diagnostics;
using Noctera.Core.Doctor;

namespace Noctera.App.Platform;

/// <summary>Opens the page or Windows setting an "Open" fix points at.</summary>
internal static class Launcher
{
    public static bool CanOpen(Finding f) => f.Fix.Kind == FixKind.Open && Target(f) is not null;

    public static void Open(Finding f)
    {
        if (Target(f) is { } target) Open(target);
    }

    public static void Open(string target) =>
        Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private static string? Target(Finding f) => f.Fix.Action switch
    {
        "storage-settings" => "ms-settings:storagesense",
        "game-mode-settings" => "ms-settings:gaming-gamemode",
        "graphics-settings" => "ms-settings:display-advancedgraphics",
        "gpu-driver-download" => (f.Facts.GetValueOrDefault("gpu.vendor") as string) switch
        {
            "Nvidia" => "https://www.nvidia.com/en-us/geforce/drivers/",
            "Amd" => "https://www.amd.com/en/support/download/drivers.html",
            "Intel" => "https://www.intel.com/content/www/us/en/support/detect.html",
            _ => "ms-settings:windowsupdate",
        },
        _ => null,
    };
}
