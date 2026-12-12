using System.IO.Enumeration;

namespace Noctera.Core.Storage;

/// <summary>A folder, or a file, and how much space it takes, its contents included.</summary>
public sealed class StorageNode(string name, string path, bool isFolder)
{
    public string Name { get; } = name;
    public string Path { get; } = path;
    public bool IsFolder { get; } = isFolder;
    public long Bytes { get; set; }
    public long Files { get; set; }
    public StorageNode? Parent { get; set; }
    /// <summary>Sub-folders, and the largest files directly inside (small ones are only counted).</summary>
    public List<StorageNode> Children { get; } = [];

    /// <summary>Takes this node out of the map after it was deleted, so the sizes above it shrink.</summary>
    public void Remove()
    {
        for (var p = Parent; p is not null; p = p.Parent) { p.Bytes -= Bytes; p.Files -= Files; }
        Parent?.Children.Remove(this);
    }
}

/// <summary>
/// Measures what fills a drive. Read-only. Links and junctions are not followed, so nothing is counted twice,
/// and folders Windows will not open are skipped.
/// </summary>
public static class StorageMap
{
    public const int FilesKeptPerFolder = 12;

    public static StorageNode Scan(string root, Action<long>? progress = null, CancellationToken ct = default)
    {
        var node = new StorageNode(root, root, true);
        long seen = 0;
        Walk(node, ref seen, progress, ct);
        return node;
    }

    private static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
        RecurseSubdirectories = false,
    };

    private static void Walk(StorageNode folder, ref long seen, Action<long>? progress, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var files = new List<StorageNode>();
        var folders = new List<StorageNode>();
        try
        {
            var entries = new FileSystemEnumerable<(string Name, string Path, bool Dir, long Size)>(folder.Path,
                (ref FileSystemEntry e) => (e.FileName.ToString(), e.ToFullPath(), e.IsDirectory, e.IsDirectory ? 0 : e.Length), Options);
            foreach (var e in entries)
            {
                if (e.Dir) folders.Add(new StorageNode(e.Name, e.Path, true) { Parent = folder });
                else
                {
                    folder.Bytes += e.Size;
                    folder.Files++;
                    files.Add(new StorageNode(e.Name, e.Path, false) { Bytes = e.Size, Files = 1, Parent = folder });
                    if (++seen % 5000 == 0) progress?.Invoke(seen);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        foreach (var sub in folders)
        {
            Walk(sub, ref seen, progress, ct);
            folder.Bytes += sub.Bytes;
            folder.Files += sub.Files;
            folder.Children.Add(sub);
        }
        folder.Children.AddRange(files.OrderByDescending(f => f.Bytes).Take(FilesKeptPerFolder));
        folder.Children.Sort((a, b) => b.Bytes.CompareTo(a.Bytes));
    }

    /// <summary>
    /// Whether Noctera offers to send something to the Recycle Bin: never a drive itself, Windows, installed programs,
    /// or app data, where deleting breaks things. Those are better handled by Clean up or by uninstalling.
    /// </summary>
    public static bool CanRecycle(string path, string windowsFolder, IEnumerable<string> protectedFolders)
    {
        var full = System.IO.Path.GetFullPath(path).TrimEnd('\\', '/');
        if (System.IO.Path.GetPathRoot(full)?.TrimEnd('\\', '/') == full) return false;
        foreach (var p in protectedFolders.Append(windowsFolder).Where(p => !string.IsNullOrEmpty(p)))
        {
            var guard = System.IO.Path.GetFullPath(p).TrimEnd('\\', '/');
            if (full.Equals(guard, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(guard + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                || guard.StartsWith(full + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))   // a folder holding a protected one
                return false;
        }
        return true;
    }
}
