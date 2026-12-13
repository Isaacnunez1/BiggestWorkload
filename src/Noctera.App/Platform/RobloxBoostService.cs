using System.IO;
using System.Text;
using System.Text.Json;
using Noctera.Core.Doctor;
using Noctera.Core.Games;
using Noctera.Core.Restore;

namespace Noctera.App.Platform;

/// <summary>
/// Roblox's extra boost: writes the chosen level's Fast Flags into every ClientAppSettings.json the player reads,
/// and writes them again when a Roblox update starts a fresh version folder without them.
/// </summary>
public sealed class RobloxBoostService
{
    public const string Action = "roblox-boost";
    private readonly GamePlaces _places;
    private readonly string _stateFile;
    private readonly string? _programFilesX86;

    private sealed record State(RobloxBoostLevel Level, string? Signature);
    private const string Prefix = "boost-";

    /// <summary>The boost's part of a Roblox settings restore point, under its own key prefix.</summary>
    public static Dictionary<string, string> Prefixed(Dictionary<string, string> previous) =>
        previous.ToDictionary(kv => Prefix + kv.Key, kv => kv.Value);

    public static Dictionary<string, string>? Unprefixed(IReadOnlyDictionary<string, string> point) =>
        point.Keys.Any(k => k.StartsWith(Prefix, StringComparison.Ordinal))
            ? point.Where(kv => kv.Key.StartsWith(Prefix, StringComparison.Ordinal)).ToDictionary(kv => kv.Key[Prefix.Length..], kv => kv.Value)
            : null;

    public RobloxBoostService(GamePlaces places, string stateFile, bool demo)
    {
        _places = places;
        _stateFile = stateFile;
        _programFilesX86 = demo ? null : Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
        if (demo) DemoRoblox(places.LocalAppData);
    }

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "roblox-boost.json");

    /// <summary>The level last applied (Off until the person picks one; Undo puts it back to Off).</summary>
    public RobloxBoostLevel Level => Load().Level;

    private State Load()
    {
        try { return File.Exists(_stateFile) ? JsonSerializer.Deserialize<State>(File.ReadAllText(_stateFile)) ?? new(RobloxBoostLevel.Optimal, null) : new(RobloxBoostLevel.Optimal, null); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(RobloxBoostLevel.Optimal, null); }
    }

    private void Save(State s)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_stateFile)!);
            File.WriteAllText(_stateFile, JsonSerializer.Serialize(s));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public IReadOnlyList<string> Targets() => RobloxBoost.Targets(_places, _programFilesX86);

    /// <summary>Roblox (or a launcher that runs it) is on this PC.</summary>
    public bool Installed => Targets().Count > 0;

    /// <summary>Launchers found, by name: their own Fast Flag list is changed too, as they copy it over Roblox's.</summary>
    public IReadOnlyList<string> LaunchersFound() => Targets().Select(RobloxBoost.LauncherOf).OfType<string>().ToList();

    private static string? ReadOrNull(string file) => File.Exists(file) ? Decode(File.ReadAllBytes(file)) : null;

    private static string Decode(byte[] bytes) =>
        new UTF8Encoding(false).GetString(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? bytes[3..] : bytes);

    /// <summary>What a level would change, read from the first file (Roblox's own when there is one).</summary>
    public IReadOnlyList<GameSettingChange> Preview(RobloxBoostLevel level, GamingPower pc)
    {
        var first = Targets().FirstOrDefault();
        return first is null ? [] : RobloxBoost.Plan(ReadOrNull(first), level, pc).Changes;
    }

    /// <summary>
    /// Writes the level into every file and remembers it. Returns what Undo needs to put the files back as they were,
    /// to keep inside the Roblox settings' restore point.
    /// </summary>
    public Dictionary<string, string> Write(RobloxBoostLevel level, GamingPower pc)
    {
        var targets = Targets();
        var previous = new Dictionary<string, string> { ["count"] = targets.Count.ToString(), ["level"] = Level.ToString() };
        for (var i = 0; i < targets.Count; i++)
        {
            var file = targets[i];
            var before = ReadOrNull(file);
            var plan = RobloxBoost.Plan(before, level, pc);
            previous[$"file{i}"] = file;
            previous[$"existed{i}"] = File.Exists(file) ? "1" : "0";
            previous[$"content{i}"] = File.Exists(file) ? Convert.ToBase64String(File.ReadAllBytes(file)) : "";
            if (before is null && level == RobloxBoostLevel.Optimal) continue;   // nothing to take out of a file that isn't there
            Write(file, plan.NewContent);
        }
        Save(new State(level, pc.Signature));
        return previous;
    }

    /// <summary>Puts every file back as <see cref="Write"/> found it, and the level that was on then.</summary>
    public void Restore(IReadOnlyDictionary<string, string> previous)
    {
        var count = int.TryParse(previous.GetValueOrDefault("count"), out var n) ? n : 0;
        for (var i = 0; i < count; i++)
        {
            var file = previous[$"file{i}"];
            if (previous.GetValueOrDefault($"existed{i}") == "1")
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllBytes(file, Convert.FromBase64String(previous[$"content{i}"]));
            }
            else if (File.Exists(file)) File.Delete(file);
        }
        var level = Enum.TryParse<RobloxBoostLevel>(previous.GetValueOrDefault("level"), out var l) ? l : RobloxBoostLevel.Optimal;
        Save(new State(level, null));
    }

    /// <summary>
    /// After a Roblox update the new version folder has no flags: writes them again. Cheap when nothing is missing.
    /// Returns true when it wrote something.
    /// </summary>
    public bool KeepApplied(GamingPower pc)
    {
        var state = Load();
        if (state.Level == RobloxBoostLevel.Optimal) return false;
        var wrote = false;
        foreach (var file in Targets())
        {
            try
            {
                var now = ReadOrNull(file);
                if (RobloxBoost.Carries(now, state.Level, pc)) continue;
                Write(file, RobloxBoost.Plan(now, state.Level, pc).NewContent);
                wrote = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { }
        }
        return wrote;
    }

    private static void Write(string file, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var temp = file + ".noctera";
        File.WriteAllText(temp, text, new UTF8Encoding(false));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Restore points from the first version of the boost, which had its own card (v0.1.63).</summary>
    public sealed class Undo(RobloxBoostService service) : IFixHandler
    {
        public string Action => RobloxBoostService.Action;

        public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
            throw new NotSupportedException("Roblox is changed from Focus › Game settings.");

        public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
        {
            service.Restore(point.Previous.Where(kv => kv.Key != "level").ToDictionary(kv => kv.Key, kv => kv.Value));
            return Task.CompletedTask;
        }
    }

    /// <summary>Demo mode: a Roblox version folder, and Bloxstrap, so the card has something to show.</summary>
    private static void DemoRoblox(string folder)
    {
        var version = Path.Combine(folder, "Roblox", "Versions", "version-demo");
        Directory.CreateDirectory(version);
        var exe = Path.Combine(version, "RobloxPlayerBeta.exe");
        if (!File.Exists(exe)) File.WriteAllText(exe, "");
        Directory.CreateDirectory(Path.Combine(folder, "Bloxstrap", "Modifications"));
    }
}
