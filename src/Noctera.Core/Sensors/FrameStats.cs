using System.Globalization;

namespace Noctera.Core.Sensors;

/// <summary>A game's frame rate over a session, in the terms players use.</summary>
/// <param name="AvgFps">Frames shown per second on average.</param>
/// <param name="LowFps">The "1% low": how low the frame rate dips in the slowest moments (1 frame in 100 is slower than this).</param>
/// <param name="Stutters">Noticeable hitches: a single frame that took far longer than the ones around it.</param>
/// <param name="Seconds">How long frames were measured for, not counting pauses (loading screens, alt-tab).</param>
public sealed record FrameStats(double AvgFps, double LowFps, int Stutters, int Frames, double Seconds)
{
    public double StuttersPerTenMinutes => Seconds <= 0 ? 0 : Stutters / (Seconds / 600);

    public string Smoothness => StuttersPerTenMinutes switch
    {
        < 1 => "Smooth",
        < 6 => "A few hitches",
        _ => "Stuttery",
    };
}

/// <summary>
/// Builds <see cref="FrameStats"/> from frame times as they arrive, without keeping every frame: a 7-hour session at
/// 180 FPS is millions of frames. Frame times go into 0.1 ms buckets, so the 1% low comes from the histogram.
/// </summary>
public sealed class FrameStatsBuilder
{
    private const double BucketMs = 0.1;
    private const double MaxMs = 250;            // longer frames land in the last bucket
    private const double PauseMs = 1000;         // a gap this long is a pause (loading, minimised), not a frame
    private const int Window = 60;

    private readonly int[] _buckets = new int[(int)(MaxMs / BucketMs) + 1];
    private readonly Queue<double> _recent = new();
    private double _recentSum, _sum;
    private int _count, _stutters;

    public int Frames => _count;

    /// <summary>The frame rate right now, from the last 60 frames: what an on-screen counter shows.</summary>
    public double? CurrentFps => _recent.Count >= 10 && _recentSum > 0 ? Math.Round(_recent.Count / (_recentSum / 1000)) : null;

    public void Add(double ms)
    {
        if (double.IsNaN(ms) || ms <= 0 || ms >= PauseMs) return;
        if (_recent.Count >= 20)
        {
            // A stutter is a frame well over twice as slow as the recent ones, and long enough to see:
            // at least one extra 60 Hz frame (16 ms) on top of the usual pace.
            var usual = _recentSum / _recent.Count;
            if (ms > usual * 2.5 && ms > usual + 16) _stutters++;
        }
        _recent.Enqueue(ms); _recentSum += ms;
        if (_recent.Count > Window) _recentSum -= _recent.Dequeue();

        _buckets[Math.Min(_buckets.Length - 1, (int)(ms / BucketMs))]++;
        _sum += ms;
        _count++;
    }

    /// <summary>Null until there are enough frames to say anything (about 10 seconds' worth at 30 FPS).</summary>
    public FrameStats? Build()
    {
        if (_count < 300 || _sum <= 0) return null;
        // 99th percentile frame time: walk the buckets from the slow end until 1% of frames are behind us.
        var slowest = Math.Max(1, _count / 100);
        var seen = 0;
        var p99 = MaxMs;
        for (var i = _buckets.Length - 1; i >= 0; i--)
        {
            seen += _buckets[i];
            if (seen >= slowest) { p99 = (i + 0.5) * BucketMs; break; }
        }
        return new FrameStats(
            Math.Round(_count / (_sum / 1000), 1),
            Math.Round(1000 / p99, 1),
            _stutters,
            _count,
            Math.Round(_sum / 1000, 1));
    }
}

/// <summary>
/// Reads PresentMon's CSV output (one row per frame), keeping one <see cref="FrameStatsBuilder"/> per swap chain:
/// a game can draw to more than one (a launcher overlay, a second window), and the one with the most frames is the game.
/// </summary>
public sealed class PresentMonReader
{
    private int _swapChain = -1, _between = -1, _columns;
    private readonly Dictionary<string, FrameStatsBuilder> _chains = [];

    public bool HasHeader => _between >= 0;

    public void Line(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return;
        var cells = line.Split(',');
        if (_between < 0)
        {
            var names = cells.Select(c => c.Trim()).ToList();
            _between = names.IndexOf("MsBetweenPresents");
            _swapChain = names.IndexOf("SwapChainAddress");
            _columns = names.Count;
            return;
        }
        if (cells.Length < _columns || cells.Length <= _between) return;
        if (!double.TryParse(cells[_between], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)) return;
        var key = _swapChain >= 0 ? cells[_swapChain] : "";
        if (!_chains.TryGetValue(key, out var b)) _chains[key] = b = new FrameStatsBuilder();
        b.Add(ms);
    }

    public FrameStats? Build() => _chains.Values.OrderByDescending(b => b.Frames).FirstOrDefault()?.Build();

    /// <summary>The game's frame rate right now.</summary>
    public double? CurrentFps => _chains.Values.OrderByDescending(b => b.Frames).FirstOrDefault()?.CurrentFps;
}
