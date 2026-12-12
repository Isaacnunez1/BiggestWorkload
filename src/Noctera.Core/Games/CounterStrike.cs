namespace Noctera.Core.Games;

/// <summary>
/// Counter-Strike 2 keeps its video settings in Steam\userdata\&lt;account&gt;\730\local\cfg\cs2_video.txt.
/// The values come from Valve's own four presets (Low, Medium, High, Very High), picked for this PC.
/// </summary>
public sealed class CounterStrikeProfile : IGameProfile
{
    public string Id => "cs2";
    public string Name => "Counter-Strike 2";
    public IReadOnlyList<string> ExeNames { get; } = ["cs2.exe"];
    public string Note => "Uses Valve's own quality presets for this PC. Resolution, display mode and Boost Player Contrast are left as they are. Counter-Strike 2 must be closed.";

    public string? FindFile(GamePlaces places)
    {
        if (places.Steam is null) return null;
        var users = Path.Combine(places.Steam, "userdata");
        if (!Directory.Exists(users)) return null;
        // One per Steam account that has played: the one played last is the one in use.
        return Directory.GetDirectories(users)
            .Select(u => Path.Combine(u, "730", "local", "cfg", "cs2_video.txt"))
            .Where(File.Exists)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault();
    }

    public static readonly string[] PresetNames = ["Low", "Medium", "High", "Very High"];

    /// <summary>Valve's presets, from the game's own video_defaults files.</summary>
    private static readonly (string Key, string Label, string[] Values, Func<string, string> Show)[] Settings =
    [
        ("setting.videocfg_shadow_quality", "Shadow Quality", ["0", "1", "2", "3"], Level),
        ("setting.videocfg_dynamic_shadows", "Dynamic Shadows", ["0", "1", "1", "1"], v => v == "1" ? "All" : "Sun only"),
        ("setting.videocfg_texture_detail", "Model / Texture Detail", ["0", "1", "2", "2"], v => v switch { "0" => "Low", "1" => "Medium", "2" => "High", _ => v }),
        ("setting.r_texturefilteringquality", "Texture Filtering", ["0", "1", "3", "5"], v => v switch { "0" => "Bilinear", "1" => "Trilinear", "2" => "2x anisotropic", "3" => "4x anisotropic", "4" => "8x anisotropic", "5" => "16x anisotropic", _ => v }),
        ("setting.shaderquality", "Shader Detail", ["0", "0", "1", "1"], v => v == "1" ? "High" : "Low"),
        ("setting.videocfg_particle_detail", "Particle Detail", ["0", "1", "2", "3"], Level),
        ("setting.videocfg_ao_detail", "Ambient Occlusion", ["0", "0", "2", "3"], v => v switch { "0" => "Disabled", "1" => "Low", "2" => "Medium", "3" => "High", _ => v }),
        ("setting.videocfg_parallax_detail", "Parallax Occlusion", ["0", "0", "1", "1"], v => v == "1" ? "High" : "Low"),
        ("setting.videocfg_hdr_detail", "High Dynamic Range", ["3", "3", "-1", "-1"], v => v == "-1" ? "Quality" : "Performance"),
        ("setting.videocfg_fsr_detail", "FidelityFX Super Resolution", ["3", "2", "0", "0"], v => v == "0" ? "Disabled" : $"On (level {v})"),
        ("setting.msaa_samples", "Multisampling Anti-Aliasing", ["0", "2", "4", "8"], v => v == "0" ? "None" : $"{v}x MSAA"),
    ];

    private static string Level(string v) => int.TryParse(v, out var n) && n is >= 0 and <= 3 ? PresetNames[n] : v;

    /// <summary>Which of Valve's presets suits a PC: CS2 runs fast, but leans on the processor.</summary>
    public static int PresetFor(GamingPower pc)
    {
        var preset = pc.Tier switch { >= 4 => 3, 3 => 2, 2 => 1, _ => 0 };
        if (pc.WeakCpu) preset--;
        return Math.Clamp(preset, 0, 3);
    }

    public GamePlan Plan(string file, string content, GamingPower pc)
    {
        var s = TextSettings.Valve(content);
        if (s.Get("setting.videocfg_shadow_quality") is null) throw new FormatException("This does not look like Counter-Strike 2's video settings.");
        var preset = PresetFor(pc);
        var why = preset == 3
            ? $"Valve's Very High preset. Your {pc.GpuName} still runs well past your {pc.RefreshHz} Hz screen with it."
            : $"Valve's {PresetNames[preset]} preset, which keeps a {pc.TierName.ToLowerInvariant()} PC well above your screen's {pc.RefreshHz} Hz in fights.";
        var changes = new List<GameSettingChange>();
        foreach (var (key, label, values, show) in Settings)
        {
            if (s.Get(key) is not { } before) continue;
            changes.Add(new(label, show(before), show(values[preset]), why));
            s.Set(key, values[preset]);
        }
        return new GamePlan(Id, file, changes, s.Content);
    }
}
