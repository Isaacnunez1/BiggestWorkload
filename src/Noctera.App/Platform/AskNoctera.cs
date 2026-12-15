using System.Net.Http;
using System.Net.Http.Json;
using Noctera.Core.Ask;

namespace Noctera.App.Platform;

/// <summary>Where the Ask Noctera server lives. Empty until it is deployed (see server/ask-noctera/README.md).</summary>
internal static class AskServer
{
    public const string Address = "";
}

/// <summary>
/// Asks the Ask Noctera server. The server holds the AI key and the daily limits; the app sends only the question, a
/// short summary of the PC and a random install id.
/// </summary>
public sealed class HttpAskNoctera : IAskNoctera
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(100) };

    public bool IsReady => AskServer.Address.Length > 0;

    public async Task<AskAnswer> AskAsync(AskQuestion q, CancellationToken ct = default)
    {
        if (!IsReady) return new(AskOutcome.NotReady, AskAnswer.NotReadyText);
        var body = new
        {
            tool = q.Tool, install = q.Install, lang = q.Lang, question = q.Question, context = q.Context,
            history = q.History.Select(t => new { q = t.Q, a = t.A }),
        };
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, AskServer.Address.TrimEnd('/') + "/v1/ask") { Content = JsonContent.Create(body) };
            request.Headers.UserAgent.ParseAdd($"Afina/{AppInfo.Version}");
            using var response = await Http.SendAsync(request, ct);
            return AskAnswer.FromServer((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            return new(AskOutcome.Offline, AskAnswer.OfflineText);
        }
    }
}

/// <summary>Demo mode: answers from a few written examples, so the page can be seen and tested without the server.</summary>
public sealed class DemoAskNoctera : IAskNoctera
{
    private int _left = 10;
    public bool IsReady => true;

    public async Task<AskAnswer> AskAsync(AskQuestion q, CancellationToken ct = default)
    {
        await Task.Delay(900, ct);
        var es = q.Lang == "es";
        var text = q.Question.ToLowerInvariant();
        string answer;
        if (text.Contains("crash") || text.Contains("choque") || text.Contains("cierr"))
            answer = es
                ? "Tus fallos de los últimos 30 días apuntan sobre todo al driver de gráficos: tres reinicios de gráficos y un pantallazo azul que lo nombra.\n\n1. Abre Controladores e instala el driver más reciente.\n2. Si sigue pasando, mira Control de calor: un GPU demasiado caliente también reinicia el driver.\n3. Guarda tus archivos importantes por si acaso."
                : "Most of your crashes in the last 30 days point to the graphics driver: three graphics resets and a blue screen that names it.\n\n1. Open Drivers and install the newest driver.\n2. If it keeps happening, check Heat check: a GPU that runs too hot also resets the driver.\n3. Back up important files, just in case.";
        else if (text.Contains("safe") || text.Contains("virus") || text.Contains("segur"))
            answer = es
                ? "Sí, por lo que veo: Microsoft Defender está protegiendo este PC y sus definiciones están al día. Defender paró una amenaza este mes. Hay un programa nuevo al inicio; ábrelo en Guardián para ver si lo reconoces."
                : "Yes, from what I can see: Microsoft Defender is protecting this PC and its definitions are up to date. It stopped one threat this month. One program added itself to start-up; open Guardian to see whether you recognize it.";
        else
            answer = es
                ? "Tu PC tiene una nota C. Lo que más pesa: varias apps que arrancan con Windows y archivos temporales.\n\n1. Abre Revisión y pulsa Arreglar todo.\n2. Luego mira Apps de inicio y apaga lo que no necesitas al encender.\n\nCon eso debería arrancar y responder más rápido."
                : "Your PC has a C grade. What weighs most: several apps that start with Windows, and junk files.\n\n1. Open Checkup and click Fix everything.\n2. Then look at Start-up apps and turn off what you don't need at power-on.\n\nThat should make it start and respond faster.";
        return new(AskOutcome.Answered, answer, --_left);
    }
}

/// <summary>The opt-in stats on the same server: frame rates of similar PCs, and weekly usage counts.</summary>
public sealed class HttpNocteraStats : Noctera.Core.Stats.INocteraStats
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    public bool IsReady => AskServer.Address.Length > 0;

    private static async Task<string?> PostAsync(string path, object body, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, AskServer.Address.TrimEnd('/') + path) { Content = JsonContent.Create(body) };
        request.Headers.UserAgent.ParseAdd($"Afina/{AppInfo.Version}");
        using var response = await Http.SendAsync(request, ct);
        return response.IsSuccessStatusCode ? await response.Content.ReadAsStringAsync(ct) : null;
    }

    public async Task<Noctera.Core.Stats.SimilarPcs?> ShareFpsAsync(Noctera.Core.Stats.FpsShare s, CancellationToken ct = default)
    {
        if (!IsReady) return null;
        try
        {
            var json = await PostAsync("/v1/fps", new { install = s.Install, game = s.Game, gpu = s.Gpu, resolution = s.Resolution, avg = s.Avg, low = s.Low }, ct);
            return json is null ? null : Noctera.Core.Stats.SimilarCompare.Parse(json);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
    }

    public async Task<bool> SendUsageAsync(Noctera.Core.Stats.UsageWeek w, CancellationToken ct = default)
    {
        if (!IsReady) return false;
        try { return await PostAsync("/v1/usage", new { install = w.Install, days = w.Days, pages = w.Pages, version = w.Version }, ct) is not null; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
}

/// <summary>Demo mode: other PCs a little behind this one, so the card and report can be seen without the server.</summary>
public sealed class DemoNocteraStats : Noctera.Core.Stats.INocteraStats
{
    public bool IsReady => true;
    public Task<Noctera.Core.Stats.SimilarPcs?> ShareFpsAsync(Noctera.Core.Stats.FpsShare s, CancellationToken ct = default) =>
        Task.FromResult<Noctera.Core.Stats.SimilarPcs?>(new(37, Math.Round(s.Avg * 0.9), Math.Round(s.Low * 0.85)));
    public Task<bool> SendUsageAsync(Noctera.Core.Stats.UsageWeek w, CancellationToken ct = default) => Task.FromResult(true);
}
