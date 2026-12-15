using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Noctera.Core.Crashes;

public enum CrashKind
{
    /// <summary>Windows stopped with a blue (or black) screen: a bug check.</summary>
    BlueScreen,
    /// <summary>The PC went off without shutting down and without a blue screen: power lost, or a hard freeze and a reset.</summary>
    SuddenShutdown,
    /// <summary>The graphics driver stopped responding and Windows restarted it (the screen flickers or goes black for a moment).</summary>
    GraphicsReset,
    /// <summary>An app closed itself because of an error.</summary>
    AppCrash,
    /// <summary>An app stopped responding and was closed.</summary>
    AppHang,
}

/// <summary>One crash, as Windows recorded it in its event logs.</summary>
public sealed record CrashEvent
{
    public required CrashKind Kind { get; init; }
    public required DateTimeOffset When { get; init; }
    /// <summary>The app's file name, for app crashes and hangs (e.g. "RobloxPlayerBeta.exe").</summary>
    public string? App { get; init; }
    public string? AppVersion { get; init; }
    /// <summary>The file the crash happened in, for app crashes (e.g. "nvwgf2umx.dll").</summary>
    public string? Module { get; init; }
    /// <summary>The bug check code (blue screens) or exception code (app crashes).</summary>
    public uint? Code { get; init; }
    /// <summary>Where Windows saved a crash dump, when it says so.</summary>
    public string? DumpPath { get; init; }
    /// <summary>The graphics driver's service name, for graphics resets (e.g. "nvlddmkm").</summary>
    public string? Driver { get; init; }
}

/// <summary>
/// Turns Windows event XML into <see cref="CrashEvent"/>s. The events read:
/// System: WER-SystemErrorReporting 1001 (a blue screen, with its code and dump), Kernel-Power 41 (the PC restarted without
/// shutting down cleanly; its BugcheckCode is the blue screen's, or 0 when there was none), Display 4101 (graphics driver reset).
/// Application: Application Error 1000 (app crash) and Application Hang 1002.
/// Data is read by name where Windows names it, and by position where older versions don't.
/// </summary>
public static class CrashEventParser
{
    public static CrashEvent? FromXml(string xml)
    {
        XElement root;
        try { root = XElement.Parse(xml); }
        catch (System.Xml.XmlException) { return null; }
        var ns = root.Name.Namespace;
        var system = root.Element(ns + "System");
        if (system is null) return null;
        var provider = system.Element(ns + "Provider")?.Attribute("Name")?.Value ?? "";
        if (!int.TryParse(system.Element(ns + "EventID")?.Value, out var id)) return null;
        if (!DateTimeOffset.TryParse(system.Element(ns + "TimeCreated")?.Attribute("SystemTime")?.Value, CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal, out var when)) return null;

        var data = root.Element(ns + "EventData")?.Elements(ns + "Data").ToList() ?? [];
        string? Named(string name) => data.FirstOrDefault(d => string.Equals((string?)d.Attribute("Name"), name, StringComparison.OrdinalIgnoreCase))?.Value;
        string? At(int i) => i < data.Count ? data[i].Value : null;
        string? Get(string name, int index) => Named(name) ?? (data.Any(d => d.Attribute("Name") is not null) ? null : At(index));

        switch (provider, id)
        {
            case ("Microsoft-Windows-WER-SystemErrorReporting", 1001):
            {
                var text = Get("param1", 0) ?? "";
                var code = Hex(Regex.Match(text, @"0x[0-9a-fA-F]+").Value);
                if (code is null) return null;
                return new CrashEvent { Kind = CrashKind.BlueScreen, When = when, Code = BugCheck.Normalize(code.Value), DumpPath = Blank(Get("param2", 1)) };
            }
            case ("Microsoft-Windows-Kernel-Power", 41):
            {
                var raw = Named("BugcheckCode") ?? At(0);
                var code = uint.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var c) ? c : Hex(raw) ?? 0;
                return code == 0
                    ? new CrashEvent { Kind = CrashKind.SuddenShutdown, When = when }
                    : new CrashEvent { Kind = CrashKind.BlueScreen, When = when, Code = BugCheck.Normalize(code) };
            }
            case ("Display", 4101):
                return new CrashEvent { Kind = CrashKind.GraphicsReset, When = when, Driver = Blank(At(0)) };
            case ("Application Error", 1000):
                return new CrashEvent
                {
                    Kind = CrashKind.AppCrash, When = when,
                    App = Blank(Get("AppName", 0)), AppVersion = Blank(Get("AppVersion", 1)),
                    Module = Blank(Get("ModuleName", 3)), Code = Hex(Get("ExceptionCode", 6)),
                };
            case ("Application Hang", 1002):
                return new CrashEvent { Kind = CrashKind.AppHang, When = when, App = Blank(At(0)), AppVersion = Blank(At(1)) };
            default:
                return null;
        }
    }

    /// <summary>
    /// A blue screen is usually recorded twice: Kernel-Power 41 as the PC starts again, and the error report a little later.
    /// Keeps one per crash (the error report, which has the dump), and drops an event already in the list.
    /// </summary>
    public static IReadOnlyList<CrashEvent> Merge(IEnumerable<CrashEvent> events)
    {
        var list = events.Distinct().OrderByDescending(e => e.When).ToList();
        var reports = list.Where(e => e.Kind == CrashKind.BlueScreen && e.DumpPath is not null).ToList();
        return list.Where(e => !(e.Kind == CrashKind.BlueScreen && e.DumpPath is null
                                 && reports.Any(r => r.Code == e.Code && (r.When - e.When).Duration() < TimeSpan.FromMinutes(30))))
                   .ToList();
    }

    private static uint? Hex(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        s = s.Trim();
        if (s.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) s = s[2..];
        return uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    private static string? Blank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();
}
