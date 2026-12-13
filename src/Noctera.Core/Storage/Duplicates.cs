using System.IO.Enumeration;
using System.Security.Cryptography;

namespace Noctera.Core.Storage;

/// <summary>One file in a set of identical files.</summary>
public sealed record DuplicateFile(string Path, DateTime Modified);

/// <summary>Files with exactly the same contents. Keeping one, the others are <see cref="Wasted"/>.</summary>
public sealed record DuplicateSet(long Size, IReadOnlyList<DuplicateFile> Files)
{
    public long Wasted => Size * (Files.Count - 1);
    public string Name => System.IO.Path.GetFileName(Files[0].Path);
}

/// <summary>
/// Finds files with identical contents. Read-only. Files are grouped by size, then by a hash of their first
/// 64 KB, and only then hashed whole, so most files are never read at all. Identical means every byte
/// the same (SHA-256), never just the same name.
/// </summary>
public static class DuplicateFinder
{
    /// <summary>Small files free little space and are often meant to be copies (icons, settings).</summary>
    public const long DefaultMinimum = 1024 * 1024;
    private const int Head = 64 * 1024;

    // Files that live only in the cloud (OneDrive, Dropbox): reading one would download it.
    private const FileAttributes RecallOnOpen = (FileAttributes)0x40000;
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x400000;
    private const FileAttributes CloudOnly = FileAttributes.Offline | RecallOnOpen | RecallOnDataAccess;

    public static IReadOnlyList<DuplicateSet> Find(IEnumerable<string> roots, IEnumerable<string>? skip = null, long minimum = DefaultMinimum,
        Action<string>? progress = null, CancellationToken ct = default)
    {
        var skipped = (skip ?? []).Select(Full).ToList();
        var bySize = new Dictionary<long, List<(string Path, DateTime Modified)>>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        long count = 0;

        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = true,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System | CloudOnly,
        };
        foreach (var root in roots.Select(Full).Where(Directory.Exists).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (Inside(root, skipped)) continue;
            var files = new FileSystemEnumerable<(string Path, long Size, DateTime Modified)>(root,
                (ref FileSystemEntry e) => (e.ToFullPath(), e.Length, e.LastWriteTimeUtc.UtcDateTime), options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory && e.Length >= minimum,
                ShouldRecursePredicate = (ref FileSystemEntry e) => !Inside(e.ToFullPath(), skipped),
            };
            foreach (var f in files)
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(f.Path) || Inside(f.Path, skipped)) continue; // folders listed twice, or one inside another
                if (!bySize.TryGetValue(f.Size, out var list)) bySize[f.Size] = list = [];
                list.Add((f.Path, f.Modified));
                if (++count % 500 == 0) progress?.Invoke($"{count:N0} files looked at");
            }
        }

        var sets = new List<DuplicateSet>();
        var candidates = bySize.Where(g => g.Value.Count > 1).OrderByDescending(g => g.Key).ToList();
        var done = 0;
        foreach (var (size, files) in candidates)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Invoke($"Comparing {++done:N0} of {candidates.Count:N0} possible matches");
            foreach (var head in GroupBy(files, f => Hash(f.Path, Head, ct)))
            {
                // A file under 64 KB was read whole already.
                List<List<(string Path, DateTime Modified)>> whole = size <= Head ? [head] : GroupBy(head, f => Hash(f.Path, long.MaxValue, ct));
                foreach (var same in whole)
                    sets.Add(new DuplicateSet(size, same.OrderBy(f => f.Modified).Select(f => new DuplicateFile(f.Path, f.Modified)).ToList()));
            }
        }
        return sets.OrderByDescending(s => s.Wasted).ToList();
    }

    /// <summary>Groups of two or more that share a key; files that cannot be read are left out.</summary>
    private static List<List<(string Path, DateTime Modified)>> GroupBy(List<(string Path, DateTime Modified)> files, Func<(string Path, DateTime Modified), string?> key)
    {
        var groups = new Dictionary<string, List<(string, DateTime)>>();
        foreach (var f in files)
            if (key(f) is { } k)
            {
                if (!groups.TryGetValue(k, out var g)) groups[k] = g = [];
                g.Add(f);
            }
        return groups.Values.Where(g => g.Count > 1).ToList();
    }

    private static string? Hash(string path, long limit, CancellationToken ct)
    {
        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 16, FileOptions.SequentialScan);
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var buffer = new byte[1 << 16];
            long read = 0;
            int n;
            while (read < limit && (n = stream.Read(buffer, 0, (int)Math.Min(buffer.Length, limit - read))) > 0)
            {
                ct.ThrowIfCancellationRequested();
                sha.AppendData(buffer, 0, n);
                read += n;
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private static string Full(string path) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));

    private static bool Inside(string path, List<string> folders) =>
        folders.Any(f => path.Equals(f, StringComparison.OrdinalIgnoreCase)
            || path.StartsWith(f + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Whether a copy may still be removed: it is unchanged since the search, and at least one other copy is still there,
    /// unchanged, so the contents are never lost.
    /// </summary>
    public static bool SafeToRemove(DuplicateSet set, DuplicateFile file)
    {
        bool Unchanged(DuplicateFile f)
        {
            var info = new FileInfo(f.Path);
            return info.Exists && info.Length == set.Size && info.LastWriteTimeUtc == f.Modified;
        }
        return Unchanged(file) && set.Files.Any(f => f != file && Unchanged(f));
    }
}
