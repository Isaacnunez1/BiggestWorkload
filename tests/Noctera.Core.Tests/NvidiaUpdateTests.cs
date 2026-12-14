using Noctera.Core.Drivers;
using Xunit;

namespace Noctera.Core.Tests;

public class NvidiaUpdateTests
{
    private const string Lookup = """
        <?xml version="1.0" encoding="utf-8"?>
        <LookupValueSearch>
          <LookupValues>
            <LookupValue ParentID="127" RequiresProduct="True"><Name>GeForce RTX 4070</Name><Value>1015</Value></LookupValue>
            <LookupValue ParentID="127" RequiresProduct="True"><Name>GeForce RTX 4070 SUPER</Name><Value>1041</Value></LookupValue>
            <LookupValue ParentID="129" RequiresProduct="True"><Name>GeForce RTX 4070 Laptop GPU</Name><Value>1007</Value></LookupValue>
            <LookupValue ParentID="120" RequiresProduct="True"><Name>NVIDIA GeForce RTX 3060</Name><Value>933</Value></LookupValue>
            <LookupValue ParentID="123" RequiresProduct="True"><Name>GeForce RTX 3060</Name><Value>942</Value></LookupValue>
            <LookupValue ParentID="x"><Name>Broken</Name><Value>1</Value></LookupValue>
          </LookupValues>
        </LookupValueSearch>
        """;

    [Fact]
    public void Windows_card_names_find_the_right_catalog_entry()
    {
        var catalog = NvidiaCatalog.ParseLookup(Lookup);
        Assert.Equal(5, catalog.Count);
        Assert.Equal(1015, NvidiaCatalog.Match(catalog, "NVIDIA GeForce RTX 4070")!.ProductId);
        Assert.Equal(1041, NvidiaCatalog.Match(catalog, "NVIDIA GeForce RTX 4070 SUPER")!.ProductId);
        Assert.Equal(1007, NvidiaCatalog.Match(catalog, "NVIDIA GeForce RTX 4070 Laptop GPU")!.ProductId);
        Assert.Equal(933, NvidiaCatalog.Match(catalog, "NVIDIA GeForce RTX 3060")!.ProductId);
        Assert.Null(NvidiaCatalog.Match(catalog, "NVIDIA GeForce RTX 9999"));
    }

    [Fact]
    public void The_newest_driver_is_read_from_the_service_answer()
    {
        var json = """
            {"Success":"1","IDS":[{"downloadInfo":{"Success":"1","ID":"240000","Version":"572.83","Name":"GeForce%20Game%20Ready%20Driver",
            "ReleaseDateTime":"Tue Mar 18, 2025","DownloadURL":"https:\/\/us.download.nvidia.com\/Windows\/572.83\/572.83-desktop-win10-win11-64bit-international-dch-whql.exe",
            "DownloadURLFileSize":"862.42 MB"}}]}
            """;
        var r = NvidiaCatalog.ParseDriver(json, studio: false)!;
        Assert.Equal("572.83", r.Version);
        Assert.Equal("GeForce Game Ready Driver", r.Name);
        Assert.True(NvidiaCatalog.IsTrustedDownload(r.Url));
        Assert.Null(NvidiaCatalog.ParseDriver("""{"Success":"0","IDS":[]}""", false));
    }

    [Fact]
    public void Versions_compare_as_numbers_and_only_NVIDIA_downloads_are_trusted()
    {
        Assert.True(NvidiaCatalog.IsNewer("572.83", "560.94"));
        Assert.False(NvidiaCatalog.IsNewer("560.94", "560.94"));
        Assert.False(NvidiaCatalog.IsNewer("560.94", "572.16"));
        Assert.True(NvidiaCatalog.IsNewer("572.83", null));
        Assert.False(NvidiaCatalog.IsTrustedDownload("http://us.download.nvidia.com/Windows/1/a.exe"));
        Assert.False(NvidiaCatalog.IsTrustedDownload("https://us.download.nvidia.com.evil.example/a.exe"));
        Assert.False(NvidiaCatalog.IsTrustedDownload("https://us.download.nvidia.com/Windows/1/a.zip"));
        Assert.Equal(135, NvidiaCatalog.OsId(26100));
        Assert.Equal(57, NvidiaCatalog.OsId(19045));
    }

    [Fact]
    public void Studio_requests_do_not_filter_on_whql()
    {
        // NVIDIA's service returns no Studio driver when isWHQL=1 (seen live for RTX 4070, RTX 4060 Laptop and GTX 1660 SUPER).
        var card = new NvidiaProduct("GeForce RTX 4070", 127, 1015);
        Assert.Contains("&isWHQL=0&dch=1&upCRD=1", NvidiaCatalog.DriverUrl(card, 135, studio: true));
        Assert.Contains("&isWHQL=1&dch=1&upCRD=0", NvidiaCatalog.DriverUrl(card, 135, studio: false));
        Assert.Contains("psid=127&pfid=1015&osID=135", NvidiaCatalog.DriverUrl(card, 135, studio: false));
    }

    [Theory]
    // Game Ready 621.47 installed, Studio chosen, newest Studio older: a switch (a clean install of the older driver).
    [InlineData("620.84", true, "621.47", null, NvidiaStep.Switch)]
    [InlineData("620.84", true, "621.47", false, NvidiaStep.Switch)]
    // The same number in both kinds is the same driver.
    [InlineData("621.47", true, "621.47", false, NvidiaStep.UpToDate)]
    [InlineData("621.47", false, "621.47", true, NvidiaStep.UpToDate)]
    // Newer of the chosen kind: an update, or a switch when Noctera knows the other kind is in.
    [InlineData("622.10", false, "621.47", null, NvidiaStep.Update)]
    [InlineData("622.10", false, "621.47", false, NvidiaStep.Update)]
    [InlineData("622.10", false, "620.84", true, NvidiaStep.Switch)]
    // Already on the chosen kind, a hotfix newer than NVIDIA's listed one: left alone.
    [InlineData("620.84", true, "620.90", true, NvidiaStep.UpToDate)]
    [InlineData("620.84", false, null, null, NvidiaStep.Update)]
    public void Switching_between_Game_Ready_and_Studio_offers_the_right_step(string latest, bool studio, string? installed, bool? installedStudio, NvidiaStep step) =>
        Assert.Equal(step, NvidiaCatalog.StepFor(latest, studio, installed, installedStudio));
}
