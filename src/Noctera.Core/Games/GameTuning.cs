using System.Text.RegularExpressions;
using Noctera.Core.Hardware;

namespace Noctera.Core.Games;

/// <summary>
/// What this PC can carry in games, in one number: 0 (integrated graphics) to 5 (the fastest cards),
/// adjusted for the screen it has to fill. Profiles turn it into each game's own settings.
/// </summary>
public sealed record GamingPower(int Tier, string GpuName, bool HasDlss, int Width, int Height, int RefreshHz, int Threads, double RamGb, string Why)
{
    public static readonly string[] TierNames = ["Basic", "Entry", "Mid-range", "High", "Very high", "Top tier"];
    public string TierName => TierNames[Tier];
    /// <summary>Frames a second worth aiming for: the screen cannot show more than its refresh rate.</summary>
    public int TargetFps => Math.Max(60, RefreshHz);
    /// <summary>The processor is the limit in games that lean on it (Roblox, Minecraft) below 8 threads.</summary>
    public bool WeakCpu => Threads is > 0 and < 8;
    /// <summary>What the plans depend on: when it changes (new card, new screen), games are worth matching again.</summary>
    public string Signature => $"{Tier}|{TargetFps}|{(WeakCpu ? 1 : 0)}|{(RamGb is > 0 and < 8 ? 1 : 0)}";

    public static GamingPower Of(HardwareProfile p)
    {
        var gpu = p.Gpus.Where(g => g.IsDiscrete).OrderByDescending(g => GpuTier(g.Name, g.IsDiscrete)).FirstOrDefault() ?? p.PrimaryGpu;
        var display = p.Displays.FirstOrDefault(d => d.IsPrimary) ?? p.Displays.FirstOrDefault();
        var width = display?.Width ?? 1920;
        var height = display?.Height ?? 1080;
        var hz = display is null ? 60 : Math.Max(display.CurrentHz, display.MaxHz);
        var cardTier = gpu is null ? 0 : GpuTier(gpu.Name, gpu.IsDiscrete);

        // More pixels cost more: 4K takes a step off, 1080p and below gives a little back.
        var pixels = (long)width * height;
        var tier = cardTier;
        var screen = "";
        if (pixels >= 3840L * 2160 * 9 / 10) { tier--; screen = $", one step down for {width}×{height}"; }
        else if (pixels <= 1920L * 1080 && cardTier is > 0 and < 5) { tier++; screen = $", one step up as {width}×{height} is light"; }
        if (p.Memory.TotalGb is > 0 and < 12) { tier--; screen += $", one step down for {p.Memory.TotalGb:0} GB of memory"; }
        tier = Math.Clamp(tier, 0, 5);

        var dlss = gpu?.Vendor == GpuVendor.Nvidia && Regex.IsMatch(gpu.Name, @"RTX", RegexOptions.IgnoreCase);
        var name = gpu?.Name ?? "no graphics card found";
        return new GamingPower(tier, name, dlss, width, height, hz, p.Cpu.Threads, p.Memory.TotalGb,
            $"{name} rates {TierNames[cardTier].ToLowerInvariant()}{screen}.");
    }

    /// <summary>Rough standing of a graphics card among today's games, from its name.</summary>
    public static int GpuTier(string name, bool discrete)
    {
        var n = name.ToUpperInvariant();
        int? Model(string pattern) => Regex.Match(n, pattern) is { Success: true } m ? int.Parse(m.Groups[1].Value) : null;

        if (Model(@"RTX\s*(\d{4})") is { } rtx)
        {
            var gen = rtx / 1000;       // 2, 3, 4, 5 (for 20, 30, 40, 50 series)
            var cls = rtx % 100;        // 50, 60, 70, 80, 90
            var tier = cls switch { >= 90 => 5, >= 80 => 5, >= 70 => 4, >= 60 => 3, _ => 2 };
            if (gen == 2) tier = cls >= 80 ? 4 : cls >= 70 ? 3 : 2;
            if (gen == 3 && cls == 70) tier = 4;
            if (n.Contains("LAPTOP") || n.Contains("MOBILE")) tier--;
            return Math.Clamp(tier, 1, 5);
        }
        if (Model(@"GTX\s*(\d{3,4})") is { } gtx)
            return gtx >= 1060 ? 2 : 1;
        if (Model(@"RX\s*(\d{4})") is { } rx)
        {
            var gen = rx / 1000; var cls = rx % 1000 / 100;
            if (gen == 9) return rx % 100 >= 70 ? 4 : rx % 100 >= 60 ? 3 : 2;   // RX 9070, 9060
            if (gen == 7) return cls >= 9 ? 5 : cls >= 7 ? 4 : cls >= 6 ? 3 : 2;
            if (gen == 6) return cls >= 8 ? 4 : cls >= 7 ? 3 : cls >= 6 ? 3 : 1;
            if (gen == 5) return cls >= 7 ? 2 : 1;
            return 1;                                                           // RX 470/480/570/580 read as 3 digits below
        }
        if (Model(@"RX\s*(\d{3})\b") is not null) return 1;
        if (n.Contains("ARC") && Model(@"\b[AB](\d{3})\b") is { } arc) return arc >= 700 ? 3 : arc >= 500 ? 3 : 1;
        if (n.Contains("780M") || n.Contains("890M") || n.Contains("880M")) return 1;
        return discrete ? 1 : 0;
    }
}

/// <summary>One setting in a game's own settings: what it is now, what it becomes, and why.</summary>
public sealed record GameSettingChange(string Setting, string Before, string After, string Why)
{
    public bool Changes => Before != After;
}

/// <summary>What applying would do to one game's settings file.</summary>
public sealed record GamePlan(string GameId, string File, IReadOnlyList<GameSettingChange> Settings, string NewContent)
{
    public bool HasChanges => Settings.Any(s => s.Changes);
}

/// <summary>Knows one game's settings file and what each setting costs.</summary>
public interface IGameProfile
{
    string Id { get; }
    string Name { get; }
    /// <summary>Program names of the running game: settings are only changed while it is closed.</summary>
    IReadOnlyList<string> ExeNames { get; }
    string Note { get; }
    /// <summary>The settings file, if the game is installed and has been started once.</summary>
    string? FindFile(GamePlaces places);
    GamePlan Plan(string file, string content, GamingPower pc);
}

/// <summary>Where games keep their settings. Steam is the Steam folder, when Steam is installed.</summary>
public sealed record GamePlaces(string LocalAppData, string RoamingAppData, string Documents, string? Steam = null);
