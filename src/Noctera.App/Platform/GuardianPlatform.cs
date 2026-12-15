using System.Management;
using Noctera.Core.Guardian;

namespace Noctera.App.Platform;

/// <summary>What Windows says about this PC's protection. Any part may be null when Windows doesn't say.</summary>
public sealed record SecurityReading(IReadOnlyList<AntivirusProduct>? Antivirus, DefenderStatus? Defender, IReadOnlyList<ThreatRecord>? Threats);

public interface ISecurityStatus
{
    Task<SecurityReading> ReadAsync();
}

/// <summary>
/// Reads Windows Security Center (every antivirus that registers with Windows) and Microsoft Defender's own status and
/// detections, through WMI. Read-only; nothing is changed or scanned.
/// </summary>
public sealed class WindowsSecurityStatus : ISecurityStatus
{
    private const uint Never = uint.MaxValue;

    public Task<SecurityReading> ReadAsync() => Task.Run(() => new SecurityReading(Antivirus(), Defender(), Threats()));

    private static IEnumerable<ManagementObject> Query(string scope, string wql)
    {
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(wql));
        searcher.Options.Timeout = TimeSpan.FromSeconds(20);
        return searcher.Get().Cast<ManagementObject>().ToList();
    }

    private static IReadOnlyList<AntivirusProduct>? Antivirus()
    {
        try
        {
            return Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct")
                .Select(o => AntivirusProduct.FromState(o["displayName"] as string ?? "Antivirus", Convert.ToUInt32(o["productState"] ?? 0u)))
                .ToList();
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    private static DefenderStatus? Defender()
    {
        try
        {
            var o = Query(@"root\Microsoft\Windows\Defender",
                "SELECT AntivirusEnabled, RealTimeProtectionEnabled, AntivirusSignatureAge, QuickScanAge, FullScanAge, IsTamperProtected FROM MSFT_MpComputerStatus").FirstOrDefault();
            if (o is null) return null;
            int? Days(string name) => o[name] is { } v && Convert.ToUInt32(v) is var d && d != Never ? (int)Math.Min(d, 100_000) : null;
            var quick = Days("QuickScanAge");
            var full = Days("FullScanAge");
            return new DefenderStatus
            {
                AntivirusOn = o["AntivirusEnabled"] is true,
                RealTimeOn = o["RealTimeProtectionEnabled"] is true,
                DefinitionsAgeDays = Days("AntivirusSignatureAge"),
                LastScanDays = quick is null ? full : full is null ? quick : Math.Min(quick.Value, full.Value),
                TamperProtected = o["IsTamperProtected"] as bool?,
            };
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>Defender's detections. Status 2 to 6 (cleaned, quarantined, removed, allowed, blocked) count as dealt with.</summary>
    private static IReadOnlyList<ThreatRecord>? Threats()
    {
        try
        {
            var names = Query(@"root\Microsoft\Windows\Defender", "SELECT ThreatID, ThreatName, SeverityID FROM MSFT_MpThreat")
                .GroupBy(o => Convert.ToInt64(o["ThreatID"])).ToDictionary(g => g.Key, g => g.First());
            return Query(@"root\Microsoft\Windows\Defender", "SELECT ThreatID, InitialDetectionTime, ThreatStatusID, Resources FROM MSFT_MpThreatDetection")
                .Select(o =>
                {
                    var id = Convert.ToInt64(o["ThreatID"]);
                    var t = names.GetValueOrDefault(id);
                    var when = o["InitialDetectionTime"] is string dmtf ? new DateTimeOffset(ManagementDateTimeConverter.ToDateTime(dmtf)) : DateTimeOffset.MinValue;
                    var status = Convert.ToInt32(o["ThreatStatusID"] ?? 0);
                    var path = (o["Resources"] as string[])?.FirstOrDefault();
                    // Defender writes "file:_C:\path", "process:_pid:…" and the like: keep the file path.
                    if (path is not null && path.StartsWith("file:_", StringComparison.OrdinalIgnoreCase)) path = path["file:_".Length..];
                    return new ThreatRecord(t?["ThreatName"] as string ?? "Unknown threat", when, status is >= 2 and <= 6, path, Convert.ToInt32(t?["SeverityID"] ?? 0));
                })
                .ToList();
        }
        catch (Exception e) when (e is ManagementException or UnauthorizedAccessException or System.Runtime.InteropServices.COMException) { return null; }
    }

    /// <summary>CI: "--guardian-check --result file" writes what Windows said, to see it on a real (server) Windows.</summary>
    public static int RunCheck(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--result", StringComparison.OrdinalIgnoreCase));
        var r = new WindowsSecurityStatus().ReadAsync().GetAwaiter().GetResult();
        var lines = new List<string>
        {
            "antivirus: " + (r.Antivirus is null ? "unreadable" : string.Join("; ", r.Antivirus.Select(a => $"{a.Name} on={a.Enabled} current={a.UpToDate}"))),
            "defender: " + (r.Defender is null ? "unreadable" : r.Defender.ToString()),
            "threats: " + (r.Threats is null ? "unreadable" : r.Threats.Count.ToString()),
        };
        foreach (var g in Guardian.Check(new GuardianInputs { Antivirus = r.Antivirus, Defender = r.Defender, Threats = r.Threats }, DateTimeOffset.Now))
            lines.Add($"{g.Level}: {g.Title}");
        if (i >= 0 && i + 1 < args.Length) System.IO.File.WriteAllLines(args[i + 1], lines);
        return 0;
    }
}

/// <summary>The demo: Defender on and current, one threat it stopped last week.</summary>
public sealed class DemoSecurityStatus : ISecurityStatus
{
    public async Task<SecurityReading> ReadAsync()
    {
        await Task.Delay(300);
        return new([new("Windows Defender", true, true)],
            new DefenderStatus { AntivirusOn = true, RealTimeOn = true, DefinitionsAgeDays = 0, LastScanDays = 3, TamperProtected = true },
            [new("PUA:Win32/Presenoker", DateTimeOffset.Now.AddDays(-6), true, @"C:\Users\Demo\Downloads\setup_free.exe", 1)]);
    }
}
