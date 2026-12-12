using System.Globalization;

namespace Noctera.Core.Games;

/// <summary>
/// Minecraft: Java Edition keeps its menu settings in %AppData%\.minecraft\options.txt.
/// Render distance is what costs most, and Java Minecraft leans on the processor for it, so a weak one shortens it.
/// </summary>
public sealed class MinecraftProfile : IGameProfile
{
    public string Id => "minecraft";
    public string Name => "Minecraft";
    public IReadOnlyList<string> ExeNames { get; } = ["javaw.exe"];
    public string Note => "Java Edition, from any launcher that uses the usual .minecraft folder (the official one, Lunar Client and others). Changes Render and Simulation Distance, Graphics, Smooth Lighting and Max Framerate in Minecraft's own options, the same as its menu. Minecraft must be closed.";

    public string? FindFile(GamePlaces places)
    {
        var file = Path.Combine(places.RoamingAppData, ".minecraft", "options.txt");
        return File.Exists(file) ? file : null;
    }

    /// <summary>Render and simulation distance in chunks for a PC.</summary>
    public static (int Render, int Simulation) DistanceFor(GamingPower pc)
    {
        var (render, sim) = pc.Tier switch { 5 => (16, 12), 4 => (14, 10), 3 => (12, 10), 2 => (10, 8), 1 => (8, 6), _ => (6, 5) };
        if (pc.WeakCpu) { render -= 2; sim -= 2; }
        if (pc.RamGb is > 0 and < 8) render -= 2;
        return (Math.Max(render, 4), Math.Max(sim, 5));
    }

    private static readonly string[] Modes = ["Fast", "Fancy", "Fabulous!"];

    public GamePlan Plan(string file, string content, GamingPower pc)
    {
        var s = TextSettings.Colon(content);
        if (s.Get("renderDistance") is null) throw new FormatException("This does not look like Minecraft's options file.");
        var changes = new List<GameSettingChange>();
        void Change(string key, string label, string value, Func<string, string> show, string why)
        {
            if (s.Get(key) is not { } before) return;
            changes.Add(new(label, show(before), show(value), why));
            s.Set(key, value);
        }

        var (render, sim) = DistanceFor(pc);
        Change("renderDistance", "Render Distance", render.ToString(), v => $"{v} chunks",
            pc.WeakCpu
                ? "How far you see. Java Minecraft builds the world on the processor, and yours has few threads, so a little shorter keeps it smooth."
                : $"How far you see. A {pc.TierName.ToLowerInvariant()} PC draws this far without stutter as you fly or sprint into new land.");
        Change("simulationDistance", "Simulation Distance", sim.ToString(), v => $"{v} chunks",
            "How far crops grow and mobs move. It costs the processor every tick, and more than this is rarely noticed.");

        var mode = pc.Tier >= 4 ? 2 : pc.Tier >= 1 ? 1 : 0;
        if (s.Get("graphicsMode") is { } gm)
        {
            var numeric = int.TryParse(gm, out _);
            string Show(string v) => int.TryParse(v, out var n) && n is >= 0 and <= 2 ? Modes[n]
                : v.Trim('"') switch { "fast" => "Fast", "fancy" => "Fancy", "fabulous" => "Fabulous!", var o => o };
            Change("graphicsMode", "Graphics", numeric ? mode.ToString() : new[] { "\"fast\"", "\"fancy\"", "\"fabulous\"" }[mode], Show,
                mode == 2 ? "Fabulous! draws water, glass and clouds correctly behind each other. Your graphics card has room for it."
                : mode == 1 ? "Fancy leaves and clouds; Fabulous! would cost more than it shows on this PC." : "Fast keeps frames up on this graphics chip.");
        }

        // Versions before 1.16 (such as 1.8.9 on Lunar Client) have Fancy or Fast only.
        if (s.Get("fancyGraphics") is not null)
            Change("fancyGraphics", "Graphics", mode >= 1 ? "true" : "false", v => v == "true" ? "Fancy" : "Fast",
                mode >= 1 ? "Fancy leaves, clouds and shadows. Your graphics card has room for it." : "Fast keeps frames up on this graphics chip.");

        if (s.Get("ao") is { } ao)
        {
            var on = pc.Tier >= 1;
            var value = bool.TryParse(ao, out _) ? (on ? "true" : "false") : (on ? "2" : "0");
            Change("ao", "Smooth Lighting", value, v => v is "true" or "2" or "1" ? "On" : "Off",
                on ? "Soft shading in corners and under blocks. Almost free on a graphics card." : "Off to save frames on built-in graphics.");
        }

        // The slider goes in steps of 10; 260 means Unlimited. Round up so the screen is never short of frames.
        var fps = Math.Clamp((pc.TargetFps + 9) / 10 * 10, 30, 250);
        Change("maxFps", "Max Framerate", fps.ToString(CultureInfo.InvariantCulture), v => v == "260" ? "Unlimited" : $"{v} fps",
            $"Just above your {pc.RefreshHz} Hz screen: frames past that are never shown, and the processor is free for chunks instead.");

        return new GamePlan(Id, file, changes, s.Content);
    }
}
