using System.Text.RegularExpressions;
using Noctera.Core.Hardware;

namespace Noctera.App.ViewModels;

/// <summary>Turns raw hardware names and numbers into the short forms the screens use.</summary>
internal static partial class Format
{
    public static string CpuName(string raw)
    {
        var s = TradeMarks().Replace(raw, "");
        s = s.Replace("AMD ", "").Replace("Intel Core ", "Core ").Replace("Intel ", "");
        s = CoreCount().Replace(s, "");
        s = Generation().Replace(s, ""); // "13th Gen Core i9-13900K" -> "Core i9-13900K"
        s = s.Replace(" Processor", "").Replace(" CPU", "");
        s = At().Replace(s, "");
        return Spaces().Replace(s, " ").Trim();
    }

    public static string GpuName(string raw) =>
        Spaces().Replace(TradeMarks().Replace(raw, "").Replace("NVIDIA ", "").Replace("AMD ", ""), " ").Trim();

    public static string Size(double gb) => gb >= 1000 ? $"{Math.Round(gb / 1000d, 1):0.#} TB" : $"{gb:0} GB";

    public static string Bytes(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        >= 1L << 10 => $"{bytes / 1024d:0} KB",
        _ => $"{bytes} bytes",
    };

    public static string Media(DriveMedia m) => m switch
    {
        DriveMedia.Nvme => "NVMe",
        DriveMedia.Ssd => "SSD",
        DriveMedia.Hdd => "hard drive",
        _ => "drive",
    };

    /// <summary>"42 min", "1 h 5 min", "40 s".</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalMinutes < 1 ? $"{Math.Max(0, (int)t.TotalSeconds)} s"
        : t.TotalHours < 1 ? $"{(int)t.TotalMinutes} min"
        : $"{(int)t.TotalHours} h {t.Minutes} min";

    public static string Ago(DateTimeOffset when)
    {
        var span = DateTimeOffset.Now - when;
        return span.TotalSeconds < 60 ? "just now"
            : span.TotalMinutes < 2 ? "a minute ago"
            : span.TotalMinutes < 60 ? $"{(int)span.TotalMinutes} minutes ago"
            : span.TotalHours < 2 ? "an hour ago"
            : span.TotalHours < 24 ? $"{(int)span.TotalHours} hours ago"
            : when.ToString("d MMMM");
    }

    public static string Numeral(int n)
    {
        (int Value, string Text)[] table = [(10, "x"), (9, "ix"), (5, "v"), (4, "iv"), (1, "i")];
        var result = "";
        foreach (var (value, text) in table)
            while (n >= value) { result += text; n -= value; }
        return result + ".";
    }

    public static string Count(int n) => n switch
    {
        0 => "No", 1 => "One", 2 => "Two", 3 => "Three", 4 => "Four", 5 => "Five",
        6 => "Six", 7 => "Seven", 8 => "Eight", 9 => "Nine", _ => n.ToString(),
    };

    [GeneratedRegex(@"\((R|TM|C)\)", RegexOptions.IgnoreCase)] private static partial Regex TradeMarks();
    [GeneratedRegex(@"\b\d+-Core\b", RegexOptions.IgnoreCase)] private static partial Regex CoreCount();
    [GeneratedRegex(@"^\s*\d+(st|nd|rd|th) Gen\s+", RegexOptions.IgnoreCase)] private static partial Regex Generation();
    [GeneratedRegex(@"\s*@.*$")] private static partial Regex At();
    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
}
