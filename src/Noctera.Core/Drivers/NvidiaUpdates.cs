using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Noctera.Core.Drivers;

/// <summary>What the Drivers page offers for NVIDIA: nothing, a newer driver, or a move to the other kind (Game Ready or Studio).</summary>
public enum NvidiaStep { UpToDate, Update, Switch }

/// <summary>A graphics card in NVIDIA's driver catalog: its series (psid) and product (pfid).</summary>
public sealed record NvidiaProduct(string Name, int SeriesId, int ProductId);

/// <summary>NVIDIA's newest driver for a card, as its driver service gives it.</summary>
public sealed record NvidiaRelease(string Version, string Name, string Url, string? Released, string? Size, bool Studio)
{
    public string Title => $"{Name} {Version}";
}

/// <summary>
/// Reads NVIDIA's own driver service, the one behind its download page: the catalog of cards
/// (lookupValueSearch.aspx, TypeID 3) and the newest driver for one (AjaxDriverService, DriverManualLookup).
/// </summary>
public static class NvidiaCatalog
{
    public const string LookupUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=3";
    /// <summary>The catalog's series, by number: "GeForce RTX 20 Series (Notebooks)" tells a laptop series from a desktop one.</summary>
    public const string SeriesUrl = "https://www.nvidia.com/Download/API/lookupValueSearch.aspx?TypeID=2";

    /// <summary>The series numbers whose names say they are for laptops ("… (Notebooks)").</summary>
    public static IReadOnlySet<int> NotebookSeries(string seriesXml) =>
        ParseLookup(seriesXml).Where(s => s.Name.Contains("notebook", StringComparison.OrdinalIgnoreCase) || s.Name.Contains("laptop", StringComparison.OrdinalIgnoreCase))
            .Select(s => s.ProductId).ToHashSet();

    /// <summary>Windows 11 is 135 in NVIDIA's catalog, Windows 10 (64-bit) 57.</summary>
    public static int OsId(int windowsBuild) => windowsBuild >= 22000 ? 135 : 57;

    public static string DriverUrl(NvidiaProduct p, int osId, bool studio) =>
        "https://gfwsl.geforce.com/services_toolkit/services/com/nvidia/services/AjaxDriverService.php" +
        $"?func=DriverManualLookup&psid={p.SeriesId}&pfid={p.ProductId}&osID={osId}&languageCode=1033" +
        // Studio drivers come back only when the request doesn't filter on WHQL (checked live). NVIDIA's signature is checked before any install either way.
        $"&isWHQL={(studio ? 0 : 1)}&dch=1&upCRD={(studio ? 1 : 0)}&qnf=0&sort1=0&numberOfResults=1";

    /// <summary>The catalog's cards. Each is a LookupValue: its series in ParentID, its name and product number inside.</summary>
    public static IReadOnlyList<NvidiaProduct> ParseLookup(string xml)
    {
        var doc = XDocument.Parse(xml);
        var list = new List<NvidiaProduct>();
        foreach (var v in doc.Descendants().Where(e => e.Name.LocalName == "LookupValue"))
        {
            var name = v.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value.Trim();
            var value = v.Elements().FirstOrDefault(e => e.Name.LocalName == "Value")?.Value.Trim();
            var parent = v.Attribute("ParentID")?.Value;
            if (string.IsNullOrEmpty(name) || !int.TryParse(value, out var pfid) || !int.TryParse(parent, out var psid)) continue;
            list.Add(new NvidiaProduct(name, psid, pfid));
        }
        return list;
    }

    /// <summary>"NVIDIA GeForce RTX 4070 Laptop GPU" → "geforce rtx 4070 laptop gpu": no maker, single spaces, no ™ or ®.</summary>
    public static string Normalize(string name) =>
        Regex.Replace(Regex.Replace(name, @"[™®()]|\bNVIDIA\b", " ", RegexOptions.IgnoreCase), @"\s+", " ").Trim().ToLowerInvariant();

    /// <summary>
    /// The catalog entry for the card Windows names. The same name can sit in a desktop and a notebook series, and laptops
    /// don't always say so: newer ones call the card "… Laptop GPU", older ones just "GeForce RTX 2070". So a laptop
    /// (from the name, or the PC's own case type) takes the notebook entry, and a desktop the desktop one.
    /// </summary>
    /// <param name="isLaptop">This PC is a laptop (Windows' chassis type), whatever the card's name says.</param>
    /// <param name="notebookSeries">Series numbers that are for laptops, when known (<see cref="NotebookSeries"/>).</param>
    public static NvidiaProduct? Match(IReadOnlyList<NvidiaProduct> catalog, string windowsName, bool isLaptop = false, IReadOnlySet<int>? notebookSeries = null)
    {
        var want = Normalize(windowsName);
        var laptop = isLaptop || want.Contains("laptop") || want.Contains("mobile") || want.Contains("max-q");
        bool Notebook(NvidiaProduct p) =>
            notebookSeries?.Contains(p.SeriesId) == true || Normalize(p.Name).Contains("laptop") || Normalize(p.Name).Contains("notebook");
        NvidiaProduct? Pick(List<NvidiaProduct> found) =>
            found.Count == 0 ? null : found.FirstOrDefault(p => Notebook(p) == laptop) ?? found[0];

        if (Pick(catalog.Where(p => Normalize(p.Name) == want).ToList()) is { } exact && Notebook(exact) == laptop) return exact;
        // "GeForce RTX 3060 Laptop GPU" may be listed as "GeForce RTX 3060 Laptop GPU" or under a notebook series as "GeForce RTX 3060".
        return Pick(catalog.Where(p => Bare(p.Name) == Bare(windowsName)).ToList());
    }

    /// <summary>The card's name without laptop words: "geforce rtx 2070" for "NVIDIA GeForce RTX 2070 with Max-Q Design".</summary>
    private static string Bare(string name) =>
        Regex.Replace(Regex.Replace(Normalize(name), @"\b(laptop gpu|laptop|notebook|mobile|with max-q design|max-q design|max-q)\b", ""), @"\s+", " ").Trim();

    /// <summary>The newest driver in the driver service's answer, or null when it has none for this card.</summary>
    public static NvidiaRelease? ParseDriver(string json, bool studio)
    {
        using var doc = JsonDocument.Parse(json);
        if (!TryGet(doc.RootElement, "IDS", out var ids) || ids.ValueKind != JsonValueKind.Array || ids.GetArrayLength() == 0) return null;
        var first = ids[0];
        if (!TryGet(first, "downloadInfo", out var info)) return null;
        string? S(string key) => TryGet(info, key, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : null;
        var version = S("Version");
        var url = S("DownloadURL");
        if (string.IsNullOrWhiteSpace(version) || string.IsNullOrWhiteSpace(url)) return null;
        var name = Uri.UnescapeDataString(S("Name") ?? (studio ? "NVIDIA Studio Driver" : "GeForce Game Ready Driver")).Replace('+', ' ').Trim();
        return new NvidiaRelease(version.Trim(), name, url.Trim(), S("ReleaseDateTime"), S("DownloadURLFileSize"), studio);
    }

    private static bool TryGet(JsonElement e, string name, out JsonElement value)
    {
        value = default;
        if (e.ValueKind != JsonValueKind.Object) return false;
        foreach (var p in e.EnumerateObject())
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) { value = p.Value; return true; }
        return false;
    }

    /// <summary>Whether NVIDIA's version (566.36) is newer than the installed one (560.94).</summary>
    public static bool IsNewer(string latest, string? installed)
    {
        if (installed is null) return true;
        return Parse(latest) is { } a && Parse(installed) is { } b && a > b;
        static decimal? Parse(string v) => decimal.TryParse(v.Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out var d) ? d : null;
    }

    /// <summary>
    /// What to offer, given NVIDIA's newest driver of the chosen kind and the installed one. Game Ready and Studio
    /// drivers of the same number are the same driver. Studio comes out a little after Game Ready, so the newest Studio
    /// can be older than an installed Game Ready: then moving to it is a switch, offered but never automatic.
    /// </summary>
    /// <param name="installedStudio">Which kind Noctera last installed at this version, when it knows; null otherwise.</param>
    public static NvidiaStep StepFor(string latest, bool studio, string? installed, bool? installedStudio)
    {
        if (installed is null || IsNewer(latest, installed)) return installedStudio is { } k && k != studio ? NvidiaStep.Switch : NvidiaStep.Update;
        if (!IsNewer(installed, latest)) return NvidiaStep.UpToDate;            // the same number: the same driver
        return installedStudio == studio ? NvidiaStep.UpToDate : NvidiaStep.Switch; // installed is newer: another kind, a hotfix or a beta
    }

    /// <summary>Only NVIDIA's own download servers, over https, are trusted for the installer.</summary>
    public static bool IsTrustedDownload(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && (u.Host.Equals("us.download.nvidia.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("international.download.nvidia.com", StringComparison.OrdinalIgnoreCase)
            || u.Host.Equals("download.nvidia.com", StringComparison.OrdinalIgnoreCase))
        && u.AbsolutePath.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
}
