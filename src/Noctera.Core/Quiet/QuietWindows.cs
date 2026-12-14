using System.Text.Json;
using Noctera.Core.Doctor;
using Noctera.Core.Restore;

namespace Noctera.Core.Quiet;

/// <summary>One DWORD under HKEY_CURRENT_USER.</summary>
public sealed record RegValue(string Key, string Name, int Quiet);

/// <summary>One switch on the Quiet Windows page: the ads, nags or background work it turns off.</summary>
public sealed record QuietTweak(string Id, string Title, string Description, IReadOnlyList<RegValue> Values, string? IfRefused = null);

/// <summary>The current user's registry; every Quiet Windows setting is per user, so no administrator prompt.</summary>
public interface IUserRegistry
{
    int? Read(string key, string name);
    /// <summary>Throws <see cref="UnauthorizedAccessException"/> where Windows protects the value.</summary>
    void Write(string key, string name, int value);
    void Delete(string key, string name);
}

public static class QuietCatalog
{
    private const string Cdm = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";
    private const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";

    public static readonly IReadOnlyList<QuietTweak> All =
    [
        new("start-ads", "Ads and suggestions in Start",
            "Apps Windows wants you to install, and \"recommended\" items in the Start menu.",
            [new(Cdm, "SystemPaneSuggestionsEnabled", 0), new(Cdm, "SubscribedContent-338388Enabled", 0), new(Advanced, "Start_IrisRecommendations", 0)]),
        new("bing", "Web results in Start search",
            "Searching Start looks only on this PC: no Bing results, and quicker.",
            [new(@"Software\Policies\Microsoft\Windows\Explorer", "DisableSearchBoxSuggestions", 1), new(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0)]),
        new("tips", "Tips and \"finish setting up\" nags",
            "The pop-ups about getting more out of Windows, and tips after updates.",
            [new(Cdm, "SoftLandingEnabled", 0), new(Cdm, "SubscribedContent-338389Enabled", 0), new(Cdm, "SubscribedContent-310093Enabled", 0),
             new(@"Software\Microsoft\Windows\CurrentVersion\UserProfileEngagement", "ScoobeSystemSettingEnabled", 0)]),
        new("lock-screen", "Ads on the lock screen",
            "Fun facts and promotions over your lock screen picture.",
            [new(Cdm, "RotatingLockScreenOverlayEnabled", 0), new(Cdm, "SubscribedContent-338387Enabled", 0)]),
        new("settings-ads", "Suggestions in Settings",
            "Offers and suggested content inside the Settings app.",
            [new(Cdm, "SubscribedContent-338393Enabled", 0), new(Cdm, "SubscribedContent-353694Enabled", 0), new(Cdm, "SubscribedContent-353696Enabled", 0)]),
        new("explorer-ads", "Ads in File Explorer",
            "OneDrive and Microsoft 365 offers at the top of File Explorer.",
            [new(Advanced, "ShowSyncProviderNotifications", 0)]),
        new("ad-id", "Advertising ID",
            "Stops apps using an ID to show you ads based on what you do.",
            [new(@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0),
             new(@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0)]),
        new("copilot", "Copilot on the taskbar",
            "Hides the Copilot button. You can still open Copilot from Start.",
            [new(Advanced, "ShowCopilotButton", 0)]),
        new("widgets", "Widgets and news on the taskbar",
            "Hides the weather and news button that opens the Widgets board.",
            [new(Advanced, "TaskbarDa", 0)],
            IfRefused: "Windows doesn't let apps change this one. Right-click the taskbar › Taskbar settings › turn off Widgets."),
        new("game-dvr", "Background game recording",
            "Xbox Game Bar quietly records gameplay to keep the last moments. Off frees some performance; clips won't record until it's back on.",
            [new(@"System\GameConfigStore", "GameDVR_Enabled", 0), new(@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0)]),
    ];

    public static QuietTweak? Find(string id) => All.FirstOrDefault(t => t.Id == id);
}

/// <summary>Turns each tweak on and off, saving what it replaced so it can be put back exactly.</summary>
public sealed class QuietWindows(IUserRegistry registry)
{
    public const string ActionName = "quiet-windows";

    public bool IsQuiet(QuietTweak t) => t.Values.All(v => registry.Read(v.Key, v.Name) == v.Quiet);

    /// <summary>Makes the change and returns the restore point to save.</summary>
    public RestorePoint Apply(QuietTweak t)
    {
        var before = t.Values.Select(v => new Saved(v.Key, v.Name, registry.Read(v.Key, v.Name))).ToList();
        var written = new List<Saved>();
        try
        {
            foreach (var v in t.Values)
            {
                registry.Write(v.Key, v.Name, v.Quiet);
                written.Add(before.First(b => b.Key == v.Key && b.Name == v.Name));
            }
        }
        catch (UnauthorizedAccessException)
        {
            Restore(written); // all or nothing
            throw;
        }
        return new RestorePoint
        {
            Action = ActionName,
            Title = "Quiet Windows: " + t.Title,
            Change = "Turned off",
            Previous = new Dictionary<string, string> { ["id"] = t.Id, ["values"] = JsonSerializer.Serialize(before) },
        };
    }

    public void Undo(RestorePoint point)
    {
        var saved = JsonSerializer.Deserialize<List<Saved>>(point.Previous["values"]) ?? [];
        Restore(saved);
    }

    /// <summary>Back to how Windows comes, for a tweak with no restore point left.</summary>
    public void Reset(QuietTweak t)
    {
        foreach (var v in t.Values) registry.Delete(v.Key, v.Name);
    }

    private void Restore(IEnumerable<Saved> values)
    {
        foreach (var s in values)
        {
            if (s.Value is { } n) registry.Write(s.Key, s.Name, n);
            else registry.Delete(s.Key, s.Name);
        }
    }

    public sealed record Saved(string Key, string Name, int? Value);
}

/// <summary>Undo for Quiet Windows changes, from Tune-up › History › Undo changes.</summary>
public sealed class QuietWindowsFix(QuietWindows quiet) : IFixHandler
{
    public string Action => QuietWindows.ActionName;

    public Task<RestorePoint> ApplyAsync(Finding finding, CancellationToken ct = default) =>
        throw new NotSupportedException("Quiet Windows is changed from its own page.");

    public Task UndoAsync(RestorePoint point, CancellationToken ct = default)
    {
        quiet.Undo(point);
        return Task.CompletedTask;
    }
}

/// <summary>A registry in memory, for demo mode and tests.</summary>
public sealed class MemoryRegistry : IUserRegistry
{
    private readonly Dictionary<string, int> _values = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Protected { get; } = new(StringComparer.OrdinalIgnoreCase);

    public int? Read(string key, string name) => _values.TryGetValue(key + "\\" + name, out var v) ? v : null;

    public void Write(string key, string name, int value)
    {
        if (Protected.Contains(name)) throw new UnauthorizedAccessException(name);
        _values[key + "\\" + name] = value;
    }

    public void Delete(string key, string name) => _values.Remove(key + "\\" + name);
}
