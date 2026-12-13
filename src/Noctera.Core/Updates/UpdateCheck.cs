using System.Text.Json;

namespace Noctera.Core.Updates;

/// <summary>A newer Noctera on GitHub Releases, with the installer to fetch.</summary>
public sealed record AvailableUpdate(Version Version, string InstallerUrl, string InstallerName, long Size, string? Sha256, string PageUrl, string Notes);

/// <summary>Reads GitHub's "latest release" answer and decides whether it is newer than this copy.</summary>
public static class UpdateCheck
{
    public const string Owner = "Isaacnunez1";
    public const string Repo = "Noctera";
    /// <summary>Names this repository has had: release files under any of them are its own.</summary>
    private static readonly string[] Names = [Repo, "BiggestWorkload"];
    public static string LatestReleaseApi => $"https://api.github.com/repos/{Owner}/{Repo}/releases/latest";

    /// <summary>"v0.1.12" or "0.1.12" → 0.1.12; anything else → null.</summary>
    public static Version? ParseTag(string? tag)
    {
        if (string.IsNullOrWhiteSpace(tag)) return null;
        var t = tag.Trim().TrimStart('v', 'V');
        var plus = t.IndexOfAny(['+', '-']);
        if (plus > 0) t = t[..plus];
        return Version.TryParse(t, out var v) ? v : null;
    }

    /// <summary>The update in a GitHub release, if it is newer than <paramref name="current"/> and has a Windows installer.</summary>
    public static AvailableUpdate? FromRelease(string json, Version current)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) return null;
        if (root.TryGetProperty("prerelease", out var pre) && pre.ValueKind == JsonValueKind.True) return null;
        if (ParseTag(Str(root, "tag_name")) is not { } version || Normalise(version) <= Normalise(current)) return null;
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array) return null;

        foreach (var a in assets.EnumerateArray())
        {
            var name = Str(a, "name") ?? "";
            var url = Str(a, "browser_download_url") ?? "";
            if (!name.StartsWith("Noctera-Setup", StringComparison.OrdinalIgnoreCase) || !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) continue;
            // Only ever download from this repository's own release files.
            if (!Names.Any(r => url.StartsWith($"https://github.com/{Owner}/{r}/releases/download/", StringComparison.OrdinalIgnoreCase))) continue;
            var digest = Str(a, "digest");
            var sha = digest is not null && digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) ? digest[7..].ToLowerInvariant() : null;
            var size = a.TryGetProperty("size", out var s) && s.TryGetInt64(out var n) ? n : 0;
            return new AvailableUpdate(version, url, name, size, sha, Str(root, "html_url") ?? "", Str(root, "body") ?? "");
        }
        return null;
    }

    /// <summary>Treats 0.1 and 0.1.0 as the same version.</summary>
    private static Version Normalise(Version v) => new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
}
