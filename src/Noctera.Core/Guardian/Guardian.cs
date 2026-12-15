using Noctera.Core.Doctor;
using Noctera.Core.Restore;
using Noctera.Core.Startup;

namespace Noctera.Core.Guardian;

/// <summary>An antivirus Windows Security knows about (Microsoft Defender or another).</summary>
public sealed record AntivirusProduct(string Name, bool Enabled, bool UpToDate)
{
    /// <summary>Microsoft's own (Windows Security lists it as "Windows Defender"); not Bitdefender and the like.</summary>
    public bool IsDefender => Name.Contains("Windows Defender", StringComparison.OrdinalIgnoreCase) || Name.Contains("Microsoft Defender", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Windows Security Center's productState: the second byte is the scanner (0x10 or 0x11 on, 0x00 or 0x01 off),
    /// the low byte the definitions (0x00 up to date, 0x10 out of date).
    /// </summary>
    public static AntivirusProduct FromState(string name, uint productState)
    {
        var scanner = (productState >> 8) & 0xFF;
        var definitions = productState & 0xFF;
        return new(name, scanner is 0x10 or 0x11, definitions == 0x00);
    }
}

/// <summary>Microsoft Defender's own status, when it can be read.</summary>
public sealed record DefenderStatus
{
    public bool AntivirusOn { get; init; }
    public bool RealTimeOn { get; init; }
    /// <summary>Days since its threat definitions were updated.</summary>
    public int? DefinitionsAgeDays { get; init; }
    /// <summary>Days since the last quick scan (or full scan, whichever is newer).</summary>
    public int? LastScanDays { get; init; }
    public bool? TamperProtected { get; init; }
}

/// <summary>Something Defender found.</summary>
public sealed record ThreatRecord(string Name, DateTimeOffset When, bool Resolved, string? Path, int Severity);

public enum GuardLevel { Good, Watch, Act }

/// <summary>What Guardian is telling you: one line each, worst first, with where to act.</summary>
public sealed record GuardItem(GuardLevel Level, string Title, string Text, string? Action = null, string? Key = null);

/// <summary>Everything Guardian read, in one place. Null means it could not be read on this PC (not "nothing there").</summary>
public sealed record GuardianInputs
{
    public IReadOnlyList<AntivirusProduct>? Antivirus { get; init; }
    public DefenderStatus? Defender { get; init; }
    public IReadOnlyList<ThreatRecord>? Threats { get; init; }
    /// <summary>Start-up apps added since the last time you looked.</summary>
    public IReadOnlyList<StartupEntry> NewStartup { get; init; } = [];
    /// <summary>Afina's changes that were changed back since.</summary>
    public IReadOnlyList<RestorePoint> Reverted { get; init; } = [];
}

/// <summary>
/// Guardian: watches what can quietly go wrong after a PC is set up. Whether an antivirus is on and current, what it found,
/// programs that added themselves to start-up, and settings changed back after Afina set them. It reports; it never removes
/// anything on its own.
/// </summary>
public static class Guardian
{
    public const int StaleDefinitionsDays = 7;
    public const int StaleScanDays = 14;
    public const int ThreatDays = 30;

    public static IReadOnlyList<GuardItem> Check(GuardianInputs i, DateTimeOffset now)
    {
        var items = new List<GuardItem>();
        var others = i.Antivirus?.Where(a => !a.IsDefender).ToList() ?? [];
        var otherOn = others.FirstOrDefault(a => a.Enabled);
        var defenderOn = i.Defender is { AntivirusOn: true, RealTimeOn: true } || i.Defender is null && i.Antivirus?.Any(a => a.IsDefender && a.Enabled) == true;

        // Protection.
        if (otherOn is not null)
            items.Add(otherOn.UpToDate
                ? new(GuardLevel.Good, $"{otherOn.Name} is protecting this PC", "It is on and its threat list is up to date.")
                : new(GuardLevel.Watch, $"{otherOn.Name} is out of date", "It is on, but its threat list is old. Open it and update it.", "OPEN WINDOWS SECURITY", "security"));
        else if (defenderOn)
        {
            var age = i.Defender?.DefinitionsAgeDays;
            items.Add(age is > StaleDefinitionsDays
                ? new(GuardLevel.Watch, "Microsoft Defender's threat list is out of date", $"It was last updated {age} days ago. Windows Update usually keeps it current; run it, or update from Windows Security.", "OPEN WINDOWS SECURITY", "security")
                : new(GuardLevel.Good, "Microsoft Defender is protecting this PC", "Real-time protection is on and its threat list is up to date."));
            if (i.Defender?.LastScanDays is > StaleScanDays)
                items.Add(new(GuardLevel.Watch, "No scan in a while", $"The last scan was {i.Defender.LastScanDays} days ago. A quick scan takes a few minutes.", "OPEN WINDOWS SECURITY", "security"));
        }
        else if (i.Defender is { AntivirusOn: true, RealTimeOn: false })
            items.Add(new(GuardLevel.Act, "Real-time protection is off", "Microsoft Defender is installed but isn't checking files as they open. Turn real-time protection back on in Windows Security.", "OPEN WINDOWS SECURITY", "security"));
        else if (i.Antivirus is not null || i.Defender is not null)
            items.Add(new(GuardLevel.Act, "No antivirus is protecting this PC", "Neither Microsoft Defender nor another antivirus is on. Turn on Microsoft Defender in Windows Security; it is free and built in.", "OPEN WINDOWS SECURITY", "security"));
        else
            items.Add(new(GuardLevel.Watch, "Couldn't read the antivirus status", "Windows didn't say which antivirus is on. Windows Security shows it.", "OPEN WINDOWS SECURITY", "security"));

        // What it found.
        if (i.Threats is { } threats)
        {
            var recent = threats.Where(t => now - t.When <= TimeSpan.FromDays(ThreatDays)).ToList();
            var open = recent.Where(t => !t.Resolved).ToList();
            if (open.Count > 0)
                items.Add(new(GuardLevel.Act, open.Count == 1 ? $"A threat needs your attention: {open[0].Name}" : $"{open.Count} threats need your attention",
                    "Microsoft Defender found it and hasn't finished dealing with it. Open Windows Security, Protection history, and choose what to do.", "OPEN PROTECTION HISTORY", "history"));
            else if (recent.Count > 0)
                items.Add(new(GuardLevel.Good, recent.Count == 1 ? "1 threat stopped this month" : $"{recent.Count} threats stopped this month",
                    "Microsoft Defender found and removed or blocked them. Nothing more to do.", "SEE PROTECTION HISTORY", "history"));
        }

        // Start-up sneak-ins.
        if (i.NewStartup.Count > 0)
            items.Add(new(GuardLevel.Watch,
                i.NewStartup.Count == 1 ? $"New at start-up: {i.NewStartup[0].Name}" : $"{i.NewStartup.Count} new apps start with Windows",
                "Added since you last looked. If you didn't install it on purpose, turn it off in Start-up apps.", "REVIEW", "startup"));

        // Settings changed back.
        if (i.Reverted.Count > 0)
            items.Add(new(GuardLevel.Watch,
                i.Reverted.Count == 1 ? $"Changed back: {i.Reverted[0].Title}" : $"{i.Reverted.Count} of Afina's settings were changed back",
                "A Windows update, a driver or an app put back what Afina had set. Refine again to set it back.", "REFINE AGAIN", "fixes"));

        return items.OrderByDescending(x => x.Level).ToList();
    }

    /// <summary>Start-up entries not in the list you last looked at. With no list yet, nothing is new: this one becomes the list.</summary>
    public static IReadOnlyList<StartupEntry> NewSince(IEnumerable<StartupEntry> now, IReadOnlyCollection<string>? known) =>
        known is null ? [] : now.Where(e => e.Enabled && !known.Contains(e.Id, StringComparer.OrdinalIgnoreCase)).ToList();

    /// <summary>Afina's changes still in place by its records, whose finding is back after a fresh scan.</summary>
    public static IReadOnlyList<RestorePoint> Reverted(IEnumerable<RestorePoint> points, IEnumerable<Finding> findings)
    {
        var current = findings.Select(f => (f.RuleId, f.Subject)).ToHashSet();
        return points.Where(p => p.CanUndo && p.UndoneAt is null && p.RuleId is not null && current.Contains((p.RuleId, p.Subject ?? "")))
            .GroupBy(p => (p.RuleId, p.Subject)).Select(g => g.OrderByDescending(p => p.CreatedAt).First())
            .ToList();
    }

    public static GuardLevel Overall(IReadOnlyList<GuardItem> items) => items.Count == 0 ? GuardLevel.Good : items.Max(i => i.Level);
}
