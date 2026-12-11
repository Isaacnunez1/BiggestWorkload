using System.Text.Json;
using System.Text.Json.Serialization;

namespace Noctera.Core.Doctor;

public enum Impact { Minor = 0, Moderate = 1, Major = 2 }

/// <summary>What the fix button does.</summary>
public enum FixKind
{
    /// <summary>Noctera explains the steps; the user makes the change (e.g. anything in the BIOS).</summary>
    Guide,
    /// <summary>Noctera makes the change itself, after saving a restore point.</summary>
    Automatic,
    /// <summary>Noctera opens the right page or tool (e.g. the GPU vendor's driver download).</summary>
    Open,
    /// <summary>Noctera shows what it found and the user picks what goes.</summary>
    Review,
}

public sealed record RuleSet
{
    public int Version { get; init; }
    public IReadOnlyList<Rule> Rules { get; init; } = [];

    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static RuleSet Parse(string json) =>
        JsonSerializer.Deserialize<RuleSet>(json, Json) ?? throw new InvalidDataException("Empty rule file.");

    /// <summary>The rules that ship inside the app.</summary>
    public static RuleSet BuiltIn()
    {
        using var stream = typeof(RuleSet).Assembly.GetManifestResourceStream("Noctera.Core.Doctor.rules.json")
            ?? throw new InvalidOperationException("Built-in rules are missing from the build.");
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }
}

public sealed record Rule
{
    public required string Id { get; init; }
    /// <summary>"system", "display" or "drive": what one finding is about.</summary>
    public string Scope { get; init; } = "system";
    public Impact Impact { get; init; } = Impact.Moderate;
    /// <summary>All conditions must hold.</summary>
    public IReadOnlyList<Condition> When { get; init; } = [];
    /// <summary>Title and explanation may name facts in braces, e.g. {display.maxHz}.</summary>
    public required string Title { get; init; }
    public required string Explanation { get; init; }
    public required Fix Fix { get; init; }
}

public sealed record Condition
{
    public required string Fact { get; init; }
    public required string Op { get; init; }
    /// <summary>A literal to compare with. Leave out when comparing with another fact.</summary>
    public JsonElement? Value { get; init; }
    /// <summary>Another fact to compare with, e.g. display.currentHz lt display.maxHz.</summary>
    public string? OtherFact { get; init; }
}

public sealed record Fix
{
    public FixKind Kind { get; init; }
    public required string Label { get; init; }
    /// <summary>Which handler applies it (Automatic), which guide to show (Guide), or what to open (Open).</summary>
    public string Action { get; init; } = "";
}
