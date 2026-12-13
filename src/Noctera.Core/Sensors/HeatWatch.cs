namespace Noctera.Core.Sensors;

/// <summary>How worried to be. Higher is worse.</summary>
public enum HeatLevel { Fine = 0, Hot = 1, Throttling = 2, Danger = 3 }

/// <summary>One heat note: what's happening, in plain words, and what to do about it.</summary>
public sealed record HeatAlert(string Part, HeatLevel Level, DateTimeOffset At, double? TempC, string Title, string Message, IReadOnlyList<string> Steps);

/// <summary>
/// Watches readings taken in the background and decides when a note is worth sending. It sends one when a part first
/// gets too hot, and again only if things get clearly worse (a higher level, or 3 °C hotter while in danger). After the
/// part has been fine for half an hour, and at least three hours after its last note, it is ready to note again.
/// A level must hold for a few readings in a row, so a single spike never sends a note.
/// </summary>
public sealed class HeatWatch
{
    public const double GpuHotC = 85;      // NVIDIA cards start pulling clocks back from about 83-87 °C
    public const double GpuDangerC = 90;   // close to most cards' limit

    private static readonly TimeSpan CoolOff = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan Rest = TimeSpan.FromHours(3);

    private sealed class PartState
    {
        public HeatLevel Pending;
        public int Streak;
        public HeatLevel Notified;
        public double? NotifiedTemp;
        public DateTimeOffset NotifiedAt;
        public DateTimeOffset? FineSince;
    }

    private readonly Dictionary<string, PartState> _parts = [];

    /// <summary>The most recent note, for the Heat check page.</summary>
    public HeatAlert? Latest { get; private set; }

    /// <summary>Takes one reading; returns a note to send, or null.</summary>
    public HeatAlert? Feed(HeatReading r, DateTimeOffset now)
    {
        HeatAlert? send = null;
        if (r.Gpu is { } g)
        {
            var level = g.TempC >= GpuDangerC ? HeatLevel.Danger
                : g.Limits.HasFlag(GpuLimit.Thermal) && g.UsePercent >= 30 ? HeatLevel.Throttling
                : g.TempC >= GpuHotC ? HeatLevel.Hot
                : HeatLevel.Fine;
            send = Step("gpu", level, g.TempC, now) ?? send;
        }
        if (r.CpuThermalLimit is { } limited)
            send = Step("cpu", limited ? HeatLevel.Throttling : HeatLevel.Fine, null, now) ?? send;
        if (send is not null) Latest = send;
        return send;
    }

    private HeatAlert? Step(string part, HeatLevel level, double? temp, DateTimeOffset now)
    {
        if (!_parts.TryGetValue(part, out var s)) _parts[part] = s = new PartState();

        if (level == HeatLevel.Fine)
        {
            s.Streak = 0;
            s.Pending = HeatLevel.Fine;
            s.FineSince ??= now;
            if (s.Notified > HeatLevel.Fine && now - s.FineSince >= CoolOff && now - s.NotifiedAt >= Rest)
            {
                s.Notified = HeatLevel.Fine;
                s.NotifiedTemp = null;
            }
            return null;
        }

        s.FineSince = null;
        s.Streak = level == s.Pending ? s.Streak + 1 : 1;
        s.Pending = level;
        var needed = level == HeatLevel.Danger ? 2 : 3;
        if (s.Streak < needed) return null;

        var worse = level > s.Notified
                    || level == HeatLevel.Danger && temp is { } t && s.NotifiedTemp is { } before && t >= before + 3;
        if (!worse) return null;

        s.Notified = level;
        s.NotifiedTemp = temp;
        s.NotifiedAt = now;
        return part == "gpu" ? Gpu(level, temp, now) : Cpu(now);
    }

    private static HeatAlert Gpu(HeatLevel level, double? temp, DateTimeOffset at)
    {
        var t = temp is { } c ? $"{c:0} °C" : "very hot";
        var (title, message) = level switch
        {
            HeatLevel.Danger => ($"Your graphics card is at {t}",
                "That's close to its limit. Ease off now: close the game or render, or lower its graphics settings, and let it cool."),
            HeatLevel.Throttling => ("Your graphics card is slowing down from heat",
                $"It reached {t} and is running slower than it can to protect itself, so games and renders take a hit."),
            _ => ($"Your graphics card is running hot ({t})",
                "It hasn't slowed down yet, but it's near the point where it will."),
        };
        return new HeatAlert("graphics card", level, at, temp, title, message,
        [
            "Give the PC room to breathe: keep a few inches clear around its vents, and don't leave it in a closed cabinet.",
            "With the PC off, blow the dust out of the graphics card's fans and the case filters with compressed air.",
            "In games, cap the frame rate at your screen's refresh rate (Focus › Game settings does this) so the card doesn't run flat out for frames you can't see.",
            "If it keeps happening on a clean, well-aired PC, the card's fans or thermal paste may need a technician.",
        ]);
    }

    private static HeatAlert Cpu(DateTimeOffset at) => new("processor", HeatLevel.Throttling, at, null,
        "Your processor is slowing down from heat",
        "Windows reports the processor is being held back to cool down, so everything runs slower than it should.",
        [
            "Keep the PC's vents clear, with a few inches of space around it.",
            "With the PC off, clean the dust out of the processor cooler and the case fans.",
            "Check the processor cooler's fan spins when the PC is on. A laptop works best on a hard, flat surface.",
            "If it keeps happening, the cooler may not be seated well or its thermal paste may be old: a job for a technician.",
        ]);
}
