using System.Text.Json;

namespace Noctera.Core.Proof;

/// <summary>Keeps every reading in one small file, oldest first.</summary>
public sealed class ProofStore(string file)
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "proof.json");

    public string File { get; } = file;

    public async Task<IReadOnlyList<ProofReading>> ListAsync(CancellationToken ct = default)
    {
        if (!System.IO.File.Exists(File)) return [];
        try
        {
            await using var s = System.IO.File.OpenRead(File);
            var list = await JsonSerializer.DeserializeAsync<List<ProofReading>>(s, Json, ct) ?? [];
            return list.OrderBy(r => r.TakenAt).ToList();
        }
        catch (JsonException)
        {
            return []; // A damaged file never stops the app; the next reading starts a fresh history.
        }
    }

    public async Task AddAsync(ProofReading reading, CancellationToken ct = default)
    {
        var list = (await ListAsync(ct)).ToList();
        list.Add(reading);
        Directory.CreateDirectory(Path.GetDirectoryName(File)!);
        var tmp = File + ".tmp";
        await using (var s = System.IO.File.Create(tmp))
            await JsonSerializer.SerializeAsync(s, list, Json, ct);
        System.IO.File.Move(tmp, File, overwrite: true);
    }
}
