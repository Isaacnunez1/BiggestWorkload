using System.Text.Json;

namespace Noctera.Core.Restore;

/// <summary>Keeps restore points as one JSON file per change, so a crash can never lose more than one.</summary>
public sealed class RestorePointStore(string folder)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "RestorePoints");

    public async Task SaveAsync(RestorePoint point, CancellationToken ct = default)
    {
        Directory.CreateDirectory(folder);
        var path = PathFor(point.Id);
        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
            await JsonSerializer.SerializeAsync(stream, point, Json, ct);
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Newest first.</summary>
    public async Task<IReadOnlyList<RestorePoint>> ListAsync(CancellationToken ct = default)
    {
        if (!Directory.Exists(folder)) return [];
        var points = new List<RestorePoint>();
        foreach (var file in Directory.EnumerateFiles(folder, "*.json"))
        {
            try
            {
                await using var stream = File.OpenRead(file);
                if (await JsonSerializer.DeserializeAsync<RestorePoint>(stream, Json, ct) is { } p)
                    points.Add(p);
            }
            catch (JsonException)
            {
                // A damaged file is skipped rather than hiding every other restore point.
            }
        }
        return points.OrderByDescending(p => p.CreatedAt).ToList();
    }

    public Task MarkUndoneAsync(RestorePoint point, CancellationToken ct = default) =>
        SaveAsync(point with { UndoneAt = DateTimeOffset.Now }, ct);

    private string PathFor(string id) =>
        Path.Combine(folder, string.Concat(id.Where(char.IsLetterOrDigit)) + ".json");
}
