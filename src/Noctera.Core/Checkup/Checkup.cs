namespace Noctera.Core.Checkup;

/// <summary>What the checkup looked at. Every number comes from a tool Afina already has.</summary>
public sealed record CheckupInputs
{
    public int MajorFindings { get; init; }
    public int ModerateFindings { get; init; }
    public int MinorFindings { get; init; }
    /// <summary>Of the findings, how many Afina can fix itself (the rest come with steps).</summary>
    public int FixableFindings { get; init; }
    /// <summary>Junk Clean up would remove by default.</summary>
    public long JunkBytes { get; init; }
    /// <summary>Start-up apps that are on but could wait until opened.</summary>
    public int StartupCanWait { get; init; }
    /// <summary>Windows ads, nags and extras still on.</summary>
    public int QuietLeft { get; init; }
    /// <summary>Free space on the Windows drive, as a percentage; null when unknown.</summary>
    public double? SystemFreePercent { get; init; }
    public double? SystemFreeGb { get; init; }
}

/// <summary>One reason the grade isn't higher, with how many points it cost.</summary>
public sealed record CheckupReason(string Text, int Points, bool AfinaCanFix);

public sealed record CheckupResult(int Score, string Grade, IReadOnlyList<CheckupReason> Reasons)
{
    public bool IsPerfect => Reasons.Count == 0;
}

/// <summary>
/// The first-run checkup: a grade from A to F with the plain reasons behind it.
/// Starts at 100 and takes points off for each thing that slows the PC; the biggest reasons come first.
/// </summary>
public static class Checkup
{
    public static CheckupResult Grade(CheckupInputs i)
    {
        var reasons = new List<CheckupReason>();
        void Add(string text, int points, bool canFix) { if (points > 0) reasons.Add(new(text, points, canFix)); }

        var findings = i.MajorFindings + i.ModerateFindings + i.MinorFindings;
        if (findings > 0)
            Add(findings == 1 ? "1 setting holds this PC back" : $"{findings} settings hold this PC back",
                Math.Min(24, i.MajorFindings * 8 + i.ModerateFindings * 4 + i.MinorFindings * 1), i.FixableFindings > 0);

        var gb = i.JunkBytes / 1024d / 1024 / 1024;
        Add(gb >= 1 ? $"{gb:0.#} GB of junk files" : "", gb >= 10 ? 10 : gb >= 2 ? 6 : gb >= 1 ? 3 : 0, true);

        Add(i.StartupCanWait == 1 ? "1 app starts with Windows that could wait" : $"{i.StartupCanWait} apps start with Windows that could wait",
            Math.Min(15, i.StartupCanWait * 3), true);

        Add(i.QuietLeft == 1 ? "1 Windows ad or extra still runs in the background" : $"{i.QuietLeft} Windows ads and extras still run in the background",
            Math.Min(6, i.QuietLeft), true);

        if (i.SystemFreePercent is { } free)
        {
            // Both a small share and little space left: 90 GB free on a 1 TB drive is plenty for Windows, 9% or not.
            var gbFree = i.SystemFreeGb ?? double.MaxValue;
            Add($"The Windows drive is almost full ({i.SystemFreeGb:0.#} GB free)", free < 10 && gbFree < 50 ? 12 : free < 20 && gbFree < 30 ? 5 : 0, false);
        }

        reasons.Sort((a, b) => b.Points.CompareTo(a.Points));
        var score = Math.Max(0, 100 - reasons.Sum(r => r.Points));
        return new(score, GradeFor(score), reasons);
    }

    public static string GradeFor(int score) => score switch
    {
        >= 90 => "A",
        >= 80 => "B",
        >= 70 => "C",
        >= 60 => "D",
        _ => "F",
    };

    /// <summary>One line under the grade.</summary>
    public static string Verdict(string grade) => grade switch
    {
        "A" => "This PC is in great shape.",
        "B" => "In good shape, with a few things to tidy.",
        "C" => "Some things are slowing this PC down.",
        "D" => "This PC is held back in several ways.",
        _ => "This PC needs attention.",
    };
}
