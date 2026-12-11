namespace Noctera.Core.Cleanup;

public interface ICleaner
{
    Task<IReadOnlyList<CleanupEstimate>> EstimateAsync(CancellationToken ct = default);
    Task<CleanupResult> CleanAsync(IReadOnlyCollection<string> categoryIds, CancellationToken ct = default);
}

/// <summary>
/// Measures and clears the folders in a cleanup catalog.
/// Safety rules, all enforced here rather than trusted to the catalog:
/// <list type="bullet">
/// <item>Only files inside a category's own folders are touched; the folders themselves stay.</item>
/// <item>Links and junctions are never followed, so nothing outside those folders can be reached.</item>
/// <item>Folders that hold a person's own files (Documents, Desktop, Pictures…) are refused outright.</item>
/// <item>Files in use, or newer than the category's minimum age, are left in place.</item>
/// </list>
/// </summary>
public sealed class FileCleaner(IReadOnlyList<CleanupCategory> categories, Func<DateTime>? now = null) : ICleaner
{
    private readonly Func<DateTime> _now = now ?? (() => DateTime.UtcNow);

    public Task<IReadOnlyList<CleanupEstimate>> EstimateAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var estimates = new List<CleanupEstimate>();
        foreach (var category in categories)
        {
            var folders = Folders(category).ToList();
            if (folders.Count == 0) continue; // the app is not installed: do not list it
            long bytes = 0;
            var files = 0;
            foreach (var folder in folders)
            foreach (var file in Files(folder, category, ct))
            {
                bytes += file.Length;
                files++;
            }
            estimates.Add(new CleanupEstimate(category, folders, bytes, files));
        }
        return (IReadOnlyList<CleanupEstimate>)estimates;
    }, ct);

    public Task<CleanupResult> CleanAsync(IReadOnlyCollection<string> categoryIds, CancellationToken ct = default) => Task.Run(() =>
    {
        long freed = 0;
        int removed = 0, skipped = 0;
        var cleaned = new List<string>();
        foreach (var category in categories.Where(c => categoryIds.Contains(c.Id)))
        {
            cleaned.Add(category.Name);
            foreach (var folder in Folders(category))
            {
                foreach (var file in Files(folder, category, ct).ToList())
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        var size = file.Length;
                        if (file.Attributes.HasFlag(FileAttributes.ReadOnly)) file.Attributes = FileAttributes.Normal;
                        file.Delete();
                        freed += size;
                        removed++;
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                    {
                        skipped++; // in use or protected: leave it
                    }
                }
                RemoveEmptyFolders(new DirectoryInfo(folder), isRoot: true);
            }
        }
        return new CleanupResult(freed, removed, skipped, cleaned);
    }, ct);

    /// <summary>The category's folders that exist, with "*" segments expanded.</summary>
    private static IEnumerable<string> Folders(CleanupCategory category)
    {
        foreach (var root in category.Roots)
        foreach (var folder in Expand(root))
        {
            if (IsProtected(folder))
                throw new InvalidOperationException($"Refusing to clean '{folder}': it holds personal files.");
            if (Directory.Exists(folder) && !IsLink(new DirectoryInfo(folder)))
                yield return Path.GetFullPath(folder);
        }
    }

    private static IEnumerable<string> Expand(string pattern)
    {
        var full = Path.GetFullPath(pattern);
        var star = full.IndexOf(Path.DirectorySeparatorChar + "*" + Path.DirectorySeparatorChar, StringComparison.Ordinal);
        if (star < 0 && full.EndsWith(Path.DirectorySeparatorChar + "*", StringComparison.Ordinal)) star = full.Length - 2;
        if (star < 0)
        {
            yield return full;
            yield break;
        }
        var parent = full[..star];
        var rest = full.Length > star + 2 ? full[(star + 3)..] : "";
        if (!Directory.Exists(parent)) yield break;
        foreach (var dir in new DirectoryInfo(parent).EnumerateDirectories())
        {
            if (IsLink(dir)) continue;
            foreach (var match in Expand(rest.Length == 0 ? dir.FullName : Path.Combine(dir.FullName, rest)))
                yield return match;
        }
    }

    /// <summary>Every file under the folder old enough to go, without following links.</summary>
    private IEnumerable<FileInfo> Files(string folder, CleanupCategory category, CancellationToken ct)
    {
        var cutoff = _now() - category.MinimumAge;
        var pending = new Stack<DirectoryInfo>();
        pending.Push(new DirectoryInfo(folder));
        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var dir = pending.Pop();
            FileSystemInfo[] entries;
            try { entries = dir.GetFileSystemInfos(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }

            foreach (var entry in entries)
            {
                if (IsLink(entry)) continue;
                if (entry is DirectoryInfo sub) pending.Push(sub);
                else if (entry is FileInfo file && file.LastWriteTimeUtc <= cutoff) yield return file;
            }
        }
    }

    private static void RemoveEmptyFolders(DirectoryInfo dir, bool isRoot)
    {
        try
        {
            foreach (var sub in dir.EnumerateDirectories())
                if (!IsLink(sub)) RemoveEmptyFolders(sub, isRoot: false);
            if (!isRoot && !dir.EnumerateFileSystemInfos().Any()) dir.Delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // In use: leave it.
        }
    }

    private static bool IsLink(FileSystemInfo info) =>
        info.Attributes.HasFlag(FileAttributes.ReparsePoint) || info.LinkTarget is not null;

    private static readonly Environment.SpecialFolder[] PersonalFolders =
    [
        Environment.SpecialFolder.UserProfile, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.Desktop,
        Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic,
        Environment.SpecialFolder.Windows, Environment.SpecialFolder.System, Environment.SpecialFolder.ProgramFiles,
    ];

    /// <summary>True for a personal or system folder itself, or one that contains it.</summary>
    public static bool IsProtected(string folder)
    {
        var full = Normalise(folder);
        if (full == Normalise(Path.GetPathRoot(full) ?? "")) return true; // a whole drive
        foreach (var special in PersonalFolders)
        {
            var path = Environment.GetFolderPath(special);
            if (path.Length == 0) continue;
            var p = Normalise(path);
            // Refuse the folder itself, or any folder that contains it (e.g. the user profile).
            if (full == p || p.StartsWith(full + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
            // Personal folders are refused along with everything inside them; AppData is not one of them.
            if (special is not (Environment.SpecialFolder.UserProfile or Environment.SpecialFolder.Windows or Environment.SpecialFolder.System or Environment.SpecialFolder.ProgramFiles)
                && full.StartsWith(p + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) return true;
        }
        var downloads = Normalise(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
        return full == downloads || full.StartsWith(downloads + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
    }

    private static string Normalise(string path) =>
        path.Length == 0 ? "" : Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
}
