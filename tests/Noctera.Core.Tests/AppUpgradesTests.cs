using Noctera.Core.Updates;
using Xunit;

public class AppUpgradesTests
{
    private const string English =
        "   - \r   \\ \r   | \r\r" +
        "Name                               Id                              Version       Available     Source\r\n" +
        "-----------------------------------------------------------------------------------------------------\r\n" +
        "Discord                            Discord.Discord                 1.0.9163      1.0.9175      winget\r\n" +
        "Mozilla Firefox (x64 en-US)        Mozilla.Firefox                 128.0         129.0.1       winget\r\n" +
        "Microsoft Visual C++ 2015-2022 Re… Microsoft.VCRedist.2015+.x64    14.38.33135.0 14.40.33810.0 winget\r\n" +
        "Some Tool                          Vendor.SomeVeryLongToolNameTha… < 2.0         2.4.1         winget\r\n" +
        "5 upgrades available.\r\n" +
        "\r\n" +
        "The following packages have an upgrade available, but require explicit targeting for upgrade:\r\n" +
        "Name      Id             Version Available Source\r\n" +
        "--------------------------------------------------\r\n" +
        "Pinned    Pin.Me         1.0     2.0       winget\r\n";

    [Fact]
    public void Reads_the_first_table_and_leaves_out_explicit_ones()
    {
        var apps = WingetTable.Parse(English);
        Assert.Equal(4, apps.Count);
        Assert.Equal(new AppUpgrade("Discord", "Discord.Discord", "1.0.9163", "1.0.9175", "winget"), apps[0]);
        Assert.Equal("Mozilla Firefox (x64 en-US)", apps[1].Name);
        Assert.Equal("129.0.1", apps[1].Available);
        Assert.Equal("Microsoft.VCRedist.2015+.x64", apps[2].Id);
        Assert.DoesNotContain(apps, a => a.Id == "Pin.Me");
    }

    [Fact]
    public void Shortened_ids_and_unknown_versions()
    {
        var tool = WingetTable.Parse(English)[3];
        Assert.Equal("< 2.0", tool.Version);
        Assert.True(tool.IdShortened);
        Assert.Equal("Vendor.SomeVeryLongToolNameTha", tool.IdQuery);
        Assert.Equal("Some Tool", tool.Name);
    }

    [Fact]
    public void Header_in_another_language_and_wide_letters_in_a_name()
    {
        const string spanish =
            "Nombre          Id                 Versión  Disponible Origen\n" +
            "-------------------------------------------------------------\n" +
            "微信            Tencent.WeChat     3.9.10   3.9.12     winget\n" +
            "Notepad++       Notepad++.Notepad++ 8.6.0   8.6.9      winget\n" +
            "2 actualizaciones disponibles.\n";
        var apps = WingetTable.Parse(spanish);
        Assert.Equal(2, apps.Count);
        Assert.Equal(new AppUpgrade("微信", "Tencent.WeChat", "3.9.10", "3.9.12", "winget"), apps[0]);
        Assert.Equal("Notepad++.Notepad++", apps[1].Id);
    }

    [Fact]
    public void Nothing_to_update_is_an_empty_list()
    {
        Assert.Empty(WingetTable.Parse("No available upgrade found.\r\nNo newer package versions are available from the configured sources.\r\n"));
        Assert.Empty(WingetTable.Parse(""));
    }

    [Fact]
    public void Table_without_a_source_column()
    {
        var apps = WingetTable.Parse("Name   Id        Version Available\n---------------------------------\nApp X  Vend.AppX 1.0     1.1\n");
        Assert.Single(apps);
        Assert.Null(apps[0].Source);
        Assert.Equal("App X", apps[0].Name);
    }

    [Theory]
    [InlineData(0, true, "Updated")]
    [InlineData(unchecked((int)0x8A150101), false, "The app is open. Close it and try again.")]
    [InlineData(unchecked((int)0x8A150109), true, "Updated. Restart the PC to finish.")]
    [InlineData(unchecked((int)0x8A150107), false, "No internet connection.")]
    [InlineData(1603, false, "The installer stopped (code 0x00000643).")]
    public void Exit_codes_in_plain_words(int code, bool ok, string message)
    {
        var r = WingetExit.Explain(code);
        Assert.Equal(ok, r.Ok);
        Assert.Equal(message, r.Message);
    }
}
