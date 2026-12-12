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
