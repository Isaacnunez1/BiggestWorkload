using System.Text.Json;
using System.Text.RegularExpressions;
using Noctera.Core.Localization;
using Xunit;

namespace Noctera.Core.Tests;

public class TranslatorTests
{
    private static string DictionaryFile()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "src", "Noctera.App", "Localization", "es.json")))
            dir = dir.Parent;
        return Path.Combine(dir!.FullName, "src", "Noctera.App", "Localization", "es.json");
    }

    private static void Spanish()
    {
        var file = DictionaryFile();
        Translator.UseDictionary(() => File.ReadAllText(file));
        Translator.SetLanguage(Translator.Spanish);
    }

    [Fact]
    public void Every_translation_keeps_its_placeholders()
    {
        using var doc = JsonDocument.Parse(File.ReadAllText(DictionaryFile()));
        var token = new Regex(@"\{[^{}]+\}");
        foreach (var e in doc.RootElement.GetProperty("strings").EnumerateObject())
        {
            var en = token.Matches(e.Name).Select(m => m.Value).ToHashSet();
            var es = token.Matches(e.Value.GetString()!).Select(m => m.Value).ToHashSet();
            Assert.True(en.SetEquals(es), $"\"{e.Name}\" and its translation have different placeholders.");
        }
    }

    [Fact]
    public void Translates_fixed_text_sentences_with_numbers_and_dates()
    {
        Spanish();
        Assert.Equal("Limpieza", Translator.T("Clean up"));
        Assert.Equal("  SELECCIONAR TODO ", Translator.T("  SELECT ALL "));
        Assert.Equal("12 archivos", Translator.T("12 files"));
        Assert.Equal("Activado. 4 copias de 2 archivos, usando 1.2 GB.", Translator.T("On. 4 copies of 2 files, using 1.2 GB."));
        Assert.Equal("Actualizado 13 dic", Translator.T("Updated 13 Dec"));
        Assert.Equal("Activo durante 5 min desde hace un minuto.", Translator.T("Active for 5 min since a minute ago."));
        Assert.Equal("3 mejoras encontradas.", Translator.T("3 refinements found."));
        Assert.Equal("Una pantalla de 180 Hz funcionando a 60 Hz", Translator.T("A 180 Hz display held at 60 Hz"));
        Assert.Equal("Blender · usado hoy", Translator.T("Blender · used today"));
        Assert.Equal("Something nobody wrote", Translator.T("Something nobody wrote"));
        Assert.Equal(["Limpieza", ""], Translator.Pair(["Clean", "up"])!);
        Translator.SetLanguage(Translator.English);
        Assert.Equal("Clean up", Translator.T("Clean up"));
        Assert.Null(Translator.Pair(["Clean", "up"]));
    }

    [Theory]
    [InlineData("Last scan · 19 hours ago", "Último escaneo · hace 19 horas")]
    [InlineData("1.  Keep the PC's vents clear, with a few inches of space around it.", "1.  Mantén libres las rejillas de la PC, con unos centímetros de espacio alrededor.")]
    [InlineData("8 start with Windows · 1 turned off · 3 could wait until you open them", "8 se inician con Windows · 1 desactivada · 3 podrían esperar a que las abras")]
    [InlineData("Off. Clean up leaves the Recycle Bin alone. It holds 1.7 GB right now.", "Desactivado. La limpieza no toca la Papelera de reciclaje. Ahora contiene 1.7 GB.")]
    [InlineData("Desactivado · 13 December 2026 · 20:10", "Desactivado · 13 de diciembre de 2026 · 20:10")]
    [InlineData("Updated 13 December 2026", "Actualizado 13 de diciembre de 2026")]
    [InlineData("Three better, one slower since the first reading on 13 December.", "Tres medidas mejoraron, una empeoró desde la primera medición, el 13 de diciembre.")]
    [InlineData("One better since the first reading on 2 May.", "Una medida mejoró desde la primera medición, el 2 de mayo.")]
    [InlineData("18% quicker", "18% más rápido")]
    [InlineData("Rhino has three windows open. Focus one and it gets the fastest cores; the others wait in Windows' efficiency mode until you release it or close that file.", null)]
    public void Pieces_joined_with_dots_and_number_words(string english, string? spanish)
    {
        Spanish();
        try
        {
            var es = Translator.T(english);
            if (spanish is not null) Assert.Equal(spanish, es);
            Assert.DoesNotContain("three", es);
            Assert.DoesNotContain("Last scan", es);
        }
        finally { Translator.SetLanguage(Translator.English); }
    }

    [Fact]
    public void Driver_lines_put_together_in_code_are_translated()
    {
        Spanish();
        try
        {
            Assert.Equal(
                "2 controladores instalados. Windows creó antes un punto de restauración. Si un dispositivo falla, Administrador de dispositivos › el dispositivo › Revertir al controlador anterior vuelve a poner el anterior.",
                Translator.T("2 drivers installed. Windows made a restore point first. If a device misbehaves, Device Manager › the device › Roll back driver puts the old one back."));
            var age = Translator.T("Driver 32.0.15.6094 · 214 days old. Windows Update offers graphics drivers late, if at all, so Noctera asks NVIDIA directly.");
            Assert.DoesNotContain("days old", age);
        }
        finally { Translator.SetLanguage(Translator.English); }
    }

    [Fact]
    public void Router_steps_are_fully_in_spanish()
    {
        var link = new Noctera.Core.Network.WifiLink("Casa", 2437, 58, 144, 130, "Wi-Fi 6");
        Noctera.Core.Network.WifiNeighbour[] around = [new("Casa", 2437, 58), new("A", 2437, 66), new("B", 2442, 51), new("C", 2432, 44), new("D", 2437, 38)];
        var reports = new[]
        {
            new Noctera.Core.Network.HomeNetworkReport(new("192.168.1.1", "TP-Link", "Archer AX55"), new(14, 182, 96, 312, 38), 24, link, around),
            new Noctera.Core.Network.HomeNetworkReport(new("192.168.1.254", "Huawei", "HG8145V5"), new(14, 30, 400, 90, 10), 3, null, null),
            new Noctera.Core.Network.HomeNetworkReport(new("192.168.4.1", "eero", "eero 6"), new(14, 20, 20, 90, 10), 3, link, around),
            new Noctera.Core.Network.HomeNetworkReport(new("10.0.0.1", "Acme", null), new(14, 120, 20, 90, 10), 3, null, null),
            new Noctera.Core.Network.HomeNetworkReport(null, null, null, null, null),
        };
        Spanish();
        try
        {
            foreach (var step in reports.SelectMany(Noctera.Core.Network.HomeNetwork.Steps))
                foreach (var text in new[] { step.Title, step.Text })
                {
                    var es = Translator.T(text);
                    foreach (var word in new[] { " the ", "every ", " your ", "When ", "Turn ", " usually ", "Channel ", " is " })
                        Assert.False(es.Contains(word), $"Not translated: {es}");
                }
        }
        finally { Translator.SetLanguage(Translator.English); }
    }

    [Theory]
    [InlineData("NVIDIA's installer is unpacking and installing the driver. It usually takes 5 to 10 minutes, and the screen goes black a few times while the driver switches. Time so far: 4 min.")]
    [InlineData("The new driver is in. NVIDIA's installer is finishing up. Time so far: 7 min.")]
    [InlineData("NVIDIA driver 621.47 · installed just now. Windows Update offers graphics drivers late, if at all, so Noctera asks NVIDIA directly.")]
    public void Nvidia_install_stages_are_in_spanish(string english)
    {
        Spanish();
        try
        {
            var es = Translator.T(english);
            foreach (var word in new[] { "installer", "Time so far", "driver", "just now", "Windows Update offers" })
                Assert.False(es.Contains(word), $"Not translated: {es}");
        }
        finally { Translator.SetLanguage(Translator.English); }
    }

    [Fact]
    public void Router_facts_are_in_spanish()
    {
        Spanish();
        try
        {
            var es = Translator.T("At 192.168.1.1. The address and password to sign in are usually on a sticker on the router. If the browser warns that the connection isn't private, that's normal for routers: choose Advanced, then continue to 192.168.1.1.");
            Assert.Equal("En 192.168.1.1. La dirección y la contraseña para entrar suelen estar en una etiqueta del router. Si el navegador avisa que la conexión no es privada, es normal en los routers: elige Configuración avanzada y luego continúa a 192.168.1.1.", es);
        }
        finally { Translator.SetLanguage(Translator.English); }
    }
}
