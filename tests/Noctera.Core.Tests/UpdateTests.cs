using Noctera.Core.Settings;
using Noctera.Core.Updates;
using Xunit;

namespace Noctera.Core.Tests;

public class UpdateTests
{
    private static string Release(string tag, string assetName = "Noctera-Setup-0.1.12.exe",
        string url = "https://github.com/Isaacnunez1/BiggestWorkload/releases/download/v0.1.12/Noctera-Setup-0.1.12.exe",
        bool prerelease = false) => $$"""
        {
          "tag_name": "{{tag}}", "draft": false, "prerelease": {{(prerelease ? "true" : "false")}},
          "html_url": "https://github.com/Isaacnunez1/BiggestWorkload/releases/tag/{{tag}}",
          "body": "Work modes now follow app switches.",
          "assets": [
            { "name": "Noctera-win-x64.zip", "browser_download_url": "https://github.com/Isaacnunez1/BiggestWorkload/releases/download/{{tag}}/Noctera-win-x64.zip", "size": 1 },
            { "name": "{{assetName}}", "browser_download_url": "{{url}}", "size": 70123456, "digest": "sha256:ABCDEF0123" }
          ]
        }
        """;

    [Theory]
    [InlineData("v0.1.12", "0.1.12")]
    [InlineData("0.2.0", "0.2.0")]
    [InlineData("v1.0.3+abc", "1.0.3")]
    [InlineData("nightly", null)]
    [InlineData("", null)]
    public void Tags_are_read_as_versions(string tag, string? expected) =>
        Assert.Equal(expected is null ? null : Version.Parse(expected), UpdateCheck.ParseTag(tag));

    [Fact]
    public void A_newer_release_offers_its_installer()
    {
        var u = UpdateCheck.FromRelease(Release("v0.1.12"), new Version(0, 1, 9));
        Assert.NotNull(u);
        Assert.Equal(new Version(0, 1, 12), u!.Version);
        Assert.Equal("Noctera-Setup-0.1.12.exe", u.InstallerName);
        Assert.Equal("abcdef0123", u.Sha256);
        Assert.Equal(70123456, u.Size);
    }

    [Theory]
    [InlineData("v0.1.9")]
    [InlineData("v0.1.8")]
    [InlineData("v0.1")]
    public void The_same_or_an_older_release_offers_nothing(string tag) =>
        Assert.Null(UpdateCheck.FromRelease(Release(tag), new Version(0, 1, 9)));

    [Fact]
    public void Prereleases_are_ignored() =>
        Assert.Null(UpdateCheck.FromRelease(Release("v0.2.0", prerelease: true), new Version(0, 1, 9)));

    [Fact]
    public void Installers_hosted_anywhere_else_are_refused() =>
        Assert.Null(UpdateCheck.FromRelease(Release("v0.2.0", url: "https://example.com/Noctera-Setup-0.2.0.exe"), new Version(0, 1, 9)));

    [Fact]
    public void Releases_without_an_installer_offer_nothing() =>
        Assert.Null(UpdateCheck.FromRelease(Release("v0.2.0", assetName: "notes.txt"), new Version(0, 1, 9)));

    [Fact]
    public void Settings_survive_a_round_trip_and_a_damaged_file()
    {
        var file = Path.Combine(Path.GetTempPath(), "noctera-settings-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var store = new AppSettingsStore(file);
            Assert.True(store.Load().CloseToTray);
            store.Save(new AppSettings { CloseToTray = false, CheckForUpdates = false });
            Assert.False(store.Load().CloseToTray);
            File.WriteAllText(file, "{ broken");
            Assert.True(store.Load().CheckForUpdates);
        }
        finally { File.Delete(file); }
    }
}
