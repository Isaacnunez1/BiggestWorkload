using System.Globalization;

namespace Noctera.Core.Games;

/// <summary>
/// Unreal Engine games keep their video settings in %LocalAppData%\&lt;Project&gt;\Saved\Config\Windows\GameUserSettings.ini:
/// one quality per group (0 Low, 1 Medium, 2 High, 3 Epic) and the frame-rate limit. Fortnite, Marvel Rivals and Palworld share it.
/// </summary>
public class UnrealProfile(string id, string name, string[] exeNames, string[] relativeFile) : IGameProfile
{
    public string Id => id;
    public string Name => name;
    public IReadOnlyList<string> ExeNames { get; } = exeNames;
    public virtual string Note => $"Changes the quality settings and frame-rate limit in {name}'s own settings, the same as its graphics menu. Resolution and display mode are left as they are. {name} must be closed.";

    /// <summary>Unreal names the config folder Windows, WindowsClient or WindowsNoEditor depending on the engine version, and games change it with updates.</summary>
    private static readonly string[] ConfigFolders = ["Windows", "WindowsClient", "WindowsNoEditor"];

    public string? FindFile(GamePlaces places)
    {
        var at = Array.FindIndex(relativeFile, ConfigFolders.Contains);
        var candidates = at < 0
            ? [Path.Combine([places.LocalAppData, .. relativeFile])]
            : ConfigFolders.OrderBy(f => f == relativeFile[at] ? 0 : 1)
                .Select(f => Path.Combine([places.LocalAppData, .. relativeFile[..at], f, .. relativeFile[(at + 1)..]]));
        // The one the game wrote last is the one in use.
        return candidates.Where(File.Exists).OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
    }

    private static readonly string[] Levels = ["Low", "Medium", "High", "Epic", "Cinematic"];

    /// <summary>The menu's quality groups, and whether each is one of the heavy ones (Lumen lighting and shadows).</summary>
    private static readonly (string Key, string Label, bool Heavy, bool Cheap)[] Groups =
    [
        ("sg.ViewDistanceQuality", "View Distance", false, true),
        ("sg.TextureQuality", "Textures", false, true),
        ("sg.ShadowQuality", "Shadows", true, false),
        ("sg.GlobalIlluminationQuality", "Global Illumination", true, false),
        ("sg.ReflectionQuality", "Reflections", true, false),
        ("sg.AntiAliasingQuality", "Anti-Aliasing & Super Resolution", false, false),
        ("sg.EffectsQuality", "Effects", false, false),
        ("sg.PostProcessQuality", "Post Processing", false, false),
        ("sg.FoliageQuality", "Foliage", false, false),
        ("sg.ShadingQuality", "Shading", false, false),
    ];

    /// <summary>Quality for one group: heavy groups (lighting, shadows, reflections) come down first; cheap ones last.</summary>
    public static int LevelFor(GamingPower pc, bool heavy, bool cheap)
    {
        var level = pc.Tier switch { 5 => 3, 4 => 2, 3 => 2, 2 => 1, _ => 0 };
        if (cheap && pc.Tier is >= 1 and <= 4) level++;
        if (heavy && pc.Tier == 3) level--;
        return Math.Clamp(level, 0, 3);
    }

    public GamePlan Plan(string file, string content, GamingPower pc)
    {
        var s = TextSettings.Ini(content);
        if (s.Get("sg.ShadowQuality") is null) throw new FormatException($"This does not look like {name}'s settings file.");
        var changes = new List<GameSettingChange>();
        string Show(string v) => int.TryParse(v, out var n) && n is >= 0 and <= 4 ? Levels[n] : v;

        foreach (var (key, label, heavy, cheap) in Groups)
        {
            if (s.Get(key) is not { } before) continue;
            var level = LevelFor(pc, heavy, cheap);
            var why = heavy
                ? level == 3 ? "Full Lumen lighting and shadows: your graphics card carries them." : $"Lighting and shadows cost the most frames in {name}; this level keeps it smooth on this PC."
                : cheap
                    ? "Costs little speed and shows straight away, so it sits a step higher where the card allows."
                    : level == 3 ? "Epic, as your graphics card has room for it." : $"Matched to a {pc.TierName.ToLowerInvariant()} PC.";
            changes.Add(new(label, Show(before), Levels[level], why));
            s.Set(key, level.ToString(CultureInfo.InvariantCulture));
        }

        if (s.Get("FrameRateLimit") is { } limit && limit.Contains('.'))
        {
            var fps = pc.TargetFps;
            var before = double.TryParse(limit, NumberStyles.Float, CultureInfo.InvariantCulture, out var b) ? (b <= 0 ? "Unlimited" : $"{b:0} fps") : limit;
            changes.Add(new("Frame Rate Limit", before, $"{fps} fps",
                $"Matches your {pc.RefreshHz} Hz screen. Frames past that are never shown; capping there keeps frame times even and the PC cooler."));
            s.Set("FrameRateLimit", fps.ToString("0.000000", CultureInfo.InvariantCulture));
        }

        return new GamePlan(Id, file, changes, s.Content);
    }
}

public sealed class FortniteProfile() : UnrealProfile("fortnite", "Fortnite",
    ["FortniteClient-Win64-Shipping.exe", "FortniteLauncher.exe"], ["FortniteGame", "Saved", "Config", "WindowsClient", "GameUserSettings.ini"])
{
    public override string Note => "Changes the quality settings and Frame Rate Limit in Fortnite's own settings, the same as its Video menu. Rendering mode, resolution and 3D resolution are left as they are. Fortnite must be closed.";
}

public sealed class MarvelRivalsProfile() : UnrealProfile("marvel-rivals", "Marvel Rivals",
    ["Marvel-Win64-Shipping.exe"], ["Marvel", "Saved", "Config", "Windows", "GameUserSettings.ini"]);

public sealed class PalworldProfile() : UnrealProfile("palworld", "Palworld",
    ["Palworld-Win64-Shipping.exe", "Palworld.exe"], ["Pal", "Saved", "Config", "Windows", "GameUserSettings.ini"]);

public sealed class PubgProfile() : UnrealProfile("pubg", "PUBG: Battlegrounds",
    ["TslGame.exe"], ["TslGame", "Saved", "Config", "WindowsNoEditor", "GameUserSettings.ini"]);

public sealed class SatisfactoryProfile() : UnrealProfile("satisfactory", "Satisfactory",
    ["FactoryGame-Win64-Shipping.exe", "FactoryGameSteam-Win64-Shipping.exe", "FactoryGameEGS-Win64-Shipping.exe"], ["FactoryGame", "Saved", "Config", "Windows", "GameUserSettings.ini"]);

public sealed class HogwartsLegacyProfile() : UnrealProfile("hogwarts-legacy", "Hogwarts Legacy",
    ["HogwartsLegacy.exe"], ["Hogwarts Legacy", "Saved", "Config", "WindowsNoEditor", "GameUserSettings.ini"]);

public sealed class TheFinalsProfile() : UnrealProfile("the-finals", "The Finals",
    ["Discovery.exe"], ["Discovery", "Saved", "Config", "WindowsClient", "GameUserSettings.ini"]);

public sealed class DeadByDaylightProfile() : UnrealProfile("dead-by-daylight", "Dead by Daylight",
    ["DeadByDaylight-Win64-Shipping.exe", "DeadByDaylight-EGS-Shipping.exe"], ["DeadByDaylight", "Saved", "Config", "WindowsClient", "GameUserSettings.ini"]);

public sealed class WukongProfile() : UnrealProfile("black-myth-wukong", "Black Myth: Wukong",
    ["b1-Win64-Shipping.exe"], ["b1", "Saved", "Config", "Windows", "GameUserSettings.ini"]);

public sealed class Remnant2Profile() : UnrealProfile("remnant-2", "Remnant II",
    ["Remnant2-Win64-Shipping.exe"], ["Remnant2", "Saved", "Config", "Windows", "GameUserSettings.ini"]);

public sealed class ReadyOrNotProfile() : UnrealProfile("ready-or-not", "Ready or Not",
    ["ReadyOrNot-Win64-Shipping.exe", "ReadyOrNotSteam-Win64-Shipping.exe"], ["ReadyOrNot", "Saved", "Config", "Windows", "GameUserSettings.ini"]);
