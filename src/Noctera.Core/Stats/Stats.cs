using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Noctera.Core.Recap;

namespace Noctera.Core.Stats;

/// <summary>What other PCs with the same graphics card get in the same game: the middle value of each. Null figures
/// until enough PCs have sent one.</summary>
public sealed record SimilarPcs(int Pcs, double? Avg, double? Low)
{
    public bool HasFigures => Avg is > 0;
}

/// <summary>One session's frame rates, as sent (opt-in) to compare with similar PCs. No name, no PC name: a random id.</summary>
public sealed record FpsShare(string Install, string Game, string Gpu, string Resolution, double Avg, double Low);

/// <summary>A week of use, as sent (opt-in): how many days Noctera was opened, and how often each page was.</summary>
public sealed record UsageWeek(string Install, int Days, IReadOnlyDictionary<string, int> Pages, string Version);

public interface INocteraStats
{
    bool IsReady { get; }
    Task<SimilarPcs?> ShareFpsAsync(FpsShare share, CancellationToken ct = default);
    Task<bool> SendUsageAsync(UsageWeek week, CancellationToken ct = default);
}

public static class SimilarCompare
{
    /// <summary>Within this share of the others, it's "about the same".</summary>
    public const double Same = 0.05;

    public static SimilarPcs? Parse(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var r = doc.RootElement;
            if (!r.TryGetProperty("pcs", out var pcs) || pcs.ValueKind != JsonValueKind.Number) return null;
            static double? Num(JsonElement r, string k) => r.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;
            return new SimilarPcs(pcs.GetInt32(), Num(r, "avg"), Num(r, "low"));
        }
        catch (JsonException) { return null; }
    }

    /// <summary>"YOU +12%" next to what similar PCs average: a figure for the after-game card.</summary>
    public static CardStat? Stat(double mine, SimilarPcs? similar)
    {
        if (similar is not { Avg: { } avg and > 0 } || mine <= 0) return null;
        var change = (mine - avg) / avg;
        var value = Math.Round(avg).ToString(CultureInfo.InvariantCulture);
        if (Math.Abs(change) < Same) return new CardStat(value, "SIMILAR PCS", "about the same as you");
        var pct = Math.Abs(Math.Round(change * 100)).ToString(CultureInfo.InvariantCulture) + "%";
        return change > 0 ? new CardStat(value, "SIMILAR PCS", $"you're {pct} faster", true) : new CardStat(value, "SIMILAR PCS", $"you're {pct} slower", false);
    }

    /// <summary>One line for the game's report: what similar PCs get, and what to try when this PC is behind.</summary>
    public static string Line(double mine, SimilarPcs similar)
    {
        if (similar is not { Avg: { } avg and > 0 })
            return similar.Pcs == 0 ? "No other PCs with this graphics card have shared this game yet." : "A few more PCs with this graphics card are needed to compare.";
        var pcs = similar.Pcs == 1 ? "1 PC" : $"{similar.Pcs} PCs";
        var change = (mine - avg) / avg;
        var a = Math.Round(avg).ToString(CultureInfo.InvariantCulture);
        return Math.Abs(change) < Same ? $"{pcs} with the same graphics card average {a} FPS, about the same as yours."
            : change > 0 ? $"{pcs} with the same graphics card average {a} FPS. Yours is faster."
            : $"{pcs} with the same graphics card average {a} FPS. Yours is slower: the checkup and Game settings may close the gap.";
    }
}

/// <summary>Page opens and days opened, kept on this PC until the weekly send (only when Share usage counts is on).</summary>
public sealed partial record UsageLog
{
    public List<string> Days { get; init; } = [];
    public Dictionary<string, int> Pages { get; init; } = [];
    public DateTime? SentOn { get; init; }

    /// <summary>Only plain page names ("games", "arena-tune") are counted, so nothing personal can slip into a name.</summary>
    public static bool IsPage(string key) => PageName().IsMatch(key);

    public UsageLog Opened(DateTime now) =>
        Days.Contains(Day(now)) ? this : this with { Days = [.. Days.Where(d => string.CompareOrdinal(d, Day(now.AddDays(-14))) > 0), Day(now)] };

    public UsageLog Visited(string page) =>
        !IsPage(page) ? this : this with { Pages = new(Pages) { [page] = Pages.GetValueOrDefault(page) + 1 } };

    /// <summary>A week has passed since the last send (or since the first day kept).</summary>
    public bool IsDue(DateTime now) => (SentOn ?? (Days.Count > 0 ? DateTime.ParseExact(Days.Min()!, "yyyy-MM-dd", CultureInfo.InvariantCulture) : now)) <= now.AddDays(-7);

    public UsageWeek Week(string install, string version, DateTime now) =>
        new(install, Math.Min(Days.Count(d => string.CompareOrdinal(d, Day(now.AddDays(-7))) > 0), 7), Pages, version);

    public UsageLog Sent(DateTime now) => new() { Days = Days, SentOn = now };

    [GeneratedRegex("^[a-z0-9-]{1,32}$")]
    private static partial Regex PageName();

    private static string Day(DateTime d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}

public sealed class UsageStore(string file)
{
    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera", "usage.json");

    public UsageLog Load()
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<UsageLog>(File.ReadAllText(file)) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return new(); }
    }

    public void Save(UsageLog log)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(log));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
