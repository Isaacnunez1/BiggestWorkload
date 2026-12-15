using System.Globalization;
using System.Text;
using System.Text.Json;
using Noctera.Core.Hardware;

namespace Noctera.Core.Ask;

/// <summary>One earlier question and its answer, sent back so a follow-up makes sense.</summary>
public sealed record AskTurn(string Q, string A);

/// <summary>What goes to the Ask Noctera server.</summary>
public sealed record AskQuestion(string Install, string Lang, string Question, string Context, IReadOnlyList<AskTurn> History)
{
    /// <summary>Which Noctera tool is asking. The server keeps instructions for each.</summary>
    public string Tool { get; init; } = "afina";
}

public enum AskOutcome { Answered, Declined, OutOfQuestions, Busy, NotReady, Offline, Failed }

/// <summary>The server's reply, already in plain words for the page.</summary>
public sealed record AskAnswer(AskOutcome Outcome, string Text, int? Left = null)
{
    public bool Ok => Outcome is AskOutcome.Answered or AskOutcome.Declined;

    public const string NotReadyText = "Ask Noctera isn't switched on yet. It comes in an update soon.";
    public const string OfflineText = "Couldn't reach Ask Noctera. Check the internet connection and try again.";
    public const string OutText = "That's all the free questions for today. More tomorrow.";
    public const string BusyText = "Ask Noctera is busy right now. Try again in a little while.";
    public const string FailedText = "Ask Noctera couldn't answer that time. Try again.";

    /// <summary>Reads the server's JSON. Any status or shape it doesn't know becomes a plain failure.</summary>
    public static AskAnswer FromServer(int status, string body)
    {
        JsonElement j;
        try { j = JsonDocument.Parse(body).RootElement.Clone(); }
        catch (JsonException) { return new(AskOutcome.Failed, FailedText); }
        if (j.ValueKind != JsonValueKind.Object) return new(AskOutcome.Failed, FailedText);

        int? left = j.TryGetProperty("left", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? n : null;
        if (status == 200 && j.TryGetProperty("answer", out var a) && a.ValueKind == JsonValueKind.String && a.GetString() is { Length: > 0 } text)
        {
            var refused = j.TryGetProperty("refused", out var r) && r.ValueKind == JsonValueKind.True;
            return new(refused ? AskOutcome.Declined : AskOutcome.Answered, text.Trim(), left);
        }
        var error = j.TryGetProperty("error", out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        return error switch
        {
            "limit" => new(AskOutcome.OutOfQuestions, OutText, 0),
            "busy" => new(AskOutcome.Busy, BusyText),
            "unavailable" => new(AskOutcome.NotReady, NotReadyText),
            _ => new(AskOutcome.Failed, FailedText),
        };
    }
}

public interface IAskNoctera
{
    /// <summary>False until the server's address is set in the app.</summary>
    bool IsReady { get; }
    Task<AskAnswer> AskAsync(AskQuestion question, CancellationToken ct = default);
}

/// <summary>What Afina knows about this PC right now, for the summary sent with a question.</summary>
public sealed record AskFacts
{
    public HardwareProfile? Pc { get; init; }
    /// <summary>"Gaming" or "Creative".</summary>
    public string? Side { get; init; }
    public string? Grade { get; init; }
    public int? Score { get; init; }
    public IReadOnlyList<string> GradeReasons { get; init; } = [];
    /// <summary>Open items on the Fixes page.</summary>
    public IReadOnlyList<string> Fixes { get; init; } = [];
    /// <summary>Crashes of the last 30 days, newest first: what it was and when.</summary>
    public IReadOnlyList<(string Title, DateTimeOffset When)> Crashes { get; init; } = [];
    public IReadOnlyList<string> CrashPatterns { get; init; } = [];
    /// <summary>Guardian's lines that aren't all clear.</summary>
    public IReadOnlyList<string> Guardian { get; init; } = [];
}

/// <summary>
/// Turns what Afina knows into a short plain summary for the AI. Hardware, settings and findings only: no user name,
/// computer name, file paths or drive labels.
/// </summary>
public static class AskContext
{
    public const int MaxLength = 6000;
    private const int MaxCrashes = 12;

    public static string Build(AskFacts f, DateTimeOffset now)
    {
        var s = new StringBuilder();
        var inv = CultureInfo.InvariantCulture;
        void Line(string text) => s.Append(text).Append('\n');

        Line($"Today: {now:yyyy-MM-dd}");
        if (f.Side is { } side) Line($"Uses Afina for: {(side == "Creative" ? "creative work" : "gaming")}");
        if (f.Pc is { } pc)
        {
            var sys = pc.System;
            var kind = sys.IsLaptop ? (sys.OnBattery ? "laptop, on battery" : "laptop") : "desktop";
            var model = $"{sys.Manufacturer} {sys.Model}".Trim();
            Line($"PC: {(model.Length > 0 ? model + ", " : "")}{kind}");
            if (sys.OsName.Length > 0) Line($"Windows: {sys.OsName} {sys.OsBuild}".TrimEnd());
            if (pc.Cpu.Name.Length > 0) Line($"CPU: {pc.Cpu.Name.Trim()} ({pc.Cpu.Cores} cores, {pc.Cpu.Threads} threads)");
            foreach (var g in pc.Gpus)
            {
                var age = g.DriverAgeDays(now.LocalDateTime) is { } d ? $", driver {g.DriverVersion} from {d} days ago" : g.DriverVersion.Length > 0 ? $", driver {g.DriverVersion}" : "";
                Line($"GPU: {g.Name.Trim()}{(g.IsDiscrete ? "" : " (built-in)")}{age}");
            }
            var m = pc.Memory;
            var speed = m.ConfiguredMts > 0 ? $" at {m.ConfiguredMts} MT/s" + (m.ReportedMaxMts > m.ConfiguredMts ? $" (modules rated {m.ReportedMaxMts})" : "") : "";
            Line($"Memory: {m.TotalGb.ToString(inv)} GB {m.Type}{speed}, {m.ModuleCount} of {m.SlotCount} slots".Replace("  ", " "));
            foreach (var d in pc.Drives)
            {
                var media = d.Media switch { DriveMedia.Nvme => "NVMe SSD", DriveMedia.Ssd => "SSD", DriveMedia.Hdd => "hard drive", _ => "drive" };
                var health = d.Health is { Length: > 0 } h && h != "Healthy" ? $", health: {h}" : "";
                Line($"Drive {d.Letter}{(d.IsSystem ? " (Windows)" : "")}: {media}, {d.FreeGb.ToString(inv)} GB free of {d.SizeGb.ToString(inv)} GB{health}");
            }
            foreach (var disp in pc.Displays)
                Line($"Display: {disp.Width}x{disp.Height} at {disp.CurrentHz} Hz{(disp.MaxHz > disp.CurrentHz ? $" (can do {disp.MaxHz} Hz)" : "")}");
            if (sys.GameMode is { } gm) Line($"Windows Game Mode: {(gm ? "on" : "off")}");
            if (sys.GpuScheduling is { } gs) Line($"Hardware-accelerated GPU scheduling: {(gs ? "on" : "off")}");
            if (pc.MainCreativeApp is { } app) Line($"Main creative app: {app.Name}");
        }
        if (f.Grade is { } grade)
        {
            Line($"Afina checkup: grade {grade}{(f.Score is { } sc ? $", {sc} out of 100" : "")}");
            foreach (var r in f.GradeReasons) Line($"- {r}");
        }
        if (f.Fixes.Count > 0)
        {
            Line("Open on the Fixes page:");
            foreach (var x in f.Fixes) Line($"- {x}");
        }
        if (f.Crashes.Count > 0)
        {
            Line($"Crashes in the last 30 days: {f.Crashes.Count}");
            foreach (var (title, when) in f.Crashes.Take(MaxCrashes)) Line($"- {when.LocalDateTime:yyyy-MM-dd HH:mm}: {title}");
            if (f.Crashes.Count > MaxCrashes) Line($"- and {f.Crashes.Count - MaxCrashes} older");
            foreach (var p in f.CrashPatterns) Line($"Pattern: {p}");
        }
        else if (f.Pc is not null) Line("Crashes in the last 30 days: none found");
        if (f.Guardian.Count > 0)
        {
            Line("Guardian (security):");
            foreach (var g in f.Guardian) Line($"- {g}");
        }

        var text = s.ToString().TrimEnd();
        return text.Length <= MaxLength ? text : text[..MaxLength];
    }
}
