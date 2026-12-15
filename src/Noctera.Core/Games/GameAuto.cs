using System.Text.Json;

namespace Noctera.Core.Games;

/// <summary>
/// Matching games automatically: each game once for this PC, after it closes.
/// A game is matched again only when the PC changes (a new graphics card or screen), never to undo the person's own choices.
/// </summary>
public sealed record GameAutoState
{
    public bool Enabled { get; init; } = true;
    /// <summary>Game id → the PC it was last matched for (<see cref="GamingPower.Signature"/>).</summary>
    public Dictionary<string, string> Matched { get; init; } = [];
    /// <summary>Game id → the settings (as a fingerprint) Afina already said no longer match, so each change is said once.</summary>
    public Dictionary<string, string> DriftNoted { get; init; } = [];

    /// <summary>
    /// Settings that moved away from what this PC wants in at least this many places count as reset: a game update or a
    /// reset to defaults moves many at once, while a person usually changes one or two on purpose.
    /// </summary>
    public const int DriftAt = 3;

    /// <summary>A game matched for this PC whose settings now differ in <see cref="DriftAt"/> places or more.</summary>
    public bool HasDrifted(string gameId, GamingPower pc, GamePlan plan) =>
        Matched.GetValueOrDefault(gameId) == pc.Signature && plan.Settings.Count(s => s.Changes) >= DriftAt;

    public GameAutoState WithDriftNoted(string gameId, string fingerprint) =>
        this with { DriftNoted = new Dictionary<string, string>(DriftNoted) { [gameId] = fingerprint } };

    public bool ShouldMatch(string gameId, GamingPower pc, GamePlan plan) =>
        Enabled && plan.HasChanges && Matched.GetValueOrDefault(gameId) != pc.Signature;

    public GameAutoState With(string gameId, GamingPower pc) =>
        this with { Matched = new Dictionary<string, string>(Matched) { [gameId] = pc.Signature } };
}

public sealed class GameAutoStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "game-settings.json");

    public GameAutoState Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<GameAutoState>(File.ReadAllText(file), Json) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException) { return new(); }
    }

    public void Save(GameAutoState s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, Json));
        File.Move(tmp, file, overwrite: true);
    }
}
