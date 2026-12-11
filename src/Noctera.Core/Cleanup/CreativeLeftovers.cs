namespace Noctera.Core.Cleanup;

/// <summary>A kind of leftover a creative app makes: backups, autosaves, caches.</summary>
public sealed record LeftoverKind(string Id, string App, string Title, string Note, bool Permanent);

/// <summary>One leftover file or folder. Nothing is ever chosen for the person: they tick each one.</summary>
public sealed record Leftover(LeftoverKind Kind, string Path, bool IsFolder, long Bytes, DateTime Modified);

/// <summary>Where to look on this PC.</summary>
public sealed record LeftoverPlaces(
    string LocalAppData, string Temp, string PublicDocuments, string Documents,
    IReadOnlyList<string> ProjectFolders, string? BlenderOutput);

/// <summary>
/// Finds backups, autosaves and caches that 3D apps leave behind. Project files themselves are never listed.
/// </summary>
public static class CreativeLeftovers
{
    public static readonly LeftoverKind RhinoBackup = new("rhino-backup", "Rhino", "Rhino backups (.3dmbak)",
        "Rhino writes one beside a file each time it is saved over. Keep any you may still want.", false);
    public static readonly LeftoverKind RhinoAutosave = new("rhino-autosave", "Rhino", "Rhino autosaves",
        "Rhino's crash-recovery copies. Close Rhino first; files in use are skipped.", false);
    public static readonly LeftoverKind ZBrushQuickSave = new("zbrush-quicksave", "ZBrush", "ZBrush QuickSaves",
        "ZBrush's own timed saves. It reuses a few slots, but old ones can grow large.", false);
    public static readonly LeftoverKind BlenderBackup = new("blender-backup", "Blender", "Blender backups (.blend1, .blend2…)",
        "Blender keeps the previous version beside a file each time it is saved.", false);
    public static readonly LeftoverKind BlenderAutosave = new("blender-autosave", "Blender", "Blender autosaves",
        "Crash-recovery files in the temporary folder, including quit.blend from the last session.", false);
    public static readonly LeftoverKind BlenderRenders = new("blender-renders", "Blender", @"Blender's default render folder (C:\tmp)",
        "Where Blender writes renders when no output folder is set. These may be renders you want: check first.", false);
    public static readonly LeftoverKind UnrealCache = new("unreal-ddc", "Unreal Engine", "Unreal Engine shared cache (DerivedDataCache)",
        "Shaders and assets Unreal rebuilds when it needs them; the next project open is slower. Deleted outright, as it is often too large for the Recycle Bin.", true);

    public static readonly IReadOnlyList<LeftoverKind> Kinds =
        [RhinoBackup, RhinoAutosave, ZBrushQuickSave, BlenderBackup, BlenderAutosave, BlenderRenders, UnrealCache];

    private static readonly string[] RenderExtensions = [".png", ".exr", ".jpg", ".jpeg", ".tif", ".tiff", ".bmp", ".mp4", ".avi", ".mkv", ".mov"];

    public static IReadOnlyList<Leftover> Find(LeftoverPlaces at, CancellationToken ct = default)
    {
        var found = new Dictionary<string, Leftover>(StringComparer.OrdinalIgnoreCase);
        void Add(LeftoverKind kind, FileInfo f) => found.TryAdd(f.FullName, new Leftover(kind, f.FullName, false, f.Length, f.LastWriteTime));

        // Backups beside project files: the project folders, and Documents.
        foreach (var f in Files(at.ProjectFolders.Append(at.Documents), recurse: true, ct))
        {
            var ext = f.Extension.ToLowerInvariant();
            if (ext == ".3dmbak") Add(RhinoBackup, f);
            else if (IsBlenderBackup(ext)) Add(BlenderBackup, f);
        }

        foreach (var f in Files([at.Temp], recurse: false, ct))
        {
            var name = f.Name.ToLowerInvariant();
            if (name.EndsWith(".3dm") && name.Contains("autosave")) Add(RhinoAutosave, f);
            else if (name.EndsWith(".blend") && (name.Contains("autosave") || name == "quit.blend")) Add(BlenderAutosave, f);
        }
        foreach (var f in Files([Path.Combine(at.LocalAppData, "McNeel")], recurse: true, ct))
            if (f.Name.EndsWith(".3dm", StringComparison.OrdinalIgnoreCase) && f.Name.Contains("autosave", StringComparison.OrdinalIgnoreCase))
                Add(RhinoAutosave, f);

        foreach (var docs in new[] { at.PublicDocuments, at.Documents })
            foreach (var data in SafeDirs(docs, "ZBrushData*"))
                foreach (var f in Files([Path.Combine(data, "QuickSave")], recurse: false, ct))
                    if (f.Extension.Equals(".zpr", StringComparison.OrdinalIgnoreCase)) Add(ZBrushQuickSave, f);

        if (at.BlenderOutput is { } output)
            foreach (var f in Files([output], recurse: false, ct))
                if (RenderExtensions.Contains(f.Extension.ToLowerInvariant())) Add(BlenderRenders, f);

        var unreal = Path.Combine(at.LocalAppData, "UnrealEngine");
        foreach (var dir in SafeDirs(unreal, "*").Select(d => Path.Combine(d, "DerivedDataCache")).Where(Directory.Exists))
        {
            if (IsLink(dir)) continue;
            var bytes = Files([dir], recurse: true, ct).Sum(f => f.Length);
            if (bytes > 0) found.TryAdd(dir, new Leftover(UnrealCache, dir, true, bytes, Directory.GetLastWriteTime(dir)));
        }

        return found.Values.OrderBy(l => Kinds.ToList().IndexOf(l.Kind)).ThenByDescending(l => l.Bytes).ToList();
    }

    /// <summary>.blend1 to .blend32: Blender's numbered backups.</summary>
    private static bool IsBlenderBackup(string ext) =>
        ext.StartsWith(".blend") && ext.Length > 6 && int.TryParse(ext[6..], out var n) && n is >= 1 and <= 32;

    private static IEnumerable<string> SafeDirs(string parent, string pattern)
    {
        try { return Directory.Exists(parent) ? Directory.GetDirectories(parent, pattern).Where(d => !IsLink(d)).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    /// <summary>Walks folders without following links, skipping what cannot be read, at most eight levels deep.</summary>
    private static IEnumerable<FileInfo> Files(IEnumerable<string> roots, bool recurse, CancellationToken ct)
    {
        var options = new EnumerationOptions
        {
            RecurseSubdirectories = recurse,
            IgnoreInaccessible = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System,
            MaxRecursionDepth = 8,
        };
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(root) || !Directory.Exists(root) || IsLink(root)) continue;
            IEnumerable<FileInfo> files;
            try { files = new DirectoryInfo(root).EnumerateFiles("*", options); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            using var it = files.GetEnumerator();
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                try { if (!it.MoveNext()) break; }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { break; }
                yield return it.Current;
            }
        }
    }

    private static bool IsLink(string path)
    {
        try { return new DirectoryInfo(path).LinkTarget is not null || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }
}
