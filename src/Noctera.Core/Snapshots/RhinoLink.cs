using System.Globalization;

namespace Noctera.Core.Snapshots;

/// <summary>
/// How Noctera and its Rhino plug-in talk: small text files in one folder, so it works the same in Rhino 7, 8 and 9
/// and on either .NET runtime. Each file is "key: value" lines.
/// <list type="bullet">
/// <item>requests\*.txt: Noctera asks for copies ("reason"; "kind": auto or crash; any number of "only" paths, none meaning
/// every open model, models never saved included; any number of "skip" paths).</item>
/// <item>copies\*.3dm with copies\*.txt beside it ("source", "name", "reason", "kind", "at", "rhino"): a copy the plug-in made. The .txt is written last.</item>
/// <item>plugin-PID.txt: a plug-in that is running ("pid", "rhino", "runtime", a "doc" line per open model and a "new" line,
/// with its name, per model never saved). Removed when Rhino closes.</item>
/// </list>
/// </summary>
public static class RhinoLink
{
    public static string Folder(string localAppData) => Path.Combine(localAppData, "Noctera", "Rhino");
    public static string Requests(string folder) => Path.Combine(folder, "requests");
    public static string Copies(string folder) => Path.Combine(folder, "copies");

    public static string Format(IEnumerable<(string Key, string Value)> lines) =>
        string.Concat(lines.Select(l => $"{l.Key}: {l.Value.Replace("\r", " ").Replace("\n", " ")}\n"));

    public static ILookup<string, string> Parse(string text) =>
        text.Split('\n')
            .Select(l => l.TrimEnd('\r'))
            .Where(l => l.Contains(": "))
            .Select(l => (Key: l[..l.IndexOf(": ", StringComparison.Ordinal)].Trim().ToLowerInvariant(), Value: l[(l.IndexOf(": ", StringComparison.Ordinal) + 2)..].Trim()))
            .ToLookup(l => l.Key, l => l.Value);

    /// <summary>Writes a request so it appears whole: written under another name, then renamed.</summary>
    public static string WriteRequest(string folder, string reason, IEnumerable<string> only, DateTime now, bool crash = false, IEnumerable<string>? skip = null)
    {
        var dir = Requests(folder);
        Directory.CreateDirectory(dir);
        var name = $"{now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}";
        var path = Path.Combine(dir, name + ".txt");
        var lines = new List<(string, string)> { ("reason", reason), ("kind", crash ? "crash" : "auto") };
        lines.AddRange(only.Select(o => ("only", o)));
        lines.AddRange((skip ?? []).Select(o => ("skip", o)));
        File.WriteAllText(path + ".part", Format(lines));
        File.Move(path + ".part", path);
        return path;
    }

    public sealed record PlugIn(int Pid, string Rhino, string Runtime, IReadOnlyList<string> Docs)
    {
        /// <summary>Models open in this Rhino that were never saved, by name ("Untitled.3dm").</summary>
        public IReadOnlyList<string> New { get; init; } = [];
    }

    /// <summary>The plug-ins whose Rhino is still running.</summary>
    public static IReadOnlyList<PlugIn> Running(string folder, Func<int, bool> alive)
    {
        if (!Directory.Exists(folder)) return [];
        var found = new List<PlugIn>();
        foreach (var f in Directory.EnumerateFiles(folder, "plugin-*.txt"))
        {
            try
            {
                var l = Parse(File.ReadAllText(f));
                if (!int.TryParse(l["pid"].FirstOrDefault(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var pid)) continue;
                if (!alive(pid)) { File.Delete(f); continue; } // Rhino crashed or was closed without saying so
                found.Add(new PlugIn(pid, l["rhino"].FirstOrDefault() ?? "", l["runtime"].FirstOrDefault() ?? "", l["doc"].ToList()) { New = l["new"].ToList() });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found;
    }

    public sealed record Copy(string File, string Source, string Name, string Reason, DateTime At)
    {
        /// <summary>Made because Rhino looked like it might crash (Noctera's crash guard, or just before a heavy command).</summary>
        public bool Crash { get; init; }
    }

    /// <summary>Finished copies waiting to be moved into the snapshot store, oldest first.</summary>
    public static IReadOnlyList<Copy> Waiting(string folder)
    {
        var dir = Copies(folder);
        if (!Directory.Exists(dir)) return [];
        var found = new List<Copy>();
        foreach (var note in Directory.EnumerateFiles(dir, "*.txt"))
        {
            try
            {
                var l = Parse(File.ReadAllText(note));
                var file = Path.ChangeExtension(note, ".3dm");
                if (!File.Exists(file)) continue;
                var at = DateTime.TryParse(l["at"].FirstOrDefault(), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var a) ? a.ToLocalTime() : File.GetLastWriteTime(file);
                found.Add(new Copy(file, l["source"].FirstOrDefault() ?? "", l["name"].FirstOrDefault() ?? "Untitled.3dm", l["reason"].FirstOrDefault() ?? "", at)
                    { Crash = string.Equals(l["kind"].FirstOrDefault(), "crash", StringComparison.OrdinalIgnoreCase) });
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderBy(c => c.At).ToList();
    }

    /// <summary>A model never saved was saved under a name: its copies, listed under <see cref="From"/>, move to <see cref="To"/>.</summary>
    public sealed record Rename(string File, string From, string To);

    /// <summary>Models the plug-in saw get their first name, oldest first.</summary>
    public static IReadOnlyList<Rename> Renamed(string folder)
    {
        var dir = Path.Combine(folder, "renames");
        if (!Directory.Exists(dir)) return [];
        var found = new List<(Rename R, DateTime At)>();
        foreach (var note in Directory.EnumerateFiles(dir, "*.txt"))
        {
            try
            {
                var l = Parse(File.ReadAllText(note));
                if (l["from"].FirstOrDefault() is { Length: > 0 } from && l["to"].FirstOrDefault() is { Length: > 0 } to)
                    found.Add((new Rename(note, from, to), File.GetLastWriteTimeUtc(note)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        return found.OrderBy(f => f.At).Select(f => f.R).ToList();
    }

    /// <summary>
    /// The file a copy belongs to. A model that was never saved has no path: its copies are kept under
    /// "Rhino (not saved yet)" in the snapshot folder, by name, so they still show in Your projects.
    /// </summary>
    public static string SourceFor(Copy copy, string snapshotRoot) =>
        copy.Source.Length > 0 ? copy.Source : NotSaved(snapshotRoot, copy.Name);

    /// <summary>Where the copies of a model never saved are listed from: "Rhino (not saved yet)\Untitled.3dm".</summary>
    public static string NotSaved(string snapshotRoot, string name) =>
        Path.Combine(snapshotRoot, "Rhino (not saved yet)", string.IsNullOrWhiteSpace(name) ? "Untitled.3dm" : name);

    /// <summary>Which Rhino versions the plug-in is made for, and the package folder each loads it from.</summary>
    public static readonly IReadOnlyList<string> Versions = ["7.0", "8.0", "9.0"];

    public static string PackageFolder(string roamingAppData, string rhinoVersion) =>
        Path.Combine(roamingAppData, "McNeel", "Rhinoceros", "packages", rhinoVersion, "NocteraSave");
}
