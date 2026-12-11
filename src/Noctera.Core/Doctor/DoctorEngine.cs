using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using Noctera.Core.Hardware;

namespace Noctera.Core.Doctor;

public sealed record Finding
{
    public required string RuleId { get; init; }
    /// <summary>Which item it is about: "system", a drive letter or a display device name.</summary>
    public required string Subject { get; init; }
    public required Impact Impact { get; init; }
    public required string Title { get; init; }
    public required string Explanation { get; init; }
    public required Fix Fix { get; init; }
    /// <summary>The facts the rule saw, so a fix handler knows what to change.</summary>
    public required IReadOnlyDictionary<string, object?> Facts { get; init; }
}

/// <summary>Runs every rule against a hardware profile. "If this hardware, then these findings."</summary>
public sealed partial class DoctorEngine(RuleSet rules)
{
    public IReadOnlyList<Finding> Examine(HardwareProfile profile, DateTime? today = null)
    {
        var day = today ?? DateTime.Today;
        var findings = new List<Finding>();
        foreach (var rule in rules.Rules)
        {
            foreach (var scope in Facts.Scopes(rule.Scope, profile, day))
            {
                if (!rule.When.All(c => Holds(c, scope.Values))) continue;
                findings.Add(new Finding
                {
                    RuleId = rule.Id,
                    Subject = scope.Key,
                    Impact = rule.Impact,
                    Title = Capitalise(Fill(rule.Title, scope.Values)),
                    Explanation = Fill(rule.Explanation, scope.Values),
                    Fix = rule.Fix,
                    Facts = scope.Values,
                });
            }
        }
        // Greatest gains first; within the same impact, keep the rule file's order.
        return findings.OrderByDescending(f => f.Impact).ToList();
    }

    public static bool Holds(Condition c, IReadOnlyDictionary<string, object?> facts)
    {
        facts.TryGetValue(c.Fact, out var left);
        if (c.Op == "exists") return left is not null && left is not "";
        if (left is null) return false; // Unknown facts never trigger a finding.

        object? right;
        if (c.OtherFact is not null)
        {
            if (!facts.TryGetValue(c.OtherFact, out right) || right is null) return false;
        }
        else
        {
            right = c.Value is { } v ? FromJson(v) : null;
        }

        return c.Op switch
        {
            "eq" => AreEqual(left, right),
            "ne" => !AreEqual(left, right),
            "lt" => Compare(left, right) is < 0,
            "lte" => Compare(left, right) is <= 0,
            "gt" => Compare(left, right) is > 0,
            "gte" => Compare(left, right) is >= 0,
            "in" => right is object[] list && list.Any(item => AreEqual(left, item)),
            "contains" => left is string s && right is string t && s.Contains(t, StringComparison.OrdinalIgnoreCase),
            _ => throw new InvalidDataException($"Unknown operator '{c.Op}' in a rule condition."),
        };
    }

    private static object? FromJson(JsonElement e) => e.ValueKind switch
    {
        JsonValueKind.Number => e.GetDouble(),
        JsonValueKind.String => e.GetString(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        JsonValueKind.Array => e.EnumerateArray().Select(FromJson).ToArray(),
        _ => null,
    };

    private static bool AreEqual(object? a, object? b) => (a, b) switch
    {
        (double x, double y) => Math.Abs(x - y) < 1e-9,
        (string x, string y) => string.Equals(x, y, StringComparison.OrdinalIgnoreCase),
        _ => Equals(a, b),
    };

    /// <summary>Null when the two values cannot be ordered, which makes the condition false.</summary>
    private static int? Compare(object? a, object? b) =>
        a is double x && b is double y ? x.CompareTo(y) : null;

    /// <summary>Replaces {fact.name} with the fact's value, formatted for people.</summary>
    public static string Fill(string template, IReadOnlyDictionary<string, object?> facts) =>
        Placeholder().Replace(template, m =>
            facts.TryGetValue(m.Groups[1].Value, out var v) ? Format(v) : m.Value);

    private static string Format(object? v) => v switch
    {
        double d when d == Math.Floor(d) => d.ToString("0", CultureInfo.InvariantCulture),
        double d => d.ToString("0.#", CultureInfo.InvariantCulture),
        null => "",
        _ => v.ToString() ?? "",
    };

    private static string Capitalise(string s) =>
        s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    [GeneratedRegex(@"\{([a-zA-Z0-9_.]+)\}")]
    private static partial Regex Placeholder();
}
