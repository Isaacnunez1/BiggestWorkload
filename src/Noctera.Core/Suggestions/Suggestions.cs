using System.Text.Json;

namespace Noctera.Core.Suggestions;

public enum SuggestionKind { Idea, Problem, Other }

/// <summary>What a person wrote on the Suggestions page. Nothing else about the PC goes with it.</summary>
public sealed record Suggestion(SuggestionKind Kind, string Text, string? Contact, string Version, DateTimeOffset At)
{
    public string KindText => Kind switch
    {
        SuggestionKind.Idea => "Idea",
        SuggestionKind.Problem => "Something isn't working",
        _ => "Something else",
    };
}

/// <summary>Where suggestions go: somewhere only the maker of Noctera can read them.</summary>
public interface ISuggestionSender
{
    bool IsReady { get; }
    Task<bool> SendAsync(Suggestion suggestion, CancellationToken ct = default);
}

/// <summary>
/// Suggestions waiting to be sent: kept on disk, so one written offline (or before the destination is set up)
/// goes out the next time Noctera can send it, instead of being lost.
/// </summary>
public sealed class SuggestionOutbox(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };
    private readonly object _gate = new();

    public IReadOnlyList<Suggestion> Pending()
    {
        lock (_gate)
        {
            try { return File.Exists(file) ? JsonSerializer.Deserialize<List<Suggestion>>(File.ReadAllText(file), Json) ?? [] : []; }
            catch (Exception e) when (e is JsonException or IOException) { return []; }
        }
    }

    public void Add(Suggestion s) => Write([.. Pending(), s]);

    public void Remove(Suggestion s) => Write(Pending().Where(p => p != s).ToList());

    private void Write(List<Suggestion> list)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            if (list.Count == 0) { File.Delete(file); return; }
            var tmp = file + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(list, Json));
            File.Move(tmp, file, overwrite: true);
        }
    }

    /// <summary>Sends what it can, oldest first; stops at the first failure (probably offline) and keeps the rest.</summary>
    public async Task<int> FlushAsync(ISuggestionSender sender, CancellationToken ct = default)
    {
        if (!sender.IsReady) return 0;
        var sent = 0;
        foreach (var s in Pending())
        {
            if (!await sender.SendAsync(s, ct)) break;
            Remove(s);
            sent++;
        }
        return sent;
    }
}
