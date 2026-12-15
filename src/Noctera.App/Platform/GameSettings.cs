using System.Diagnostics;
using System.IO;
using System.Text;
using Noctera.Core.Doctor;
using Noctera.Core.Games;
using Noctera.Core.Restore;

namespace Noctera.App.Platform;

/// <summary>Reads and writes games' own settings files. Only while the game is closed; the old file is kept for Undo.</summary>
public sealed class GameSettingsService
{
    public const string Action = "game-settings";
    private readonly bool _demo;

    public GameSettingsService(bool demo, string demoFolder)
    {
        _demo = demo;
        Places = demo
            ? new GamePlaces(demoFolder, demoFolder, demoFolder, demoFolder)
            : new GamePlaces(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
                SteamFolder());
        if (demo) DemoGames.Create(demoFolder);
        Boost = new RobloxBoostService(Places, demo ? Path.Combine(demoFolder, "roblox-boost.json") : RobloxBoostService.DefaultFile, demo);
        Profiles =
        [
            new RobloxProfile(() => Boost.Level), new FortniteProfile(), new MinecraftProfile(), new CounterStrikeProfile(), new MarvelRivalsProfile(), new PalworldProfile(),
            new PubgProfile(), new TheFinalsProfile(), new DeadByDaylightProfile(), new SatisfactoryProfile(), new HogwartsLegacyProfile(),
            new WukongProfile(), new Remnant2Profile(), new ReadyOrNotProfile(),
        ];
        // Demo mode starts with automatic matching off, so the page shows what Apply would do.
        _autoStore = new GameAutoStore(demo ? Path.Combine(demoFolder, "game-settings.json") : GameAutoStore.DefaultFile);
        Auto = demo && !File.Exists(Path.Combine(demoFolder, "game-settings.json")) ? new GameAutoState { Enabled = false } : _autoStore.Load();
    }

    private readonly GameAutoStore _autoStore;
    public GameAutoState Auto { get; private set; }

    public void SaveAuto(GameAutoState state)
    {
        Auto = state;
        try { _autoStore.Save(state); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    /// <summary>
    /// Matches every supported game that is installed, closed and not yet matched for this PC.
    /// Runs off the UI thread; returns the restore points to save, one per game changed.
    /// </summary>
    public IReadOnlyList<(IGameProfile Game, RestorePoint Point)> MatchAutomatically(GamingPower pc, ISet<string> runningExes)
    {
        var done = new List<(IGameProfile, RestorePoint)>();
        if (!Auto.Enabled) return done;
        foreach (var game in Profiles)
        {
            if (game.ExeNames.Any(runningExes.Contains)) continue;
            try
            {
                if (game.FindFile(Places) is not { } file) continue;
                var read = Read(file);
                var plan = game.Plan(file, read, pc);
                if (!Auto.ShouldMatch(game.Id, pc, plan))
                {
                    // Already as this PC wants it (matched by hand, or the person chose the same): remember that.
                    if (!plan.HasChanges && Auto.Matched.GetValueOrDefault(game.Id) != pc.Signature) SaveAuto(Auto.With(game.Id, pc));
                    continue;
                }
                done.Add((game, Apply(game, plan, read)));
                SaveAuto(Auto.With(game.Id, pc));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or System.Xml.XmlException)
            {
                Debug.WriteLine($"Matching {game.Name} skipped: {e.Message}");
            }
        }
        return done;
    }

    public IReadOnlyList<IGameProfile> Profiles { get; }

    /// <summary>
    /// Games matched for this PC whose settings no longer match it in several places (a game update reset them, or they
    /// were changed in the game), not said before. Each is remembered as said, so it comes up once per change.
    /// </summary>
    public IReadOnlyList<(IGameProfile Game, int Settings)> Drifted(GamingPower pc, ISet<string> runningExes)
    {
        var found = new List<(IGameProfile, int)>();
        foreach (var game in Profiles)
        {
            if (game.ExeNames.Any(runningExes.Contains)) continue;
            try
            {
                if (game.FindFile(Places) is not { } file) continue;
                var read = Read(file);
                var plan = game.Plan(file, read, pc);
                if (!Auto.HasDrifted(game.Id, pc, plan)) continue;
                var print = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(read)))[..16];
                if (Auto.DriftNoted.GetValueOrDefault(game.Id) == print) continue;
                SaveAuto(Auto.WithDriftNoted(game.Id, print));
                found.Add((game, plan.Settings.Count(s => s.Changes)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or InvalidOperationException or System.Xml.XmlException)
            {
                Debug.WriteLine($"Checking {game.Name} skipped: {e.Message}");
            }
        }
        return found;
    }

    /// <summary>Matches one game to this PC again, now. Returns the restore point to save.</summary>
    public RestorePoint PutBack(IGameProfile game, GamingPower pc)
    {
        var file = game.FindFile(Places) ?? throw new InvalidOperationException($"{game.Name}'s settings were not found.");
        var read = Read(file);
        return Apply(game, game.Plan(file, read, pc), read);
    }

    /// <summary>Roblox's Fast Flags: written with its settings at Balanced and Max FPS, and kept after Roblox updates.</summary>
    public RobloxBoostService Boost { get; }

    /// <summary>Steam records where it is installed; most people keep the default folder.</summary>
    private static string? SteamFolder()
    {
        try
        {
            using var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is string path && Directory.Exists(path)) return Path.GetFullPath(path);
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        var fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Steam");
        return Directory.Exists(fallback) ? fallback : null;
    }
    public GamePlaces Places { get; }

    public bool IsRunning(IGameProfile game) =>
        !_demo && game.ExeNames.Any(exe =>
        {
            var ps = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            foreach (var p in ps) p.Dispose();
            return ps.Length > 0;
        });

    public static string Read(string file) => File.ReadAllText(file);

    /// <summary>
    /// Writes the plan if the file is still as it was read; returns the restore point to save. For Roblox, a level
    /// also writes its Fast Flags, kept in the same restore point so one Undo puts both back.
    /// </summary>
    public RestorePoint Apply(IGameProfile game, GamePlan plan, string readContent, RobloxBoostLevel? level = null, GamingPower? pc = null)
    {
        if (IsRunning(game)) throw new InvalidOperationException($"Close {game.Name} first: it writes its settings when it closes.");
        var bytes = File.ReadAllBytes(plan.File);
        var now = Decode(bytes, out var bom);
        if (now != readContent) throw new InvalidOperationException($"{game.Name}'s settings changed since they were read. Look again and retry.");
        Write(plan.File, plan.NewContent, bom);
        var previous = new Dictionary<string, string>
        {
            ["file"] = plan.File,
            ["content"] = Convert.ToBase64String(bytes),
            ["game"] = game.Id,
        };
        var changed = plan.Settings.Where(s => s.Changes).Select(c => $"{c.Setting} {c.Before} → {c.After}").ToList();
        if (game is RobloxProfile && level is { } l && pc is not null)
        {
            var flags = Boost.Preview(l, pc).Where(c => c.Changes).Select(c => $"{c.Setting} {c.Before} → {c.After}");
            changed.AddRange(flags);
            foreach (var kv in RobloxBoostService.Prefixed(Boost.Write(l, pc))) previous[kv.Key] = kv.Value;
            previous["level"] = l.ToString();
            changed.Insert(0, RobloxBoost.NameOf(l));
        }
        return new RestorePoint
        {
            Action = Action,
            Title = $"{game.Name} settings",
            Change = string.Join(" · ", changed),
            Previous = previous,
        };
    }

    private static string Decode(byte[] bytes, out bool bom)
    {
        bom = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF;
        return new UTF8Encoding(false).GetString(bom ? bytes[3..] : bytes);
    }

    private static void Write(string file, string text, bool bom)
    {
        var temp = file + ".noctera";
        File.WriteAllText(temp, text, new UTF8Encoding(bom));
        File.Move(temp, file, overwrite: true);
    }

    /// <summary>Puts a game's settings file back exactly as it was.</summary>
    public sealed class Undo(GameSettingsService service) : IFixHandler
    {
        public string Action => GameSettingsService.Action;

        public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
            throw new NotSupportedException("Game settings are changed from Play › Game settings.");

        public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
        {
            var game = service.Profiles.FirstOrDefault(p => p.Id == point.Previous.GetValueOrDefault("game"));
            if (game is not null && service.IsRunning(game)) throw new InvalidOperationException($"Close {game.Name} first.");
            File.WriteAllBytes(point.Previous["file"], Convert.FromBase64String(point.Previous["content"]));
            if (RobloxBoostService.Unprefixed(point.Previous) is { } boost) service.Boost.Restore(boost);
            return Task.CompletedTask;
        }
    }
}

/// <summary>Demo mode: a Roblox settings file in a temporary folder, so the page has something real to show.</summary>
internal static class DemoGames
{
    public static void Create(string folder)
    {
        void Write(string file, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (!File.Exists(file)) File.WriteAllText(file, text);
        }
        Write(Path.Combine(folder, ".minecraft", "options.txt"),
            "version:3955\nautoJump:false\nrenderDistance:12\nsimulationDistance:12\nentityDistanceScaling:1.0\ngraphicsMode:1\nao:true\nmaxFps:120\nenableVsync:true\nfov:0.0\n");
        Write(Path.Combine(folder, "FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini"),
            "[ScalabilityGroups]\r\nsg.ResolutionQuality=100.000000\r\nsg.ViewDistanceQuality=1\r\nsg.AntiAliasingQuality=1\r\nsg.ShadowQuality=1\r\nsg.GlobalIlluminationQuality=1\r\nsg.ReflectionQuality=1\r\nsg.PostProcessQuality=1\r\nsg.TextureQuality=1\r\nsg.EffectsQuality=1\r\nsg.FoliageQuality=1\r\nsg.ShadingQuality=1\r\n\r\n[/Script/FortniteGame.FortGameUserSettings]\r\nFrameRateLimit=60.000000\r\nbUseVSync=False\r\n");

        var roblox = Path.Combine(folder, "Roblox");
        Directory.CreateDirectory(roblox);
        var file = Path.Combine(roblox, "GlobalBasicSettings_13.xml");
        if (File.Exists(file)) return;
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="utf-8"?>
            <roblox xmlns:xmime="http://www.w3.org/2005/05/xmlmime" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance" xsi:noNamespaceSchemaLocation="http://www.roblox.com/roblox.xsd" version="4">
            	<External>null</External>
            	<External>nil</External>
            	<Item class="UserGameSettings" referent="RBXDEMO">
            		<Properties>
            			<int name="FramerateCap">-1</int>
            			<int name="GraphicsQualityLevel">5</int>
            			<float name="MasterVolume">0.8</float>
            			<token name="SavedQualityLevel">0</token>
            		</Properties>
            	</Item>
            </roblox>
            """);
    }
}
