using System.Xml.Linq;

namespace Noctera.Core.Games;

/// <summary>
/// Roblox keeps the settings from its own menu in %LocalAppData%\Roblox\GlobalBasicSettings_NN.xml.
/// It has two that matter for looks and speed: Graphics Quality (1–10, or Automatic) and Maximum Frame Rate.
/// Each experience chooses its own lighting, so those two are all a player can set.
/// </summary>
public sealed class RobloxProfile(Func<RobloxBoostLevel>? level = null) : IGameProfile
{
    /// <summary>The level last applied: automatic matching keeps to it.</summary>
    public RobloxBoostLevel Level => level?.Invoke() ?? RobloxBoostLevel.Optimal;

    public string Id => "roblox";
    public string Name => "Roblox";
    public IReadOnlyList<string> ExeNames { get; } = ["RobloxPlayerBeta.exe"];
    public string Note => "Graphics Quality and Maximum Frame Rate are Roblox's own settings, the same as its menu. Balanced and Max FPS add Fast Flags from Roblox's allowlist (in ClientAppSettings.json, which Roblox reads at every start); Roblox can change that list at any time, and a flag it drops is simply ignored. Roblox must be closed.";

    public string? FindFile(GamePlaces places)
    {
        var folder = Path.Combine(places.LocalAppData, "Roblox");
        if (!Directory.Exists(folder)) return null;
        // The number grows with Roblox versions (13 today): the newest file is the one Roblox reads.
        return Directory.GetFiles(folder, "GlobalBasicSettings_*.xml")
            .OrderByDescending(f => int.TryParse(Path.GetFileNameWithoutExtension(f).Split('_').Last(), out var n) ? n : 0)
            .FirstOrDefault();
    }

    /// <summary>Graphics Quality for a PC: Roblox leans on the processor, so a weak one costs a level or two.</summary>
    public static int QualityFor(GamingPower pc, RobloxBoostLevel boost = RobloxBoostLevel.Optimal)
    {
        var level = pc.Tier switch { >= 3 => 10, 2 => 8, 1 => 6, _ => 4 };
        if (pc.WeakCpu) level -= 2;
        if (pc.RamGb is > 0 and < 8) level--;
        level = boost switch { RobloxBoostLevel.Balanced => level - 2, RobloxBoostLevel.MaxFps => 1, _ => level };
        return Math.Clamp(level, 1, 10);
    }

    public GamePlan Plan(string file, string content, GamingPower pc) => PlanFor(file, content, pc, Level);

    public GamePlan PlanFor(string file, string content, GamingPower pc, RobloxBoostLevel boost)
    {
        var doc = XDocument.Parse(content, LoadOptions.PreserveWhitespace);
        var props = doc.Descendants("Properties").FirstOrDefault()
                    ?? throw new FormatException("This does not look like Roblox's settings file.");
        XElement? Find(string name) => props.Elements().FirstOrDefault(e => (string?)e.Attribute("name") == name);
        XElement Ensure(string kind, string name)
        {
            if (Find(name) is { } e) return e;
            var added = new XElement(kind, new XAttribute("name", name), "0");
            props.Add(added);
            return added;
        }

        var changes = new List<GameSettingChange>();

        // Graphics Quality: 0 is Automatic; 1–10 are the menu's levels.
        var quality = QualityFor(pc, boost);
        var saved = Ensure("token", "SavedQualityLevel");
        var before = saved.Value.Trim();
        changes.Add(new("Graphics Quality", before == "0" ? "Automatic" : before, quality.ToString(),
            boost == RobloxBoostLevel.MaxFps
                ? "The lowest level: the shortest view distance and no shadows, for the most frames."
                : boost == RobloxBoostLevel.Balanced
                ? $"Two levels under the best this PC holds ({QualityFor(pc)}): lighter scenes, for when that still stutters."
                : quality == 10
                ? $"Your {pc.GpuName} has room to spare in Roblox: the highest level, with full view distance and shadows."
                : $"The level a {pc.TierName.ToLowerInvariant()} PC holds smoothly. Automatic lowers it whenever frames dip, which blurs busy scenes."));
        saved.Value = quality.ToString();

        // Maximum Frame Rate: frames above the screen's refresh rate are never seen; capping there keeps play smooth and the PC cooler.
        var cap = Math.Clamp(pc.TargetFps, 60, 240);
        var framerate = Ensure("int", "FramerateCap");
        var capBefore = framerate.Value.Trim();
        changes.Add(new("Maximum Frame Rate", capBefore is "" or "-1" or "0" ? "Default (60)" : capBefore, cap.ToString(),
            pc.RefreshHz > 60
                ? $"Matches your {pc.RefreshHz} Hz screen. Roblox stops at 60 unless told otherwise; more than {pc.RefreshHz} would never be shown."
                : "Your screen shows 60 frames a second, so 60 it is."));
        framerate.Value = cap.ToString();

        var text = (doc.Declaration is { } d ? d + Environment.NewLine : "") + doc.Root!.ToString(SaveOptions.DisableFormatting);
        return new GamePlan(Id, file, changes, text);
    }
}
