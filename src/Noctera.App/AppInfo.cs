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

    /// <summary>The day this copy was built, when the build recorded it.</summary>
    public static DateTime? BuildDate { get; } =
        typeof(AppInfo).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>().FirstOrDefault(a => a.Key == "BuildDate")?.Value is { } d
        && DateTime.TryParseExact(d, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
            ? date : null;

    /// <summary>A quiet, readable line for the version, e.g. "Updated 13 December 2026". The full number is in the tooltip.</summary>
    public static string VersionText => BuildDate is { } d ? $"Updated {d:d MMMM yyyy}" : $"Release {Version.Build}";

    /// <summary>What this version changed, in a few plain lines (WhatsNew.txt, also used as the release notes).</summary>
    public static string WhatsNew { get; } = ReadWhatsNew();

    private static string ReadWhatsNew()
    {
        try
        {
            using var s = typeof(AppInfo).Assembly.GetManifestResourceStream("Noctera.App.WhatsNew.txt");
            return s is null ? "" : new System.IO.StreamReader(s).ReadToEnd().Trim();
        }
        catch (System.IO.IOException) { return ""; }
    }

    /// <summary>The short form under the sidebar, e.g. "Updated 13 Dec".</summary>
    public static string VersionShort => BuildDate is { } d ? $"Updated {d:d MMM}" : $"Release {Version.Build}";
}

/// <summary>Tools that are built but switched off for now. Turning one back on is a change here.</summary>
public static class Features
{
    /// <summary>Render watch: keeps the PC awake during renders and says when they finish.</summary>
    public static readonly bool RenderWatch = false;
    /// <summary>Shared drives: times how fast each network drive answers.</summary>
    public static readonly bool SharedDrives = false;
}
