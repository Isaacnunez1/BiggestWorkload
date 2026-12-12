using System.Reflection;

namespace Noctera.App;

/// <summary>Which build is running, shown at the foot of the sidebar.</summary>
public static class AppInfo
{
    /// <summary>e.g. "0.1.6+ad2416b0c9…" from CI, or "0.1.0" for a local build.</summary>
    public static string FullVersion { get; } =
        typeof(AppInfo).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0";

    /// <summary>This build's version number, e.g. 0.1.6.</summary>
    public static Version Version { get; } = typeof(AppInfo).Assembly.GetName().Version is { } v
        ? new Version(v.Major, v.Minor, Math.Max(v.Build, 0)) : new Version(0, 0, 0);

    /// <summary>e.g. "Version 0.1.6 · ad2416b".</summary>
    public static string VersionText
    {
        get
        {
            var parts = FullVersion.Split('+', 2);
            return parts.Length == 2 && parts[1].Length > 0
                ? $"Version {parts[0]} · {parts[1][..Math.Min(7, parts[1].Length)]}"
                : $"Version {parts[0]}";
        }
    }
}

/// <summary>Tools that are built but switched off for now. Turning one back on is a change here.</summary>
public static class Features
{
    /// <summary>Render watch: keeps the PC awake during renders and says when they finish.</summary>
    public static readonly bool RenderWatch = false;
    /// <summary>Shared drives: times how fast each network drive answers.</summary>
    public static readonly bool SharedDrives = false;
}
