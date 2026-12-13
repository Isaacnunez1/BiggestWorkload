using System.Net.Http;
using Noctera.Core.Suggestions;

namespace Noctera.App.Platform;

/// <summary>
/// Sends a suggestion to the Noctera owner's private Google Form. Its answers are only visible to the form's owner,
/// and a form takes submissions without any password or key in the app. Until a form is set below, suggestions
/// wait in the outbox and go out after the update that sets it.
/// </summary>
public sealed class GoogleFormSender : ISuggestionSender
{
    // From the form's "Get pre-filled link": .../forms/d/e/<FormId>/viewform?entry.<n>=...
    private const string FormId = "1FAIpQLSeSiXWkDsYDBjO4kTcQ6lMXz2gInlYT75LawsINszX8GsLRWA";
    private const string KindEntry = "";
    private const string TextEntry = "1055914058";
    private const string ContactEntry = "";
    private const string VersionEntry = "";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(20) };

    public bool IsReady => FormId.Length > 0 && TextEntry.Length > 0;

    public async Task<bool> SendAsync(Suggestion s, CancellationToken ct = default)
    {
        if (!IsReady) return false;
        // The form has one question; what kind it is, who wrote it and the version go in the same answer.
        var text = $"[{s.KindText}]\n\n{s.Text}\n\n";
        if (ContactEntry.Length == 0 && !string.IsNullOrWhiteSpace(s.Contact)) text += $"Contact: {s.Contact}\n";
        text += $"Noctera {s.Version} · {s.At:d MMM yyyy HH:mm}";
        var fields = new Dictionary<string, string> { [$"entry.{TextEntry}"] = text };
        if (KindEntry.Length > 0) fields[$"entry.{KindEntry}"] = s.KindText;
        if (ContactEntry.Length > 0 && !string.IsNullOrWhiteSpace(s.Contact)) fields[$"entry.{ContactEntry}"] = s.Contact!;
        if (VersionEntry.Length > 0) fields[$"entry.{VersionEntry}"] = s.Version;
        try
        {
            using var response = await Http.PostAsync($"https://docs.google.com/forms/d/e/{FormId}/formResponse", new FormUrlEncodedContent(fields), ct);
            return response.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }
}

/// <summary>Demo mode: pretends to send.</summary>
public sealed class DemoSuggestionSender : ISuggestionSender
{
    public bool IsReady => true;
    public async Task<bool> SendAsync(Suggestion s, CancellationToken ct = default) { await Task.Delay(600, ct); return true; }
}
