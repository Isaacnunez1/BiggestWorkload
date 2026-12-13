namespace Noctera.Core.Network;

/// <summary>A place to measure the delay to: the router, the internet, or a region where game servers run.</summary>
public sealed record PingTarget(string Id, string Name, string Host, int Port, PingKind Kind);

public enum PingKind { Router, Internet, Region }

/// <summary>Round trips to one target, in milliseconds; null for one that got no answer.</summary>
public sealed record PingResult(PingTarget Target, IReadOnlyList<double?> Samples)
{
    private List<double> Answered => Samples.OfType<double>().ToList();
    public bool Reached => Answered.Count > 0;
    /// <summary>The middle value: one slow answer doesn't move it.</summary>
    public double Ping => Median(Answered);
    /// <summary>How much the delay jumps from one answer to the next: what makes a game feel uneven.</summary>
    public double Jitter
    {
        get
        {
            var a = Answered;
            return a.Count < 2 ? 0 : a.Zip(a.Skip(1), (x, y) => Math.Abs(x - y)).Average();
        }
    }
    public double LossPercent => Samples.Count == 0 ? 0 : 100.0 * Samples.Count(s => s is null) / Samples.Count;
    public double Worst => Answered.DefaultIfEmpty().Max();

    public string Verdict => !Reached ? "No answer"
        : Target.Kind == PingKind.Router
            ? Ping <= 5 && Jitter <= 3 && LossPercent == 0 ? "Clean" : Ping <= 15 && LossPercent < 5 ? "Uneven" : "Poor"
            : Ping < 40 ? "Great" : Ping < 80 ? "Good" : Ping < 130 ? "Playable" : "High";

    private static double Median(List<double> v)
    {
        if (v.Count == 0) return 0;
        var s = v.OrderBy(x => x).ToList();
        return s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }
}

/// <summary>Where the delay comes from, from the router outwards, in plain words.</summary>
public static class PingDiagnosis
{
    public static (string Title, string Text) Of(IReadOnlyList<PingResult> results, bool onWifi)
    {
        var router = results.FirstOrDefault(r => r.Target.Kind == PingKind.Router);
        var internet = results.Where(r => r.Target.Kind == PingKind.Internet && r.Reached).OrderBy(r => r.Ping).FirstOrDefault();
        var regions = results.Where(r => r.Target.Kind == PingKind.Region && r.Reached).OrderBy(r => r.Ping).ToList();

        if (internet is null && regions.Count == 0)
            return ("No internet connection", "Nothing outside this PC answered. Check the cable or Wi-Fi, then restart the router if it persists.");

        if (router is { Reached: true } && (router.Ping > 15 || router.Jitter > 8 || router.LossPercent >= 5))
            return onWifi
                ? ("Your Wi-Fi is the weak link", $"Even the router, a few meters away, takes {router.Ping:0} ms and jumps by {router.Jitter:0} ms. That unevenness reaches every game. The Wi-Fi tab shows why and what helps; a network cable fixes it outright.")
                : ("The link to your router is uneven", $"The router takes {router.Ping:0} ms and jumps by {router.Jitter:0} ms, which a cable normally never does. Try another cable or port on the router.");

        var lossy = internet is { LossPercent: >= 5 } ? internet : null;
        if (lossy is not null)
            return ("Your connection is dropping packets", $"{lossy.LossPercent:0}% of messages to the internet got no answer, while your router answered every time. That's on your internet provider's side: restart the router, and if it persists, tell the provider.");

        if (internet is { } net && (net.Ping > 60 || net.Jitter > 15))
            return ("Your internet connection is slow to answer", $"The internet takes {net.Ping:0} ms before any game server is involved{(net.Jitter > 15 ? $", and jumps by {net.Jitter:0} ms" : "")}. If someone is streaming or downloading at home, that is the usual cause; otherwise it's the provider.");

        if (regions.Count > 0)
        {
            var best = regions[0];
            return best.Ping < 80
                ? ("Your connection is ready for online games", $"Steady all the way to the router and the internet. The closest game region is {best.Target.Name} at {best.Ping:0} ms: pick it in games that let you choose.")
                : ("The distance is the delay", $"Your connection itself is fine, but the closest game region, {best.Target.Name}, is {best.Ping:0} ms away. Pick it in games that let you choose; nothing on this PC can shorten the distance.");
        }
        return ("Your connection is steady", "The router and the internet answered quickly and evenly.");
    }

    /// <summary>
    /// Regions where most online games run their servers. Most game servers don't answer pings, so the delay is timed as a
    /// connection to the cloud region's own endpoint (the same way cloudping and similar tests do).
    /// </summary>
    public static IReadOnlyList<PingTarget> Regions { get; } =
    [
        new("us-east", "US East (Virginia)", "dynamodb.us-east-1.amazonaws.com", 443, PingKind.Region),
        new("us-central", "US Central (Ohio)", "dynamodb.us-east-2.amazonaws.com", 443, PingKind.Region),
        new("us-west", "US West (Oregon)", "dynamodb.us-west-2.amazonaws.com", 443, PingKind.Region),
        new("mexico", "Mexico", "dynamodb.mx-central-1.amazonaws.com", 443, PingKind.Region),
        new("brazil", "Brazil (São Paulo)", "dynamodb.sa-east-1.amazonaws.com", 443, PingKind.Region),
        new("eu-west", "Europe West (Ireland)", "dynamodb.eu-west-1.amazonaws.com", 443, PingKind.Region),
        new("eu-central", "Europe Central (Frankfurt)", "dynamodb.eu-central-1.amazonaws.com", 443, PingKind.Region),
        new("asia", "Asia (Tokyo)", "dynamodb.ap-northeast-1.amazonaws.com", 443, PingKind.Region),
        new("oceania", "Oceania (Sydney)", "dynamodb.ap-southeast-2.amazonaws.com", 443, PingKind.Region),
    ];

    public static IReadOnlyList<PingTarget> Internet { get; } =
    [
        new("cloudflare", "Internet (Cloudflare)", "1.1.1.1", 443, PingKind.Internet),
        new("google", "Internet (Google)", "8.8.8.8", 443, PingKind.Internet),
    ];
}
