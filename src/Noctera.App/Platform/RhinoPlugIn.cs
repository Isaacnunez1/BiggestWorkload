using System.IO;
using Microsoft.Win32;
using Noctera.Core.Snapshots;

namespace Noctera.App.Platform;

/// <summary>
/// Installs Noctera Save, the Rhino plug-in carried inside Noctera.exe, for each Rhino on this PC (7, 8 and 9).
/// It goes where Rhino's Package Manager puts plug-ins, so Rhino loads it at its next start and Package Manager can remove it.
/// Rhino 7 gets the .NET Framework build; Rhino 8 and 9 get both builds, and load the one for the runtime they are set to.
/// </summary>
public static class RhinoPlugIn
{
    public const string Version = "1.2.0";
    private static string Roaming => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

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

    public static bool IsInstalled(string rhinoVersion) =>
        Directory.Exists(Path.Combine(RhinoLink.PackageFolder(Roaming, rhinoVersion), Version));

    /// <summary>An earlier version of the plug-in is in this Rhino: adding it again updates it.</summary>
    public static bool HasOlder(string rhinoVersion)
    {
        var root = RhinoLink.PackageFolder(Roaming, rhinoVersion);
        return Directory.Exists(root) && Directory.GetDirectories(root).Any(d => Path.GetFileName(d) != Version);
    }

    /// <summary>
    /// Adds the plug-in to every Rhino on the PC that doesn't have this version yet, with nothing to click: auto-save
    /// needs it to save work you haven't saved. It loads the next time Rhino starts. A Rhino still running an older
    /// version keeps it locked; that one is updated on a later try. Returns the versions added now.
    /// </summary>
    public static IReadOnlyList<string> EnsureInstalled()
    {
        if (!IsCarried) return [];
        var done = new List<string>();
        foreach (var v in RhinoVersions().Where(v => !IsInstalled(v)))
        {
            try { done.AddRange(Install([v])); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                System.Diagnostics.Debug.WriteLine($"Rhino plug-in for {v}: {e.Message}");
            }
        }
        return done;
    }

    /// <summary>Writes the plug-in for each Rhino version given. Returns the versions it was installed for.</summary>
    public static IReadOnlyList<string> Install(IEnumerable<string> rhinoVersions)
    {
        var done = new List<string>();
        foreach (var v in rhinoVersions)
        {
            var root = RhinoLink.PackageFolder(Roaming, v);
            // An older version of the plug-in is replaced, so Rhino doesn't load two.
            if (Directory.Exists(root))
                foreach (var old in Directory.GetDirectories(root).Where(d => Path.GetFileName(d) != Version))
                    Directory.Delete(old, recursive: true);
            var folder = Path.Combine(root, Version);
            Directory.CreateDirectory(folder);
            if (v == "7.0")
                Extract("Noctera.Rhino.net48.rhp", Path.Combine(folder, "NocteraSave.rhp"));
            else
            {
                Extract("Noctera.Rhino.net48.rhp", Path.Combine(folder, "net48", "NocteraSave.rhp"));
                Extract("Noctera.Rhino.net7.rhp", Path.Combine(folder, "net7.0", "NocteraSave.rhp"));
            }
            File.WriteAllText(Path.Combine(folder, "manifest.yml"),
                $"""
                ---
                name: NocteraSave
                version: {Version}
                authors:
                - Noctera
                description: Keeps copies of your Rhino models, unsaved work included, for Noctera's auto-save and crash guard.
                url: https://noctera.net/
                keywords:
                - autosave
                - backup

                """);
            done.Add(v);
        }
        return done;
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
