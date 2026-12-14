using System.IO;
using Microsoft.Win32;
using Noctera.Core.Snapshots;

namespace Noctera.App.Platform;

/// <summary>
/// Installs Noctera Save, the Rhino plug-in carried inside Noctera.exe, for each Rhino on this PC (7, 8 and 9).
/// It is registered with Rhino the way plug-in installers do (Windows' registry, pointing at Noctera's own folder), not
/// through Rhino's Package Manager, which can mark a package as uninstalled and then delete it at every start.
/// Rhino 7 gets the .NET Framework build; Rhino 8 and 9 the .NET build. Each version sits in its own folder, so an update
/// never has to replace a file a running Rhino holds.
/// </summary>
public static class RhinoPlugIn
{
    public const string Version = "1.2.1";
    private const string Id = "{5B7E1C2A-93D4-4F6E-8A21-0C6D9E4B7F31}";
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    private static string Home => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Noctera", "Rhino");

    /// <summary>The Rhino versions installed on this PC, e.g. "7.0", "8.0".</summary>
    public static IReadOnlyList<string> RhinoVersions()
    {
        var found = new List<string>();
        foreach (var v in RhinoLink.Versions)
        {
            var exe = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), $"Rhino {v[0]}", "System", "Rhino.exe");
            var inRegistry = false;
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey($@"SOFTWARE\McNeel\Rhinoceros\{v}\Install");
                inRegistry = key?.GetValue("InstallPath") is string p && Directory.Exists(p);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            if (inRegistry || File.Exists(exe)) found.Add(v);
        }
        return found;
    }

    public static bool IsCarried => typeof(RhinoPlugIn).Assembly.GetManifestResourceNames().Contains("Noctera.Rhino.net48.rhp");

    /// <summary>Where this version's plug-in file is for a Rhino version.</summary>
    private static string FileFor(string rhinoVersion) =>
        Path.Combine(Home, Version, rhinoVersion == "7.0" ? "net48" : "net7.0", "NocteraSave.rhp");

    private static string KeyPath(string rhinoVersion) => $@"SOFTWARE\McNeel\Rhinoceros\{rhinoVersion}\Plug-ins\{Id}";

    private static string? Registered(RegistryHive hive, string rhinoVersion)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var key = root.OpenSubKey(KeyPath(rhinoVersion));
            return key?.GetValue("FileName") as string;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    public static bool IsInstalled(string rhinoVersion) =>
        File.Exists(FileFor(rhinoVersion))
        && (string.Equals(Registered(RegistryHive.LocalMachine, rhinoVersion), FileFor(rhinoVersion), StringComparison.OrdinalIgnoreCase)
            || string.Equals(Registered(RegistryHive.CurrentUser, rhinoVersion), FileFor(rhinoVersion), StringComparison.OrdinalIgnoreCase));

    /// <summary>An earlier plug-in is in this Rhino (another version, or one from Rhino's Package Manager): adding it again updates it.</summary>
    public static bool HasOlder(string rhinoVersion) =>
        Directory.Exists(RhinoLink.PackageFolder(Roaming, rhinoVersion))
        || Registered(RegistryHive.LocalMachine, rhinoVersion) is not null || Registered(RegistryHive.CurrentUser, rhinoVersion) is not null;

    /// <summary>Puts the plug-in in place and registers it for each Rhino version given. Returns the versions it was installed for.</summary>
    public static IReadOnlyList<string> Install(IEnumerable<string> rhinoVersions)
    {
        var done = new List<string>();
        foreach (var v in rhinoVersions)
        {
            var file = FileFor(v);
            if (!File.Exists(file)) Extract(v == "7.0" ? "Noctera.Rhino.net48.rhp" : "Noctera.Rhino.net7.rhp", file);
            // Installers register for every user (needs administrator rights, which the installed Noctera has); Rhino
            // also keeps its own per-user entry, which is pointed at the same file so an old path never wins.
            if (Elevation.IsElevated) Register(RegistryHive.LocalMachine, v, file);
            Register(RegistryHive.CurrentUser, v, file);
            // The Package Manager copy is removed, so Rhino doesn't find two plug-ins with one id. A running Rhino may
            // hold it; it goes on a later try.
            try { var pkg = RhinoLink.PackageFolder(Roaming, v); if (Directory.Exists(pkg)) Directory.Delete(pkg, recursive: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            done.Add(v);
        }
        // Older versions of the plug-in: gone once no Rhino holds them.
        try
        {
            if (Directory.Exists(Home))
                foreach (var old in Directory.GetDirectories(Home).Where(d => Path.GetFileName(d) != Version))
                    try { Directory.Delete(old, recursive: true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return done;
    }

    private static void Register(RegistryHive hive, string rhinoVersion, string file)
    {
        using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
        using var key = root.CreateSubKey(KeyPath(rhinoVersion));
        key.SetValue("Name", "NocteraSave");
        key.SetValue("FileName", file);
    }

    /// <summary>Takes the plug-in out of every Rhino, when Noctera is uninstalled.</summary>
    public static void Uninstall()
    {
        foreach (var v in RhinoLink.Versions)
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                try
                {
                    using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
                    root.DeleteSubKeyTree(KeyPath(v), throwOnMissingSubKey: false);
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        try { if (Directory.Exists(Home)) Directory.Delete(Home, recursive: true); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private static void Extract(string resource, string to)
    {
        using var from = typeof(RhinoPlugIn).Assembly.GetManifestResourceStream(resource)
            ?? throw new IOException("This copy of Noctera was built without the Rhino plug-in.");
        Directory.CreateDirectory(Path.GetDirectoryName(to)!);
        using var file = File.Create(to);
        from.CopyTo(file);
    }
}
