namespace Noctera.Core.Snapshots;

/// <summary>The auto-save intervals offered: often enough to lose little, not so often that copies pile up.</summary>
public static class AutoSaveIntervals
{
    public static readonly IReadOnlyList<int> Minutes = [5, 10, 15, 30, 60];
    public const int Default = 10;

    public static int Normalize(int minutes) => Minutes.Contains(minutes) ? minutes : Default;

    public static bool IsDue(DateTime? last, DateTime now, int minutes) =>
        last is not { } l || now - l >= TimeSpan.FromMinutes(Normalize(minutes)) || now < l;
}

/// <summary>One look at a creative app: how busy it is, how much memory it holds, and whether its window answers.</summary>
public sealed record AppSample(string App, double CpuCores, long WorkingSetBytes, bool NotResponding);

/// <summary>The PC as a whole at the same moment.</summary>
public sealed record SystemSample(long TotalRamBytes, long AvailableRamBytes, bool HeatThrottling);

public enum GuardReason { NotResponding, LongOperation, MemoryClimbing, LowMemory, Heat }

/// <summary>Something that often comes before a crash, and the app it concerns.</summary>
public sealed record GuardEvent(string App, GuardReason Reason, DateTime At)
{
    public string Why => Reason switch
    {
        GuardReason.NotResponding => $"{App} stopped responding",
        GuardReason.LongOperation => $"{App} has been working much longer than usual",
        GuardReason.MemoryClimbing => $"{App}'s memory use is climbing fast",
        GuardReason.LowMemory => "The PC is nearly out of memory",
        _ => "The PC is slowing itself for heat",
    };
}

/// <summary>
/// Watches creative apps for the signs that often come before a crash, so a copy of the work can be taken first:
/// the window stops answering; an operation keeps the app busy far longer than its usual busy stretches; its memory
/// climbs by gigabytes in a minute; the PC runs out of memory; or it slows itself for heat. Fed every few seconds.
/// Each sign fires once, then not again for that app for ten minutes (a long operation: once per operation).
/// </summary>
public sealed class CrashGuard
{
    public static readonly TimeSpan HungFor = TimeSpan.FromSeconds(3);
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(10);
    public static readonly TimeSpan DefaultUsualBusy = TimeSpan.FromSeconds(90);
    public static readonly TimeSpan MinLongOperation = TimeSpan.FromSeconds(60);
    public const double BusyCores = 0.9;
    public const long ClimbBytes = 2L * 1024 * 1024 * 1024;
    public const double LowMemoryShare = 0.07;

    private sealed class AppState
    {
        public DateTime? HungSince;
        public DateTime? BusySince;
        public bool FiredThisStretch;
        public readonly List<TimeSpan> Stretches = [];
        public readonly Queue<(DateTime At, long Bytes)> Memory = new();
    }

    private readonly Dictionary<string, AppState> _apps = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<(string, GuardReason), DateTime> _fired = [];

    /// <summary>How long this app's busy stretches usually last: the median of the recent ones of 20 seconds or more.</summary>
    public TimeSpan UsualBusy(string app)
    {
        if (!_apps.TryGetValue(app, out var a) || a.Stretches.Count < 3) return DefaultUsualBusy;
        var sorted = a.Stretches.OrderBy(t => t).ToList();
        return sorted[sorted.Count / 2];
    }

    public IReadOnlyList<GuardEvent> Feed(DateTime now, IReadOnlyList<AppSample> apps, SystemSample system)
    {
        var events = new List<GuardEvent>();
        void Fire(string app, GuardReason reason)
        {
            if (_fired.TryGetValue((app, reason), out var last) && now - last < Cooldown && now >= last) return;
            _fired[(app, reason)] = now;
            events.Add(new GuardEvent(app, reason, now));
        }

        foreach (var s in apps.GroupBy(a => a.App, StringComparer.OrdinalIgnoreCase)
                     .Select(g => new AppSample(g.Key, g.Sum(x => x.CpuCores), g.Sum(x => x.WorkingSetBytes), g.Any(x => x.NotResponding))))
        {
            if (!_apps.TryGetValue(s.App, out var a)) _apps[s.App] = a = new AppState();

            // Not responding for a few seconds in a row.
            if (s.NotResponding)
            {
                a.HungSince ??= now;
                if (now - a.HungSince >= HungFor) Fire(s.App, GuardReason.NotResponding);
            }
            else a.HungSince = null;

            // A long operation: busy for twice its usual stretch (at least a minute). Learns each stretch's length when it ends.
            if (s.CpuCores >= BusyCores)
            {
                a.BusySince ??= now;
                var limit = TimeSpan.FromTicks(Math.Max(UsualBusy(s.App).Ticks * 2, MinLongOperation.Ticks));
                if (!a.FiredThisStretch && now - a.BusySince >= limit)
                {
                    a.FiredThisStretch = true;
                    events.Add(new GuardEvent(s.App, GuardReason.LongOperation, now));
                }
            }
            else if (a.BusySince is { } since)
            {
                var length = now - since;
                if (length >= TimeSpan.FromSeconds(20))
                {
                    a.Stretches.Add(length);
                    if (a.Stretches.Count > 20) a.Stretches.RemoveAt(0);
                }
                a.BusySince = null;
                a.FiredThisStretch = false;
            }

            // Memory climbing by gigabytes within a minute.
            a.Memory.Enqueue((now, s.WorkingSetBytes));
            while (a.Memory.Count > 0 && now - a.Memory.Peek().At > TimeSpan.FromSeconds(60)) a.Memory.Dequeue();
            if (s.WorkingSetBytes - a.Memory.Min(m => m.Bytes) >= ClimbBytes) Fire(s.App, GuardReason.MemoryClimbing);
        }

        // The PC as a whole: nearly out of memory, or slowing for heat. Concerns every open creative app.
        var names = apps.Select(a => a.App).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (system.TotalRamBytes > 0 && system.AvailableRamBytes < system.TotalRamBytes * LowMemoryShare)
            foreach (var n in names) Fire(n, GuardReason.LowMemory);
        if (system.HeatThrottling)
            foreach (var n in names) Fire(n, GuardReason.Heat);

        foreach (var gone in _apps.Keys.Where(k => !names.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList())
        {
            _apps[gone].HungSince = null;
            _apps[gone].BusySince = null;
            _apps[gone].FiredThisStretch = false;
            _apps[gone].Memory.Clear();
        }
        return events;
    }
}
