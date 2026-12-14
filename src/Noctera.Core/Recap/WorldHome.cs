using Noctera.Core.Sensors;

namespace Noctera.Core.Recap;

/// <summary>Which world a fix belongs on: the Arena (games), the Studio (creative work), or both.</summary>
public enum FixWorld { Both, Gaming, Creative }

/// <summary>What the Lobby and the Atelier lead with: the fixes for that world, the last game, the frame rate gained.</summary>
public static class WorldHome
{
    private static readonly HashSet<string> Gaming = new(StringComparer.OrdinalIgnoreCase)
    {
        "display-below-max-refresh", "display-below-75-refresh", "game-mode-off", "gpu-scheduling-off",
    };
    private static readonly HashSet<string> Creative = new(StringComparer.OrdinalIgnoreCase)
    {
        "gpu-studio-driver", "low-memory-for-3d", "drive-nearly-full",
    };

    /// <summary>Memory speed, drives, the graphics driver's age and drive health matter in both worlds.</summary>
    public static FixWorld WorldOf(string ruleId) =>
        Gaming.Contains(ruleId) ? FixWorld.Gaming : Creative.Contains(ruleId) ? FixWorld.Creative : FixWorld.Both;

    public static bool Belongs(string ruleId, bool gaming) =>
        WorldOf(ruleId) is var w && (w == FixWorld.Both || w == (gaming ? FixWorld.Gaming : FixWorld.Creative));

    /// <summary>The most recent game played.</summary>
    public static GameSession? LastGame(IEnumerable<GameSession> sessions) =>
        sessions.Where(s => s.Game.Length > 0).OrderByDescending(s => s.Ended).FirstOrDefault();

    /// <summary>
    /// The biggest rise in measured frame rate: a game's first measured session against its latest.
    /// Only rises of 1 FPS or more count. Null when nothing has been measured twice.
    /// </summary>
    public static (string Game, double From, double To)? FpsGain(IEnumerable<GameSession> sessions) =>
        sessions.Where(s => s.Frames is { AvgFps: > 0 })
            .GroupBy(s => s.Game, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderBy(s => s.Started).ToList())
            .Where(l => l.Count >= 2)
            .Select(l => (Game: l[0].Game, From: l[0].Frames!.AvgFps, To: l[^1].Frames!.AvgFps))
            .Where(x => x.To - x.From >= 1)
            .OrderByDescending(x => x.To - x.From)
            .Select(x => ((string, double, double)?)x)
            .FirstOrDefault();
}
