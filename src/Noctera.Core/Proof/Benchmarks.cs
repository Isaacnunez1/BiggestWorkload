using System.Diagnostics;
using Noctera.Core.Visual;

namespace Noctera.Core.Proof;

/// <summary>Short, repeatable tests that run inside Noctera and change nothing on the PC.</summary>
public static class Benchmarks
{
    /// <summary>Renders a 4K marble image on all cores. Returns the best time of <paramref name="runs"/>, in seconds.</summary>
    public static double CpuRender(int runs = 3, int width = 3840, int height = 2160, CancellationToken ct = default)
    {
        MarbleGenerator.Generate(640, 360); // warm-up: lets the processor boost and the code get compiled
        var best = double.MaxValue;
        for (var i = 0; i < runs; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            MarbleGenerator.Generate(width, height);
            best = Math.Min(best, sw.Elapsed.TotalSeconds);
        }
        return best;
    }

    /// <summary>Copies a large block of memory on all cores. Returns the best speed of <paramref name="runs"/>, in GB/s.</summary>
    public static double MemoryCopy(int runs = 5, int megabytes = 512, CancellationToken ct = default)
    {
        var size = megabytes * 1024L * 1024L;
        var from = GC.AllocateUninitializedArray<byte>((int)size);
        var to = GC.AllocateUninitializedArray<byte>((int)size);
        Array.Fill(from, (byte)7);
        Array.Fill(to, (byte)0); // touch every page first so the test measures copying, not allocation

        var parts = Math.Max(1, Environment.ProcessorCount);
        var chunk = size / parts;
        var best = 0.0;
        for (var i = 0; i < runs; i++)
        {
            ct.ThrowIfCancellationRequested();
            var sw = Stopwatch.StartNew();
            Parallel.For(0, parts, p =>
            {
                var start = p * chunk;
                var length = p == parts - 1 ? size - start : chunk;
                from.AsSpan((int)start, (int)length).CopyTo(to.AsSpan((int)start, (int)length));
            });
            // Each byte is read once and written once.
            best = Math.Max(best, 2.0 * size / sw.Elapsed.TotalSeconds / 1e9);
        }
        return best;
    }
}
