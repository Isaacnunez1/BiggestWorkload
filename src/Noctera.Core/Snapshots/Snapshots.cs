using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Noctera.Core.Snapshots;

/// <summary>What the person chose on the Snapshots page.</summary>
public sealed record SnapshotSettings
{
    public bool Enabled { get; init; }
    /// <summary>Folders whose project files are kept, subfolders included.</summary>
    public List<string> Folders { get; init; } = [];
    /// <summary>Keep project files saved anywhere on the PC's own drives, not only in chosen folders.</summary>
    public bool Everywhere { get; init; }
    /// <summary>
    /// On network drives, keep only files worked on at this PC, not colleagues' saves to the same share.
    /// Saves on this PC's own drives always count.
    /// </summary>
    public bool OnlyMine { get; init; } = true;
    /// <summary>Where the copies go. Null means the default, in AppData\Local\Noctera\Snapshots.</summary>
    public string? Root { get; init; }
    /// <summary>The most space snapshots may take, in GB. The oldest go first; the newest of each file never does.</summary>
    public int BudgetGb { get; init; } = 25;
    /// <summary>
    /// Auto-save follows whatever is open in a creative app, wherever it is saved (this PC, the desktop, a shared drive).
    /// On by default: nobody should have to point Noctera at the file they are working on.
    /// </summary>
    public bool AutoSaveOpen { get; init; } = true;
    /// <summary>Open files the person said not to copy (a reference model, say).</summary>
    public List<string> AutoSaveSkipped { get; init; } = [];
    /// <summary>Files copied whether or not they are open, every <see cref="IntervalMinutes"/> while they change.</summary>
    public List<string> AutoSaveFiles { get; init; } = [];
    /// <summary>How often the chosen files are copied: 5, 10, 15, 30 or 60 minutes.</summary>
    public int IntervalMinutes { get; init; } = 10;
    /// <summary>A copy straight away when a creative app looks like it may crash (hung, a long operation, memory, heat).</summary>
    public bool CrashGuard { get; init; } = true;
    /// <summary>When copies were brought back, for "brought back this month". Only the last year is kept.</summary>
    public List<DateTime> Restores { get; init; } = [];
}

/// <summary>What auto-save did this month, in one line, so the work it saves is seen.</summary>
public static class SnapshotMonth
{
    public static string Line(IEnumerable<SnapshotFile> files, IEnumerable<SnapshotFile> crashFiles, IEnumerable<DateTime> restores, DateTime now)
    {
        var start = new DateTime(now.Year, now.Month, 1);
        var kept = files.Sum(f => f.Versions.Count(v => v.TakenAt >= start));
        var crash = crashFiles.Sum(f => f.Versions.Count(v => v.TakenAt >= start));
        var back = restores.Count(d => d >= start);
        if (kept + crash + back == 0) return "";
        var parts = new List<string> { kept == 1 ? "1 copy kept" : $"{kept} copies kept" };
        if (crash > 0) parts.Add(crash == 1 ? "1 crash backup" : $"{crash} crash backups");
        if (back > 0) parts.Add(back == 1 ? "1 file brought back" : $"{back} files brought back");
        return "This month: " + string.Join(" · ", parts);
    }

    /// <summary>The restores to keep after one more at <paramref name="now"/>.</summary>
    public static List<DateTime> WithRestore(IEnumerable<DateTime> restores, DateTime now) =>
        [.. restores.Where(d => d > now.AddYears(-1)), now];
}

/// <summary>Which files are project files worth keeping, and which are temporary or the apps' own backups.</summary>
public static class SnapshotRules
{
    public static readonly IReadOnlyDictionary<string, string> ProjectTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [".3dm"] = "Rhino", [".gh"] = "Grasshopper", [".ghx"] = "Grasshopper",
        [".zpr"] = "ZBrush", [".ztl"] = "ZBrush",
        [".blend"] = "Blender",
        [".max"] = "3ds Max", [".ma"] = "Maya", [".mb"] = "Maya",
        [".c4d"] = "Cinema 4D", [".hip"] = "Houdini", [".hiplc"] = "Houdini", [".hipnc"] = "Houdini",
        [".skp"] = "SketchUp", [".spp"] = "Substance 3D Painter", [".bip"] = "KeyShot",
        [".psd"] = "Photoshop", [".psb"] = "Photoshop", [".ai"] = "Illustrator",
        [".prproj"] = "Premiere Pro", [".aep"] = "After Effects",
    };

    public static bool IsProjectFile(string path)
    {
        var name = Path.GetFileName(path.Replace('\\', '/'));
        if (name.Length == 0 || name.StartsWith("~$") || name.StartsWith('.') || name.StartsWith("~")) return false;
        if (!ProjectTypes.ContainsKey(Path.GetExtension(name))) return false;
        // Apps' own autosave and backup folders, and anything inside Noctera's snapshots.
        var p = path.Replace('/', '\\');
        return !p.Contains(@"\QuickSave\", StringComparison.OrdinalIgnoreCase)
               && !p.Contains(@"\AutoSave\", StringComparison.OrdinalIgnoreCase)
               && !p.Contains(@"\Noctera\Snapshots\", StringComparison.OrdinalIgnoreCase)
               && !p.Contains(@"\Noctera Snapshots\", StringComparison.OrdinalIgnoreCase);
    }
}

public static class SnapshotPlaces
{
    // Only at the top of a drive, so a project folder called "Windows" or "Temp" is still kept.
    private static readonly string[] RootOnly = [@"\Windows\", @"\Program Files\", @"\Program Files (x86)\", @"\ProgramData\", @"\Recovery\", @"\Temp\", @"\$WinREAgent\"];
    private static readonly string[] Anywhere = [@"\AppData\", @"\$Recycle.Bin\", @"\System Volume Information\", @"\node_modules\", @"\steamapps\"];

    /// <summary>
    /// When watching every drive: places that hold Windows, programs, app data or the Recycle Bin, never someone's own projects.
    /// </summary>
    public static bool IsSkippedWhenEverywhere(string path)
    {
        var p = path.Replace('/', '\\');
        var rest = p.Length > 2 && p[1] == ':' ? p[2..] : p;
        return RootOnly.Any(r => rest.StartsWith(r, StringComparison.OrdinalIgnoreCase))
               || Anywhere.Any(s => p.Contains(s, StringComparison.OrdinalIgnoreCase));
    }
}

/// <summary>Tells this PC's saves from colleagues' saves on a shared drive.</summary>
public static class SnapshotOwnership
{
    /// <summary>
    /// A file counts as worked on here when an app window on this PC shows its name (Rhino, Blender,
    /// Photoshop and most others put the open file in the title), or when this PC opened it lately
    /// (Windows' Recent list, given as file names such as "Pavilion.3dm").
    /// </summary>
    public static bool IsMine(string path, IEnumerable<string> windowTitles, IEnumerable<string> recentNames)
    {
        var name = System.IO.Path.GetFileName(path.Replace('\\', '/'));
        if (name.Length == 0) return false;
        var bare = System.IO.Path.GetFileNameWithoutExtension(name);
        foreach (var title in windowTitles)
        {
            if (ContainsWord(title, name)) return true;
            // Some apps leave the extension out of the title; only trust distinctive names then.
            if (bare.Length >= 6 && ContainsWord(title, bare)) return true;
        }
        return recentNames.Any(r => string.Equals(r, name, StringComparison.OrdinalIgnoreCase));
    }

    private static bool ContainsWord(string text, string word)
    {
        for (var i = text.IndexOf(word, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(word, i + 1, StringComparison.OrdinalIgnoreCase))
        {
            // And start there: after a path, a bracket or " - ", not mid-name ("facade.3dm" is not "Pavilion facade.3dm").
            var lead = text[..i].TrimEnd();
            var before = lead.Length == 0 || lead[^1] is '\\' or '/' or '[' or '(' or '"' or '\'' or '-' or '|' or ':' or '*' || (i > 0 && text[i - 1] is '\\' or '/' or '[' or '(' or '"');
            // The name must end there: "Pavilion" is not "Pavilion facade".
            var rest = text[(i + word.Length)..].TrimStart();
            var after = rest.Length == 0 || (!char.IsLetterOrDigit(rest[0]) && rest[0] != '.' && rest[0] != '_');
            if (before && after) return true;
        }
        return false;
    }
}

public sealed record SnapshotVersion(string Path, DateTime TakenAt, long Size);

/// <summary>One project file and its kept copies, newest first.</summary>
public sealed record SnapshotFile(string Source, string Folder, IReadOnlyList<SnapshotVersion> Versions)
{
    public string Name => System.IO.Path.GetFileName(Source.Replace('\\', '/'));
    public long Size => Versions.Sum(v => v.Size);
}

public enum SnapshotOutcome { Taken, Replaced, Unchanged, Busy, Missing }

/// <summary>
/// Keeps copies of project files: a folder per file, each copy numbered ("Tower_001.3dm") and dated by its file time.
/// Copies from before the numbering are named by their time, and still listed.
/// Never touches the original files except to read them.
/// </summary>
public sealed class SnapshotStore(string root)
{
    private const string TimeFormat = "yyyy-MM-dd HH-mm-ss";

    public static string DefaultRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "Snapshots");

    public string Root { get; } = root;

    /// <summary>
    /// Copies the file as the next numbered copy ("Tower_001.3dm", "Tower_002.3dm"…). A file that has not changed since
    /// its last copy is skipped. A file the app is still writing is reported Busy, to be tried again shortly.
    /// </summary>
    public async Task<SnapshotOutcome> TakeAsync(string source, DateTime now, CancellationToken ct = default)
    {
        var info = new FileInfo(source);
        if (!info.Exists) return SnapshotOutcome.Missing;
        var folder = FolderFor(source);
        Directory.CreateDirectory(folder);
        WriteSource(folder, source);

        var stamp = Note(folder, "last-write");
        var written = info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
        if (File.Exists(stamp) && await File.ReadAllTextAsync(stamp, ct) == written) return SnapshotOutcome.Unchanged;

        var target = NextName(folder, source, info.Extension);
        var partial = target + ".partial";
        try
        {
            await using (var from = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20, useAsync: true))
            await using (var to = new FileStream(partial, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20, useAsync: true))
                await from.CopyToAsync(to, ct);
            // If the app saved again while copying, this copy may be half old and half new: try again later.
            info.Refresh();
            if (info.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture) != written) { File.Delete(partial); return SnapshotOutcome.Busy; }
            File.Move(partial, target, overwrite: true);
            File.SetLastWriteTime(target, now);
        }
        catch (IOException)
        {
            if (File.Exists(partial)) File.Delete(partial);
            return SnapshotOutcome.Busy;
        }

        await File.WriteAllTextAsync(stamp, written, ct);
        return SnapshotOutcome.Taken;
    }

    /// <summary>
    /// Moves a copy made elsewhere (by the Rhino plug-in, with work not yet saved) in as the next numbered copy of
    /// <paramref name="source"/>. The file is moved, not copied; the original is never touched.
    /// </summary>
    public SnapshotOutcome Adopt(string source, string copy, DateTime now)
    {
        if (!File.Exists(copy)) return SnapshotOutcome.Missing;
        var folder = FolderFor(source);
        Directory.CreateDirectory(folder);
        WriteSource(folder, source);
        var extension = Path.GetExtension(source) is { Length: > 0 } e ? e : Path.GetExtension(copy);
        var target = NextName(folder, source, extension);
        File.Move(copy, target);
        File.SetLastWriteTime(target, now);
        return SnapshotOutcome.Taken;
    }

    /// <summary>
    /// Moves every copy of <paramref name="from"/> (a model never saved) under <paramref name="to"/>, its first name, oldest
    /// first and numbered after any copies <paramref name="to"/> already has: Untitled_001…003 become Pavilion_001…003, and
    /// the next copy is Pavilion_004. Each copy keeps its time. Returns how many moved.
    /// </summary>
    public int MoveCopies(string from, string to)
    {
        var folder = FolderFor(from);
        if (!Directory.Exists(folder)) return 0;
        var versions = Versions(folder, ReadSource(folder) ?? from).OrderBy(v => v.TakenAt).ToList();
        var target = FolderFor(to);
        Directory.CreateDirectory(target);
        WriteSource(target, to);
        var extension = Path.GetExtension(to) is { Length: > 0 } e ? e : ".3dm";
        var moved = 0;
        foreach (var v in versions)
        {
            File.Move(v.Path, NextName(target, to, extension));
            moved++;
        }
        if (!Directory.EnumerateFileSystemEntries(folder).Any()) Directory.Delete(folder);
        foreach (var kind in new[] { "source", "last-write" })
            if (File.Exists(Note(folder, kind)) && !Directory.Exists(folder)) File.Delete(Note(folder, kind));
        return moved;
    }

    /// <summary>"Tower_001.3dm", then one past the highest number in the folder, so a number is never used twice.</summary>
    public static string NextName(string folder, string source, string extension)
    {
        var stem = Stem(source);
        var highest = Directory.Exists(folder)
            ? Directory.GetFiles(folder).Select(f => Number(Path.GetFileNameWithoutExtension(f), stem)).DefaultIfEmpty(0).Max()
            : 0;
        return Path.Combine(folder, $"{stem}_{highest + 1:000}{extension.ToLowerInvariant()}");
    }

    /// <summary>The file's name without its extension, made safe for a file name.</summary>
    public static string Stem(string source)
    {
        var stem = Path.GetFileNameWithoutExtension(source.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) stem = stem.Replace(c, '_');
        return stem.Length == 0 ? "Untitled" : stem;
    }

    /// <summary>3 for "Tower_003"; 0 for anything else.</summary>
    private static int Number(string name, string stem) =>
        name.Length > stem.Length + 1 && name.StartsWith(stem + "_", StringComparison.OrdinalIgnoreCase)
        && int.TryParse(name[(stem.Length + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;

    public IReadOnlyList<SnapshotFile> List()
    {
        if (!Directory.Exists(Root)) return [];
        var files = new List<SnapshotFile>();
        foreach (var folder in Directory.GetDirectories(Root))
        {
            if (ReadSource(folder) is not { } source) continue;
            var versions = Versions(folder, source);
            if (versions.Count > 0) files.Add(new SnapshotFile(source, folder, versions));
        }
        return files.OrderByDescending(f => f.Versions[0].TakenAt).ToList();
    }

    /// <summary>
    /// Thins old copies: every copy from the last day; the last of each day for 30 days; the last of each week after that.
    /// Then, if over the budget, removes the oldest copies anywhere, but never the newest copy of a file.
    /// Returns the bytes freed.
    /// </summary>
    public long Prune(DateTime now, long budgetBytes)
    {
        long freed = 0;
        var keep = new List<SnapshotVersion>();
        var newest = new HashSet<string>();
        foreach (var file in List())
        {
            newest.Add(file.Versions[0].Path);
            var seenDays = new HashSet<DateTime>();
            var seenWeeks = new HashSet<(int, int)>();
            foreach (var v in file.Versions) // newest first, so the first of each day or week seen is its last copy
            {
                var age = now - v.TakenAt;
                var kept = age <= TimeSpan.FromDays(1) || v.Path == file.Versions[0].Path
                    || (age <= TimeSpan.FromDays(30) ? seenDays.Add(v.TakenAt.Date)
                        : seenWeeks.Add((ISOWeek.GetYear(v.TakenAt), ISOWeek.GetWeekOfYear(v.TakenAt))));
                if (kept) keep.Add(v);
                else freed += Delete(v);
            }
        }

        // Notes on files whose copies were all deleted.
        if (Directory.Exists(Notes))
            foreach (var note in Directory.GetFiles(Notes, "*.txt"))
            {
                var name = Path.GetFileName(note);
                var folder = Path.Combine(Root, name[..name.LastIndexOf('.', name.Length - 5)]);
                if (!Directory.Exists(folder)) try { File.Delete(note); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }

        var total = keep.Sum(v => v.Size);
        foreach (var v in keep.Where(v => !newest.Contains(v.Path)).OrderBy(v => v.TakenAt))
        {
            if (total <= budgetBytes) break;
            total -= v.Size;
            freed += Delete(v);
        }
        return freed;
    }

    /// <summary>Puts a copy of a version next to the original under the copy's own name ("Tower_003.3dm"), never replacing a file.</summary>
    public string RestoreCopy(SnapshotFile file, SnapshotVersion version)
    {
        var dir = Path.GetDirectoryName(file.Source);
        if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir))
            dir = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        var ext = Path.GetExtension(file.Source) is { Length: > 0 } e ? e : Path.GetExtension(version.Path);
        var name = Path.GetFileNameWithoutExtension(version.Path);
        if (!name.StartsWith(Stem(file.Source) + "_", StringComparison.OrdinalIgnoreCase)) // a copy from before the numbering
            name = $"{Stem(file.Source)} ({version.TakenAt.ToString("d MMM HH-mm", CultureInfo.InvariantCulture)})";
        var target = Path.Combine(dir, name + ext);
        for (var i = 2; File.Exists(target); i++) target = Path.Combine(dir, $"{name} ({i}){ext}");
        File.Copy(version.Path, target);
        return target;
    }

    private string FolderFor(string source)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(source.ToLowerInvariant())))[..8];
        var name = Path.GetFileName(source.Replace('\\', '/'));
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        return Path.Combine(Root, $"{name}-{hash}");
    }

    /// <summary>
    /// Noctera's own notes on each file (which original the copies are of, and when it last changed) live in one hidden
    /// folder, so the copies folders hold only the copies.
    /// </summary>
    private string Notes => Path.Combine(Root, ".noctera");

    private string Note(string folder, string kind) => Path.Combine(Notes, $"{Path.GetFileName(folder)}.{kind}.txt");

    private void WriteSource(string folder, string source)
    {
        if (!Directory.Exists(Notes))
        {
            var dir = Directory.CreateDirectory(Notes);
            try { dir.Attributes |= FileAttributes.Hidden; } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        File.WriteAllText(Note(folder, "source"), source);
    }

    /// <summary>The original these copies are of. Notes left beside the copies by earlier versions are moved away first.</summary>
    private string? ReadSource(string folder)
    {
        var old = Path.Combine(folder, "source.txt");
        try
        {
            if (File.Exists(old))
            {
                WriteSource(folder, File.ReadAllText(old).Trim());
                var oldStamp = Path.Combine(folder, "last-write.txt");
                if (File.Exists(oldStamp)) File.Move(oldStamp, Note(folder, "last-write"), overwrite: true);
                File.Delete(old);
            }
        }
        catch (IOException) { return File.Exists(old) ? File.ReadAllText(old).Trim() : null; }
        catch (UnauthorizedAccessException) { return File.Exists(old) ? File.ReadAllText(old).Trim() : null; }
        var note = Note(folder, "source");
        return File.Exists(note) ? File.ReadAllText(note).Trim() : null;
    }

    private static List<SnapshotVersion> Versions(string folder, string source)
    {
        var stem = Stem(source);
        return Directory.GetFiles(folder)
            .Where(f => !f.EndsWith(".txt") && !f.EndsWith(".partial"))
            .Select(f =>
            {
                var name = Path.GetFileNameWithoutExtension(f);
                if (Number(name, stem) > 0) return new SnapshotVersion(f, File.GetLastWriteTime(f), new FileInfo(f).Length);
                return DateTime.TryParseExact(name, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out var t)
                    ? new SnapshotVersion(f, t, new FileInfo(f).Length) : null;
            })
            .OfType<SnapshotVersion>()
            .OrderByDescending(v => v.TakenAt).ThenByDescending(v => Number(Path.GetFileNameWithoutExtension(v.Path), stem))
            .ToList();
    }

    private static long Delete(SnapshotVersion v)
    {
        try { File.Delete(v.Path); return v.Size; }
        catch (IOException) { return 0; }
        catch (UnauthorizedAccessException) { return 0; }
    }
}

public sealed class SnapshotSettingsStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "snapshot-settings.json");

    public SnapshotSettings Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<SnapshotSettings>(File.ReadAllText(file), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException) { return new(); }
    }

    public void Save(SnapshotSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, JsonSerializer.Serialize(s, Json));
    }
}
