using System.IO;
using Noctera.App.ViewModels;
using Noctera.Core.Localization;
using Noctera.Core.Recap;

namespace Noctera.App.Platform;

/// <summary>Gathers the week from what Noctera already keeps: game reports, restore points, snapshot copies and work modes.</summary>
public static class Recaps
{
    public static async Task<WeeklyRecap> BuildAsync(AppServices s)
    {
        var points = await s.Store.ListAsync();
        var copies = await Task.Run(() =>
        {
            try { return s.Snapshots.Store.List().SelectMany(f => f.Versions).Select(v => v.TakenAt).ToList(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return new List<DateTime>(); }
        });
        return WeeklyRecap.Build(DateTimeOffset.Now, s.Sessions.History, points, copies, s.WorkModes.History);
    }

    /// <summary>
    /// "What Afina did for you": every restore point, auto-save copy, Before-and-after start-up reading, game frame rate
    /// and checkup grade kept on this PC. The demo shows a PC that has had Afina for most of a year.
    /// </summary>
    public static async Task<AfinaTotals> BuildTotalsAsync(AppServices s, string? firstGrade, string? lastGrade)
    {
        var points = await s.Store.ListAsync();
        var proof = await s.Proof.ListAsync();
        var (years, copies) = await Task.Run(() =>
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");
            IReadOnlyList<YearStats> y = s.IsDemo ? [YearStats.Sample(DateTime.Today.Year)] : new YearStatsStore(folder).LoadAll();
            try { return (y, s.Snapshots.Store.List().SelectMany(f => f.Versions).Select(v => v.TakenAt).ToList()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (y, new List<DateTime>()); }
        });
        if (s.IsDemo)
        {
            var start = DateTimeOffset.Now.AddMonths(-10);
            proof = [new() { TakenAt = start, Values = new() { [Noctera.Core.Proof.ProofMetric.Startup] = 41.2 } },
                     new() { TakenAt = DateTimeOffset.Now.AddDays(-2), Values = new() { [Noctera.Core.Proof.ProofMetric.Startup] = 27.9 } }];
            points = points.Append(new Noctera.Core.Restore.RestorePoint { Action = "cleanup", Title = "Clean up", Change = "Sample", CreatedAt = start, CanUndo = false, BytesFreed = 48L * 1024 * 1024 * 1024 }).ToList();
            copies.AddRange(Enumerable.Range(0, 1180).Select(i => start.LocalDateTime.AddHours(i * 6)));
            firstGrade ??= "D";
        }
        return AfinaTotals.Build(years, points, copies, proof, firstGrade, lastGrade);
    }

    /// <summary>
    /// Noctera Wrapped for a year: the year's totals (kept as sessions and work modes end), restore points, project copies
    /// and Before-and-after readings. The demo shows a sample year.
    /// </summary>
    public static async Task<Wrapped> BuildWrappedAsync(AppServices s, int year)
    {
        var points = await s.Store.ListAsync();
        var proof = await s.Proof.ListAsync();
        var (stats, copies) = await Task.Run(() =>
        {
            var folder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Noctera");
            var y = s.IsDemo ? YearStats.Sample(year) : new YearStatsStore(folder).Load(year);
            try { return (y, s.Snapshots.Store.List().SelectMany(f => f.Versions).Select(v => v.TakenAt).ToList()); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return (y, new List<DateTime>()); }
        });
        if (s.IsDemo)
        {
            // A believable year for the demo: a faster start-up since January, and a good amount cleaned up.
            proof = [new() { TakenAt = new DateTimeOffset(year, 1, 12, 9, 0, 0, TimeSpan.Zero), Values = new() { [Noctera.Core.Proof.ProofMetric.Startup] = 41.2 } },
                     new() { TakenAt = new DateTimeOffset(year, 11, 30, 9, 0, 0, TimeSpan.Zero), Values = new() { [Noctera.Core.Proof.ProofMetric.Startup] = 27.9 } }];
            points = points.Append(new Noctera.Core.Restore.RestorePoint { Action = "cleanup", Title = "Clean up", Change = "Sample", CreatedAt = new DateTimeOffset(year, 6, 1, 9, 0, 0, TimeSpan.Zero), BytesFreed = 48L * 1024 * 1024 * 1024 }).ToList();
        }
        return Wrapped.Build(stats, points, copies, proof);
    }

    /// <summary>One line for Home and the Sunday note, e.g. "Mostly Roblox · best 178 FPS · cool all week".</summary>
    public static string Summary(WeeklyRecap r)
    {
        string T(string x) => Translator.T(x);
        if (r.IsEmpty) return T("Games played, space freed and changes made this week show here.");
        var parts = new List<string>();
        if (r.TopGame is { } g) parts.Add(string.Format(T("Mostly {0}"), g));
        if (r.BestFps is { } fps) parts.Add(string.Format(T("best {0:0} FPS"), fps));
        if (r.Sessions > 0) parts.Add(r.HotSessions == 0 ? T("cool all week") : r.HotSessions == 1 ? T("1 hot session") : string.Format(T("{0} hot sessions"), r.HotSessions));
        if (r.Copies > 0) parts.Add(r.Copies == 1 ? T("1 project copy kept") : string.Format(T("{0} project copies kept"), r.Copies));
        if (r.FocusTime >= TimeSpan.FromMinutes(1)) parts.Add(string.Format(T("{0} in work mode"), Format.Duration(r.FocusTime)));
        if (parts.Count == 0) parts.Add(T("Your PC, looked after"));
        var s = string.Join(" · ", parts);
        return char.ToUpper(s[0]) + s[1..] + ".";
    }

    /// <summary>The Sunday note: the figures, briefly.</summary>
    public static string Note(WeeklyRecap r)
    {
        string T(string x) => Translator.T(x);
        var bits = new List<string>();
        if (r.PlayTime > TimeSpan.Zero) bits.Add(string.Format(T("{0} of play"), Format.Duration(r.PlayTime)));
        if (r.BytesFreed > 0) bits.Add(string.Format(T("{0} freed"), Format.Bytes(r.BytesFreed)));
        if (r.Changes > 0) bits.Add(r.Changes == 1 ? T("1 change") : string.Format(T("{0} changes"), r.Changes));
        if (r.Copies > 0) bits.Add(r.Copies == 1 ? T("1 project copy kept") : string.Format(T("{0} project copies kept"), r.Copies));
        return string.Join(" · ", bits) + ". " + T("Click to see your week.");
    }
}
