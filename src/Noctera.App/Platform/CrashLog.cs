using System.Diagnostics.Eventing.Reader;
using Noctera.Core.Crashes;

namespace Noctera.App.Platform;

public interface ICrashLog
{
    /// <summary>Crashes since the time given, newest first, each counted once.</summary>
    Task<IReadOnlyList<CrashEvent>> ReadAsync(DateTimeOffset since, CancellationToken cancel = default);
}

/// <summary>
/// Reads crashes from Windows' own event logs (System and Application), which any user can read. Nothing is sent anywhere.
/// </summary>
public sealed class WindowsCrashLog : ICrashLog
{
    private const int MostPerQuery = 400;
    /// <summary>Why a log couldn't be read, last time (for the CI check; the page shows what it could read).</summary>
    public static List<string> Errors { get; } = [];

    public Task<IReadOnlyList<CrashEvent>> ReadAsync(DateTimeOffset since, CancellationToken cancel = default) => Task.Run(() =>
    {
        var ms = Math.Max(0, (long)(DateTimeOffset.Now - since).TotalMilliseconds);
        // Windows' event queries take a small part of XPath: one selector, with and/or inside System[...].
        string Query(params (string Provider, int Id)[] kinds) =>
            "*[System[(" + string.Join(" or ", kinds.Select(k => $"(Provider[@Name='{k.Provider}'] and EventID={k.Id})")) +
            $") and TimeCreated[timediff(@SystemTime) <= {ms}]]]";
        var events = new List<CrashEvent>();
        Read("System", Query(("Microsoft-Windows-WER-SystemErrorReporting", 1001), ("Microsoft-Windows-Kernel-Power", 41), ("Display", 4101)), events, cancel);
        Read("Application", Query(("Application Error", 1000), ("Application Hang", 1002)), events, cancel);
        return CrashEventParser.Merge(events);
    }, cancel);

    private static void Read(string log, string xpath, List<CrashEvent> into, CancellationToken cancel)
    {
        try
        {
            using var reader = new EventLogReader(new EventLogQuery(log, PathType.LogName, xpath) { ReverseDirection = true });
            for (var n = 0; n < MostPerQuery && !cancel.IsCancellationRequested; n++)
            {
                using var record = reader.ReadEvent();
                if (record is null) break;
                string xml;
                try { xml = record.ToXml(); }
                catch (EventLogException) { continue; }
                if (CrashEventParser.FromXml(xml) is { } e) into.Add(e);
            }
        }
        catch (Exception e) when (e is EventLogException or UnauthorizedAccessException or InvalidOperationException)
        {
            lock (Errors) Errors.Add($"{log}: {e.GetType().Name}: {e.Message}");
        }
    }

    /// <summary>
    /// CI: "--crash-log-check --result file" reads this PC's real logs (90 days) and writes each crash with its explanation.
    /// Exit 0 when both logs could be queried, 1 when a query was refused.
    /// </summary>
    public static int RunCheck(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--result", StringComparison.OrdinalIgnoreCase));
        var result = i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
        var lines = new List<string>();
        try
        {
            var events = new WindowsCrashLog().ReadAsync(DateTimeOffset.Now.AddDays(-90)).GetAwaiter().GetResult();
            foreach (var e in events)
            {
                var x = CrashExplainer.Explain(e);
                lines.Add($"{e.When:yyyy-MM-dd HH:mm} | {e.Kind} | {x.Title} | {x.Technical} | {x.Cause}");
            }
            foreach (var p in CrashPatterns.Find(events)) lines.Add("pattern: " + p.Title);
            lines.Add($"{events.Count} crashes read.");
        }
        catch (Exception e) { lines.Add("failed: " + e); Errors.Add(e.Message); }
        lines.AddRange(Errors.Select(e => "error: " + e));
        if (result is not null) System.IO.File.WriteAllLines(result, lines);
        return Errors.Count == 0 ? 0 : 1;
    }
}

/// <summary>A month on a sample PC: a graphics driver that keeps failing, one game with an overlay problem, one power cut.</summary>
public sealed class DemoCrashLog : ICrashLog
{
    public async Task<IReadOnlyList<CrashEvent>> ReadAsync(DateTimeOffset since, CancellationToken cancel = default)
    {
        await Task.Delay(400, cancel);
        var now = DateTimeOffset.Now;
        return
        [
            new() { Kind = CrashKind.BlueScreen, When = now.AddDays(-1).AddHours(-3), Code = 0x116, DumpPath = @"C:\Windows\Minidump\demo-01.dmp" },
            new() { Kind = CrashKind.GraphicsReset, When = now.AddDays(-2).AddHours(-1), Driver = "nvlddmkm" },
            new() { Kind = CrashKind.AppCrash, When = now.AddDays(-3), App = "RobloxPlayerBeta.exe", AppVersion = "0.650.0.6500", Module = "nvwgf2umx.dll", Code = 0xC0000005 },
            new() { Kind = CrashKind.AppCrash, When = now.AddDays(-6), App = "FortniteClient-Win64-Shipping.exe", AppVersion = "31.10", Module = "DiscordHook64.dll", Code = 0xC0000005 },
            new() { Kind = CrashKind.AppCrash, When = now.AddDays(-9), App = "FortniteClient-Win64-Shipping.exe", AppVersion = "31.10", Module = "DiscordHook64.dll", Code = 0xC0000005 },
            new() { Kind = CrashKind.SuddenShutdown, When = now.AddDays(-14) },
            new() { Kind = CrashKind.AppHang, When = now.AddDays(-20), App = "Rhino.exe", AppVersion = "8.12" },
        ];
    }
}
