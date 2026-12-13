using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Noctera.Core.Localization;

/// <summary>
/// Shows Noctera in Spanish. The app is written in English; every piece of text on screen is looked up in
/// the Spanish dictionary (Noctera.App/Localization/es.json) as it appears, including text that changes while the app runs. Sentences with
/// numbers or names in them match as patterns: "{0} files" in the dictionary covers "12 files".
/// Anything not in the dictionary stays in English.
/// </summary>
public static class Translator
{
    public const string English = "en";
    public const string Spanish = "es";

    private sealed record Pattern(Regex Regex, string[] Tokens, string Template);

    private static readonly Dictionary<string, string> Exact = new(StringComparer.Ordinal);
    private static readonly Dictionary<string, string[]> RunPairs = new(StringComparer.Ordinal);
    private static readonly List<Pattern> Patterns = [];
    private static readonly ConcurrentDictionary<string, string> Cache = new(StringComparer.Ordinal);
    private static readonly Regex Token = new(@"\{[^{}]+\}", RegexOptions.Compiled);
    private static readonly Regex NumberedStep = new(@"^(\d+\.\s+)(\S.*)$", RegexOptions.Compiled | RegexOptions.Singleline);
    private static bool _loaded;

    public static string Language { get; private set; } = English;
    public static bool IsSpanish => Language == Spanish;

    /// <summary>Raised on the UI thread after the language changes.</summary>
    public static event Action? Changed;

    private static Func<string?>? _source;

    /// <summary>Where the Spanish dictionary comes from; read the first time Spanish is chosen.</summary>
    public static void UseDictionary(Func<string?> json) => _source = json;

    public static void SetLanguage(string? language)
    {
        var next = language == Spanish ? Spanish : English;
        if (next == Spanish) Load();
        if (next == Language) return;
        Language = next;
        Cache.Clear();
        Changed?.Invoke();
    }

    /// <summary>The text in the current language: unchanged in English, or when there is no translation.</summary>
    public static string T(string? text)
    {
        if (text is null) return "";
        if (!IsSpanish || text.Length == 0) return text;
        if (Cache.TryGetValue(text, out var hit)) return hit;
        var result = Translate(text, 0);
        if (Cache.Count > 5000) Cache.Clear(); // live readings make endless variations
        Cache[text] = result;
        return result;
    }

    /// <summary>Two-part headings ("Clean" + italic "up") are translated as a pair, as the words change places.</summary>
    public static string[]? Pair(IReadOnlyList<string> parts)
    {
        if (!IsSpanish || parts.Count < 2) return null;
        return RunPairs.TryGetValue(string.Join("|", parts), out var p) && p.Length == parts.Count ? p : null;
    }

    private static string Translate(string text, int depth, bool whole = false)
    {
        int start = 0, end = text.Length;
        while (start < end && char.IsWhiteSpace(text[start])) start++;
        while (end > start && char.IsWhiteSpace(text[end - 1])) end--;
        if (start == end) return text;
        var core = text[start..end];
        var done = Core(core, depth, whole);
        return done is null ? text : string.Concat(text.AsSpan(0, start), done, text.AsSpan(end));
    }

    /// <param name="whole">Only a translation of the whole text counts, not one put together from its sentences.</param>
    private static string? Core(string text, int depth, bool whole = false)
    {
        if (Exact.TryGetValue(text, out var exact)) return exact;
        if (depth > 2) return null;

        // Numbered steps ("1.  Do this"): the number stays, the words are translated.
        var numbered = NumberedStep.Match(text);
        if (numbered.Success)
        {
            var rest = Translate(numbered.Groups[2].Value, depth + 1);
            return rest == numbered.Groups[2].Value ? null : numbered.Groups[1].Value + rest;
        }

        foreach (var p in Patterns)
        {
            var m = p.Regex.Match(text);
            if (!m.Success) continue;
            // A blank is part of one sentence: "…usually {0}." mustn't swallow the sentences after it.
            if (!p.Regex.ToString().Contains(@"\.\ ") && Enumerable.Range(0, p.Tokens.Length).Any(i => SentenceBreak.IsMatch(m.Groups["t" + i].Value))) continue;
            var result = p.Template;
            for (var i = 0; i < p.Tokens.Length; i++)
                result = result.Replace(p.Tokens[i], Dates(Translate(m.Groups["t" + i].Value, depth + 1)));
            return result;
        }

        // Lines and "a · b" pieces put together in code: translate each piece.
        foreach (var sep in new[] { "\n", "  ·  ", " · " })
        {
            if (!text.Contains(sep)) continue;
            var pieces = text.Split(sep);
            var changed = false;
            for (var i = 0; i < pieces.Length; i++)
            {
                var t = Translate(pieces[i], depth + 1);
                changed |= t != pieces[i];
                pieces[i] = t;
            }
            return changed ? string.Join(sep, pieces) : null;
        }

        if (whole) return null;

        // Sentences put together in code ("Off. Clean up leaves it alone. It holds 2 GB right now."): each on its own.
        // Each part is the longest run of sentences that has a translation.
        var sentences = SentenceBreak.Split(text);
        if (sentences.Length > 1)
        {
            var parts = new List<string>();
            var changed = false;
            for (var i = 0; i < sentences.Length;)
            {
                var n = sentences.Length - i;
                if (i == 0) n--; // the whole text has already been tried
                for (; n > 1; n--)
                {
                    var run = string.Join(" ", sentences, i, n);
                    var t = Translate(run, depth + 1, whole: true);
                    if (t != run) { parts.Add(t); changed = true; break; }
                }
                if (n <= 1)
                {
                    var t = Translate(sentences[i], depth + 1);
                    changed |= t != sentences[i];
                    parts.Add(t);
                    n = 1;
                }
                i += n;
            }
            if (changed) return string.Join(" ", parts);
        }

        // A date on its own ("13 December 2026").
        var date = Dates(text);
        return date == text ? null : date;
    }

    private static readonly Regex SentenceBreak = new(@"(?<=[.!?]) (?=[A-Z])", RegexOptions.Compiled);

    private static readonly Dictionary<string, string> DateWords = new(StringComparer.Ordinal)
    {
        ["January"] = "enero", ["February"] = "febrero", ["March"] = "marzo", ["April"] = "abril", ["May"] = "mayo",
        ["June"] = "junio", ["July"] = "julio", ["August"] = "agosto", ["September"] = "septiembre",
        ["October"] = "octubre", ["November"] = "noviembre", ["December"] = "diciembre",
        ["Jan"] = "ene", ["Feb"] = "feb", ["Mar"] = "mar", ["Apr"] = "abr", ["Jun"] = "jun", ["Jul"] = "jul",
        ["Aug"] = "ago", ["Sep"] = "sept", ["Oct"] = "oct", ["Nov"] = "nov", ["Dec"] = "dic",
        ["Monday"] = "lunes", ["Tuesday"] = "martes", ["Wednesday"] = "miércoles", ["Thursday"] = "jueves",
        ["Friday"] = "viernes", ["Saturday"] = "sábado", ["Sunday"] = "domingo",
        ["Mon"] = "lun", ["Tue"] = "mar", ["Wed"] = "mié", ["Thu"] = "jue", ["Fri"] = "vie", ["Sat"] = "sáb", ["Sun"] = "dom",
    };
    private static readonly Regex DateWord = new(@"\b(" + string.Join("|", DateWords.Keys.OrderByDescending(k => k.Length)) + @")\b", RegexOptions.Compiled);

    /// <summary>Month and day names inside dates the app formats in English.</summary>
    private static string Dates(string value) =>
        value.Length > 0 && char.IsDigit(value[0]) || value.Length > 3 && DateWords.ContainsKey(value.Split(' ')[0])
            ? DateWord.Replace(LongDate.Replace(value, m => $"{m.Groups[1].Value} de {DateWords[m.Groups[2].Value]}{(m.Groups[3].Success ? " de " + m.Groups[3].Value : "")}"),
                m => DateWords[m.Value])
            : value;

    /// <summary>"13 December 2026" reads "13 de diciembre de 2026" in Spanish.</summary>
    private static readonly Regex LongDate = new(
        @"\b(\d{1,2}) (January|February|March|April|May|June|July|August|September|October|November|December)(?: (\d{4}))?\b", RegexOptions.Compiled);

    private static void Load()
    {
        if (_loaded) return;
        _loaded = true;
        if (_source?.Invoke() is not { } json) return;
        using var doc = JsonDocument.Parse(json);
        foreach (var e in doc.RootElement.GetProperty("strings").EnumerateObject())
        {
            var en = e.Name;
            var es = e.Value.GetString() ?? en;
            var tokens = Token.Matches(en).Select(m => m.Value).Distinct().ToArray();
            if (tokens.Length == 0) { Exact[en] = es; continue; }
            var literal = Token.Replace(en, "");
            if (literal.Count(char.IsLetter) < 3) continue; // "{0} {1}" would match anything
            // A blank stays inside one piece of "a · b" text, unless the sentence itself has a "·" or a line break.
            var blank = en.Contains('·') || en.Contains('\n') ? ".*?" : @"[^·\n]*?";
            var pattern = "^";
            var last = 0;
            foreach (Match m in Token.Matches(en))
            {
                pattern += Regex.Escape(en[last..m.Index]);
                var i = Array.IndexOf(tokens, m.Value);
                pattern += pattern.Contains($"(?<t{i}>") ? $@"\k<t{i}>" : $"(?<t{i}>{blank})";
                last = m.Index + m.Length;
            }
            pattern += Regex.Escape(en[last..]) + "$";
            Patterns.Add(new Pattern(new Regex(pattern, RegexOptions.Singleline | RegexOptions.CultureInvariant), tokens, es));
        }
        // The most specific patterns first.
        Patterns.Sort((a, b) => LiteralLength(b).CompareTo(LiteralLength(a)));
        foreach (var e in doc.RootElement.GetProperty("runs").EnumerateObject())
            RunPairs[e.Name] = (e.Value.GetString() ?? e.Name).Split('|');
    }

    private static int LiteralLength(Pattern p) => Regex.Replace(p.Regex.ToString(), @"\(\?<t\d+>(\.\*\?|\[\^·\\n\]\*\?)\)|\\k<t\d+>", "").Length;
}

