namespace Noctera.Core.Cleanup;

/// <summary>The leftovers Noctera clears on Windows, built from the user's own folders.</summary>
public static class CleanupCatalog
{
    /// <param name="localAppData">%LocalAppData%, e.g. C:\Users\Ana\AppData\Local</param>
    /// <param name="roamingAppData">%AppData%, e.g. C:\Users\Ana\AppData\Roaming</param>
    /// <param name="temp">%TEMP%</param>
    public static IReadOnlyList<CleanupCategory> ForWindows(string localAppData, string roamingAppData, string temp)
    {
        string L(params string[] parts) => Path.Combine([localAppData, .. parts]);
        string R(params string[] parts) => Path.Combine([roamingAppData, .. parts]);

        // Chromium browsers keep one folder per profile; only the caches go, never sign-ins or history.
        IEnumerable<string> Chromium(params string[] userData) =>
        [
            Path.Combine([localAppData, .. userData, "*", "Cache", "Cache_Data"]),
            Path.Combine([localAppData, .. userData, "*", "Code Cache"]),
            Path.Combine([localAppData, .. userData, "*", "GPUCache"]),
        ];

        return
        [
            new CleanupCategory
            {
                Id = "temp",
                Name = "Temporary files",
                Description = "Files apps left in the Windows temporary folder. Only files older than a day, so nothing in use right now.",
                MinimumAge = TimeSpan.FromDays(1),
                Roots = [temp],
            },
            new CleanupCategory
            {
                Id = "browser",
                Name = "Browser caches",
                Description = "Copies of web pages and images that Chrome, Edge, Brave and Firefox download again when needed.",
                Note = "Sign-ins, history and bookmarks are kept. Close the browser for a full clean.",
                Roots =
                [
                    .. Chromium("Google", "Chrome", "User Data"),
                    .. Chromium("Microsoft", "Edge", "User Data"),
                    .. Chromium("BraveSoftware", "Brave-Browser", "User Data"),
                    L("Mozilla", "Firefox", "Profiles", "*", "cache2"),
                ],
            },
            new CleanupCategory
            {
                Id = "crash",
                Name = "Crash reports",
                Description = "Reports and memory dumps written when an app or Windows component crashed.",
                Roots = [L("CrashDumps"), L("Microsoft", "Windows", "WER", "ReportArchive"), L("Microsoft", "Windows", "WER", "ReportQueue")],
            },
            new CleanupCategory
            {
                Id = "adobe-media-cache",
                Name = "Adobe media cache",
                Description = "Audio and preview files Premiere Pro and After Effects build from your footage. Often several gigabytes.",
                Note = "Rebuilt when a project next opens, which takes a moment. Your footage and projects are not touched.",
                Roots = [R("Adobe", "Common", "Media Cache Files"), R("Adobe", "Common", "Media Cache")],
            },
            new CleanupCategory
            {
                Id = "shader",
                Name = "Graphics shader caches",
                Description = "Shaders your graphics driver compiled for games and 3D apps.",
                Note = "Games rebuild these on first launch and may stutter briefly. Worth clearing after a driver update.",
                SelectedByDefault = false,
                Roots =
                [
                    L("D3DSCache"),
                    L("NVIDIA", "DXCache"), L("NVIDIA", "GLCache"),
                    L("AMD", "DxCache"), L("AMD", "DxcCache"), L("AMD", "VkCache"),
                    L("Intel", "ShaderCache"),
                ],
            },
        ];
    }

    /// <summary>The catalog for the signed-in Windows user.</summary>
    public static IReadOnlyList<CleanupCategory> ForCurrentUser() => ForWindows(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Path.GetTempPath());
}
