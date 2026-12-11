namespace Noctera.Core.Visual;

/// <summary>
/// Paints the obsidian marble ground: near-black stone, soft clouding and thin warm veins,
/// darkened towards the edges. Pure maths, so the app ships no image file and the texture
/// can be generated at any size. Output is BGRA, 4 bytes per pixel, fully opaque.
/// </summary>
public static class MarbleGenerator
{
    public sealed record Options
    {
        public int Seed { get; init; } = 14;
        public (byte R, byte G, byte B) Ground { get; init; } = (10, 10, 12);
        public (byte R, byte G, byte B) Vein { get; init; } = (219, 204, 178);
        public double VeinStrength { get; init; } = 0.42;
        /// <summary>Feature size is set for a 1280 px wide window and scales with the width.</summary>
        public double ReferenceWidth { get; init; } = 1280;
    }

    public static byte[] Generate(int width, int height, Options? options = null)
    {
        var o = options ?? new Options();
        var pixels = new byte[width * height * 4];
        var warp = new Perlin(o.Seed);
        var warp2 = new Perlin(o.Seed * 7 + 3);
        var mask = new Perlin(o.Seed * 13 + 5);
        var cloud = new Perlin(o.Seed * 31 + 7);
        var scale = o.ReferenceWidth / width;
        const double angle = -0.42; // veins run from lower left to upper right
        double ca = Math.Cos(angle), sa = Math.Sin(angle);

        Parallel.For(0, height, y =>
        {
            for (var x = 0; x < width; x++)
            {
                double px = x * scale, py = y * scale;
                double r = o.Ground.R, g = o.Ground.G, b = o.Ground.B;

                // Soft clouding in the stone.
                var c = (cloud.Fractal(px * 0.0022, py * 0.0035, 4) + 1) / 2;
                Blend(ref r, ref g, ref b, 120, 120, 132, 0.10 * c * c);

                // Classic marble: stripes along one direction, bent by turbulence, kept only where thin.
                var along = px * ca - py * sa;
                var w = warp.Fractal(px * 0.0021, py * 0.0021, 5);
                var main = Vein(along * 0.0075 + w * 2.4, 26);
                var fade = SmoothStep(-0.35, 0.45, mask.Fractal(px * 0.0015, py * 0.0015, 3));
                Blend(ref r, ref g, ref b, o.Vein.R, o.Vein.G, o.Vein.B, o.VeinStrength * main * fade);

                // Fainter hairline veins in between.
                var w2 = warp2.Fractal(px * 0.004, py * 0.004, 4);
                var fine = Vein(along * 0.022 + w2 * 1.6 + w * 2.4, 90);
                Blend(ref r, ref g, ref b, o.Vein.R, o.Vein.G, o.Vein.B, o.VeinStrength * 0.45 * fine * (0.35 + 0.65 * fade));

                // Vignette: light falls from the upper right.
                var dx = ((double)x / width - 0.7) / 0.9;
                var dy = ((double)y / height - 0.2) / 0.9;
                var d = Math.Min(1, Math.Sqrt(dx * dx + dy * dy));
                Blend(ref r, ref g, ref b, 0, 0, 0, 0.7 * d * d);

                var i = (y * width + x) * 4;
                pixels[i] = (byte)Math.Round(b);
                pixels[i + 1] = (byte)Math.Round(g);
                pixels[i + 2] = (byte)Math.Round(r);
                pixels[i + 3] = 255;
            }
        });
        return pixels;
    }

    /// <summary>1 on the line where the stripe crosses zero, falling off fast: a thin vein.</summary>
    private static double Vein(double phase, double sharpness) =>
        Math.Pow(1 - Math.Abs(Math.Sin(phase)), sharpness);

    private static double SmoothStep(double a, double b, double v)
    {
        var t = Math.Clamp((v - a) / (b - a), 0, 1);
        return t * t * (3 - 2 * t);
    }

    private static void Blend(ref double r, ref double g, ref double b, double tr, double tg, double tb, double a)
    {
        r += (tr - r) * a;
        g += (tg - g) * a;
        b += (tb - b) * a;
    }

    /// <summary>Ken Perlin's improved noise in two dimensions, with a seeded permutation.</summary>
    private sealed class Perlin
    {
        private readonly int[] _p = new int[512];

        public Perlin(int seed)
        {
            var perm = Enumerable.Range(0, 256).ToArray();
            new Random(seed).Shuffle(perm);
            for (var i = 0; i < 512; i++) _p[i] = perm[i & 255];
        }

        public double Fractal(double x, double y, int octaves)
        {
            double sum = 0, amp = 1, norm = 0;
            for (var o = 0; o < octaves; o++)
            {
                sum += amp * Noise(x, y);
                norm += amp;
                x *= 2;
                y *= 2;
                amp /= 2;
            }
            // Perlin noise rarely reaches ±1; stretch so the veins and clouds use the full range.
            return Math.Clamp(sum / norm * 1.6, -1, 1);
        }

        private double Noise(double x, double y)
        {
            var xi = (int)Math.Floor(x) & 255;
            var yi = (int)Math.Floor(y) & 255;
            x -= Math.Floor(x);
            y -= Math.Floor(y);
            double u = Fade(x), v = Fade(y);
            int a = _p[xi] + yi, b = _p[xi + 1] + yi;
            return Lerp(v,
                Lerp(u, Grad(_p[a], x, y), Grad(_p[b], x - 1, y)),
                Lerp(u, Grad(_p[a + 1], x, y - 1), Grad(_p[b + 1], x - 1, y - 1)));
        }

        private static double Fade(double t) => t * t * t * (t * (t * 6 - 15) + 10);
        private static double Lerp(double t, double a, double b) => a + t * (b - a);

        private static double Grad(int hash, double x, double y) => (hash & 7) switch
        {
            0 => x + y, 1 => -x + y, 2 => x - y, 3 => -x - y,
            4 => x, 5 => -x, 6 => y, _ => -y,
        };
    }
}
