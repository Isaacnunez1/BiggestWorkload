using System.IO;
using System.Runtime.InteropServices;
using Noctera.Core.Cleanup;

namespace Noctera.App.Platform;

public sealed record LeftoverResult(int Removed, long Bytes, int Skipped);

public interface ILeftoverCleaner
{
    Task<IReadOnlyList<Leftover>> FindAsync(CancellationToken ct = default);
    /// <summary>Files go to the Recycle Bin; cache folders marked Permanent are deleted outright.</summary>
    Task<LeftoverResult> RemoveAsync(IReadOnlyList<Leftover> chosen, CancellationToken ct = default);
}

internal sealed class WindowsLeftoverCleaner(Func<IEnumerable<string>> projectFolders) : ILeftoverCleaner
{
    private static string Local => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    public Task<IReadOnlyList<Leftover>> FindAsync(CancellationToken ct = default) => Task.Run(() =>
    {
        var system = Path.GetPathRoot(Environment.SystemDirectory) ?? @"C:\";
        var places = new LeftoverPlaces(
            Local, Path.GetTempPath(),
            Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            projectFolders().Concat(SnapshotService.SuggestFolders()).Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            Path.Combine(system, "tmp"));
        return CreativeLeftovers.Find(places, ct);
    }, ct);

    public Task<LeftoverResult> RemoveAsync(IReadOnlyList<Leftover> chosen, CancellationToken ct = default) => Task.Run(() =>
    {
        int removed = 0, skipped = 0;
        long bytes = 0;
        foreach (var item in chosen)
        {
            ct.ThrowIfCancellationRequested();
            var ok = item.Kind.Permanent ? DeleteCache(item.Path) : ToRecycleBin(item.Path);
            if (ok) { removed++; bytes += item.Bytes; } else skipped++;
        }
        return new LeftoverResult(removed, bytes, skipped);
    }, ct);

    /// <summary>Only Unreal's own cache folders, and never through a link.</summary>
    private static bool DeleteCache(string dir)
    {
        var unreal = Path.Combine(Local, "UnrealEngine") + Path.DirectorySeparatorChar;
        if (!dir.StartsWith(unreal, StringComparison.OrdinalIgnoreCase) || !dir.EndsWith("DerivedDataCache", StringComparison.OrdinalIgnoreCase)) return false;
        if (!Directory.Exists(dir) || new DirectoryInfo(dir).LinkTarget is not null) return false;
        var anyLeft = false;
        foreach (var f in Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }))
        {
            try { File.Delete(f); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { anyLeft = true; }
        }
        return !anyLeft;
    }

    private static bool ToRecycleBin(string path)
    {
        if (!File.Exists(path)) return false;
        var op = new ShFileOp
        {
            wFunc = 3, // FO_DELETE
            pFrom = path + "\0\0",
            fFlags = 0x40 | 0x10 | 0x400 | 0x4 | 0x4000, // allow undo, no confirmation, no error UI, silent, warn if it cannot go to the bin
        };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ShFileOp
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [MarshalAs(UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperation(ref ShFileOp op);
}

/// <summary>Demo mode: made-up leftovers; removing only pretends.</summary>
internal sealed class SampleLeftoverCleaner : ILeftoverCleaner
{
    private List<Leftover> _items =
    [
        new(CreativeLeftovers.RhinoBackup, @"C:\Users\you\Documents\Rhino projects\Pavilion facade.3dmbak", false, 1_180_000_000, DateTime.Now.AddDays(-2)),
        new(CreativeLeftovers.RhinoBackup, @"C:\Users\you\Documents\Rhino projects\Old\Competition entry.3dmbak", false, 640_000_000, DateTime.Now.AddDays(-210)),
        new(CreativeLeftovers.RhinoBackup, @"C:\Users\you\Documents\Rhino projects\Chair study.3dmbak", false, 36_000_000, DateTime.Now.AddDays(-40)),
        new(CreativeLeftovers.RhinoAutosave, @"C:\Users\you\AppData\Local\Temp\RhinoAutoSave_3.3dm", false, 920_000_000, DateTime.Now.AddDays(-12)),
        new(CreativeLeftovers.ZBrushQuickSave, @"C:\Users\Public\Documents\ZBrushData2024\QuickSave\QuickSave1.ZPR", false, 1_400_000_000, DateTime.Now.AddDays(-30)),
        new(CreativeLeftovers.ZBrushQuickSave, @"C:\Users\Public\Documents\ZBrushData2024\QuickSave\QuickSave2.ZPR", false, 1_350_000_000, DateTime.Now.AddDays(-1)),
        new(CreativeLeftovers.BlenderBackup, @"C:\Users\you\Documents\Blender\Lookdev.blend1", false, 310_000_000, DateTime.Now.AddDays(-5)),
        new(CreativeLeftovers.UnrealCache, @"C:\Users\you\AppData\Local\UnrealEngine\Common\DerivedDataCache", true, 38_500_000_000, DateTime.Now.AddDays(-3)),
    ];

    public async Task<IReadOnlyList<Leftover>> FindAsync(CancellationToken ct = default)
    {
        await Task.Delay(600, ct);
        return _items;
    }

    public async Task<LeftoverResult> RemoveAsync(IReadOnlyList<Leftover> chosen, CancellationToken ct = default)
    {
        await Task.Delay(900, ct);
        _items = _items.Where(i => !chosen.Any(c => c.Path == i.Path)).ToList();
        return new LeftoverResult(chosen.Count, chosen.Sum(c => c.Bytes), 0);
    }
}
