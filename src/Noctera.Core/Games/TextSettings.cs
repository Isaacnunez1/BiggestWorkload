using System.Text.RegularExpressions;

namespace Noctera.Core.Games;

/// <summary>
/// Changes single values in a game's text settings file and leaves every other byte as it was.
/// Only settings already in the file are changed: one the game did not write is never added.
/// </summary>
public sealed class TextSettings(string content, Func<string, Regex> pattern)
{
    public string Content { get; private set; } = content;

    /// <summary>The value of a setting, or null if the file does not have it.</summary>
    public string? Get(string key) => pattern(key).Match(Content) is { Success: true } m ? m.Groups["v"].Value : null;

    /// <summary>Sets a value the file already has; returns false (and changes nothing) when it is not there.</summary>
    public bool Set(string key, string value)
    {
        var m = pattern(key).Match(Content);
        if (!m.Success) return false;
        var v = m.Groups["v"];
        Content = Content[..v.Index] + value + Content[(v.Index + v.Length)..];
        return true;
    }

    /// <summary>key=value lines, as in Unreal Engine's .ini files.</summary>
    public static TextSettings Ini(string content) =>
        new(content, key => new Regex($@"(?m)^[ \t]*{Regex.Escape(key)}[ \t]*=[ \t]*(?<v>[^\r\n]*?)[ \t]*\r?$"));

    /// <summary>key:value lines, as in Minecraft's options.txt.</summary>
    public static TextSettings Colon(string content) =>
        new(content, key => new Regex($@"(?m)^{Regex.Escape(key)}:(?<v>[^\r\n]*?)\r?$"));

    /// <summary>"key" "value" pairs, as in Valve's .txt settings.</summary>
    public static TextSettings Valve(string content) =>
        new(content, key => new Regex($@"""{Regex.Escape(key)}""[ \t]+""(?<v>[^""\r\n]*)"""));
}
