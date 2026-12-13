using System.Text.Json;
using System.Text.Json.Nodes;

namespace Noctera.Core.Games;

/// <summary>
/// How Roblox is tuned on this PC. Optimal: the best looks it holds smoothly (no Fast Flags). Balanced: a step lighter,
/// for when Optimal still stutters. Max FPS: the most frames, the plainest looks.
/// </summary>
public enum RobloxBoostLevel { Optimal, Balanced, MaxFps }

/// <summary>One Fast Flag Noctera sets, in plain words.</summary>
public sealed record RobloxFlag(string Name, string Value, string Setting, string Shown, string Why);

/// <summary>
/// Roblox's extra boost: Fast Flags in ClientAppSettings.json, the only local tuning Roblox still reads.
/// Since 29 September 2025 the Roblox player ignores every flag that is not on its allowlist, so Noctera only ever
/// writes allowlisted ones, and leaves any other flag in the file exactly as it is.
/// </summary>
public static class RobloxBoost
{
    /// <summary>The flags Roblox lets players set locally (its allowlist, which Roblox may change).</summary>
    public static readonly IReadOnlySet<string> Allowlist = new HashSet<string>(StringComparer.Ordinal)
    {
        "DFIntCSGLevelOfDetailSwitchingDistance", "DFIntCSGLevelOfDetailSwitchingDistanceL12",
        "DFIntCSGLevelOfDetailSwitchingDistanceL23", "DFIntCSGLevelOfDetailSwitchingDistanceL34",
        "FFlagHandleAltEnterFullscreenManually", "DFFlagTextureQualityOverrideEnabled", "DFIntTextureQualityOverride",
        "FIntDebugForceMSAASamples", "DFFlagDisableDPIScale", "FFlagDebugGraphicsPreferD3D11", "FFlagDebugSkyGray",
        "DFFlagDebugPauseVoxelizer", "DFIntDebugFRMQualityLevelOverride", "FIntFRMMaxGrassDistance",
        "FIntFRMMinGrassDistance", "FFlagDebugGraphicsPreferVulkan", "FFlagDebugGraphicsPreferOpenGL",
        "FIntGrassMovementReducedMotionFactor",
    };

    /// <summary>Every flag a level can set: switching level (or off) takes back the ones no longer wanted.</summary>
    public static readonly IReadOnlyList<string> Managed =
    [
        "DFFlagTextureQualityOverrideEnabled", "DFIntTextureQualityOverride", "FIntDebugForceMSAASamples",
        "FIntFRMMinGrassDistance", "FIntFRMMaxGrassDistance",
        "DFIntCSGLevelOfDetailSwitchingDistance", "DFIntCSGLevelOfDetailSwitchingDistanceL12",
        "DFIntCSGLevelOfDetailSwitchingDistanceL23", "DFIntCSGLevelOfDetailSwitchingDistanceL34",
        "DFIntDebugFRMQualityLevelOverride", "FFlagDebugSkyGray",
    ];

    public static string NameOf(RobloxBoostLevel level) => level switch
    {
        RobloxBoostLevel.Balanced => "Balanced",
        RobloxBoostLevel.MaxFps => "Max FPS",
        _ => "Optimal",
    };

    /// <summary>Whether this PC is one the boost really helps: integrated or entry graphics, a small processor or little memory.</summary>
    public static bool Helps(GamingPower pc) => pc.Tier <= 2 || pc.WeakCpu || pc.RamGb is > 0 and < 8;

    /// <summary>
    /// The flags for a level on this PC. Optimal sets none. Balanced always lightens textures, anti-aliasing and grass
    /// (textures more on cards short of graphics memory); Max FPS takes everything off that costs frames.
    /// </summary>
    public static IReadOnlyList<RobloxFlag> Flags(RobloxBoostLevel level, GamingPower pc)
    {
        var flags = new List<RobloxFlag>();
        if (level == RobloxBoostLevel.Optimal) return flags;
        var max = level == RobloxBoostLevel.MaxFps;
        var weakGraphics = pc.Tier <= 1 || pc.RamGb is > 0 and < 8;

        var q = max ? 0 : weakGraphics ? 1 : 2;
        flags.Add(new("DFFlagTextureQualityOverrideEnabled", "True", "Texture quality", q switch { 0 => "Lowest", 1 => "Low", _ => "Medium" },
            "Smaller textures fit in less graphics memory, which is where Roblox stutters as you move between areas."));
        flags.Add(new("DFIntTextureQualityOverride", q.ToString(), "Texture quality level", q.ToString(), "Roblox's scale runs from 0 (lowest) to 3."));
        flags.Add(new("FIntDebugForceMSAASamples", "1", "Anti-aliasing", "Off",
            "Smoothing edges draws each pixel several times. Off gives those frames back; edges look a little sharper."));
        flags.Add(new("FIntFRMMinGrassDistance", "0", "Grass", "Off",
            "Animated grass is drawn blade by blade around you. Without it, open maps run noticeably lighter."));
        flags.Add(new("FIntFRMMaxGrassDistance", "0", "Grass distance", "0", "Together with the one above, this turns grass off."));
        if (max)
        {
            foreach (var n in new[] { "", "L12", "L23", "L34" })
                flags.Add(new("DFIntCSGLevelOfDetailSwitchingDistance" + n, "0", n == "" ? "Detail on far parts" : $"Detail step {n[1]}–{n[2]}", "Lowest",
                    n == "" ? "Unions and solid-modelled parts switch to their simplest shape straight away: far fewer triangles in busy builds." : "Part of the setting above."));
            flags.Add(new("DFIntDebugFRMQualityLevelOverride", "1", "Lighting and effects", "Lowest",
                "Roblox draws lighting, shadows and effects at its lowest level, whatever Graphics Quality says. The biggest gain, and the biggest change in looks."));
            flags.Add(new("FFlagDebugSkyGray", "True", "Sky", "Plain gray", "A flat sky instead of the experience's skybox. A small gain."));
        }
        return flags;
    }

    /// <summary>
    /// What writing a level does to one ClientAppSettings.json: the flags Noctera manages are set (or taken out),
    /// every other flag stays. <paramref name="content"/> is null when the file doesn't exist yet.
    /// </summary>
    public static (IReadOnlyList<GameSettingChange> Changes, string NewContent) Plan(string? content, RobloxBoostLevel level, GamingPower pc)
    {
        JsonObject json;
        try { json = string.IsNullOrWhiteSpace(content) ? [] : JsonNode.Parse(content) as JsonObject ?? []; }
        catch (JsonException) { throw new FormatException("Roblox's ClientAppSettings.json is not valid JSON."); }

        var wanted = Flags(level, pc);
        var changes = new List<GameSettingChange>();
        string? Current(string name) => json[name] is { } v ? v.ToString() : null;

        foreach (var f in wanted)
        {
            var before = Current(f.Name);
            json[f.Name] = f.Value;
            if (f.Why.StartsWith("Part of", StringComparison.Ordinal) || f.Why.StartsWith("Roblox's scale", StringComparison.Ordinal) || f.Why.StartsWith("Together", StringComparison.Ordinal))
                continue;   // shown once, with the setting it belongs to
            changes.Add(new(f.Setting, before is null ? "Roblox's choice" : Same(before, f.Value) ? f.Shown : before, f.Shown, f.Why));
        }
        foreach (var name in Managed.Where(n => wanted.All(f => f.Name != n)))
        {
            if (json[name] is null) continue;
            json.Remove(name);
            if (name is "DFIntTextureQualityOverride" or "FIntFRMMaxGrassDistance" || name.StartsWith("DFIntCSGLevelOfDetailSwitchingDistanceL", StringComparison.Ordinal)) continue;
            changes.Add(new(Label(name), "Set", "Roblox's choice", "Back to what Roblox chooses."));
        }
        var text = json.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        return (changes, text);
    }

    /// <summary>Whether a file already carries every flag of the level (after a Roblox update it won't).</summary>
    public static bool Carries(string? content, RobloxBoostLevel level, GamingPower pc)
    {
        if (level == RobloxBoostLevel.Optimal) return true;
        try
        {
            if (string.IsNullOrWhiteSpace(content) || JsonNode.Parse(content) is not JsonObject json) return false;
            return Flags(level, pc).All(f => json[f.Name] is { } v && Same(v.ToString(), f.Value));
        }
        catch (JsonException) { return false; }
    }

    private static bool Same(string a, string b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Label(string name) => name switch
    {
        "DFFlagTextureQualityOverrideEnabled" => "Texture quality",
        "FIntDebugForceMSAASamples" => "Anti-aliasing",
        "FIntFRMMinGrassDistance" => "Grass",
        "DFIntCSGLevelOfDetailSwitchingDistance" => "Detail on far parts",
        "DFIntDebugFRMQualityLevelOverride" => "Lighting and effects",
        "FFlagDebugSkyGray" => "Sky",
        _ => name,
    };

    /// <summary>
    /// The ClientAppSettings.json files the Roblox player reads: its own, in the newest version folder that holds
    /// the player, and those of launchers that copy their own list in at every start (Bloxstrap, Fishstrap, Voidstrap).
    /// </summary>
    public static IReadOnlyList<string> Targets(GamePlaces places, string? programFilesX86 = null)
    {
        var files = new List<string>();
        var versionRoots = new List<string> { Path.Combine(places.LocalAppData, "Roblox", "Versions") };
        if (programFilesX86 is not null) versionRoots.Add(Path.Combine(programFilesX86, "Roblox", "Versions"));
        foreach (var root in versionRoots.Where(Directory.Exists))
        {
            var newest = Directory.GetDirectories(root)
                .Where(d => File.Exists(Path.Combine(d, "RobloxPlayerBeta.exe")))
                .OrderByDescending(Directory.GetLastWriteTimeUtc)
                .FirstOrDefault();
            if (newest is not null) { files.Add(Path.Combine(newest, "ClientSettings", "ClientAppSettings.json")); break; }
        }
        foreach (var launcher in Launchers)
        {
            var mods = Path.Combine(places.LocalAppData, launcher, "Modifications");
            if (Directory.Exists(mods)) files.Add(Path.Combine(mods, "ClientSettings", "ClientAppSettings.json"));
        }
        return files;
    }

    /// <summary>Launchers that keep their own Fast Flag list and copy it over Roblox's at each start.</summary>
    public static readonly string[] Launchers = ["Bloxstrap", "Fishstrap", "Voidstrap"];

    public static string? LauncherOf(string file) =>
        Launchers.FirstOrDefault(l => file.Contains(Path.DirectorySeparatorChar + l + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase));
}
