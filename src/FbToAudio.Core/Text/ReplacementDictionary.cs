using System.Text.RegularExpressions;

namespace FbToAudio.Core.Text;

/// <summary>
/// User-editable word replacements, one "слово = замена" per line; lines starting with # are comments.
/// A '+' before a vowel in the replacement marks stress for Silero.
/// </summary>
public sealed class ReplacementDictionary
{
    private readonly List<(Regex Pattern, string Replacement)> _entries;

    /// <summary>The first entry for a word wins; entries that replace a word with itself are skipped.</summary>
    public ReplacementDictionary(IEnumerable<KeyValuePair<string, string>> entries)
    {
        _entries = entries
            .Where(e => e.Key.Length > 0 && !e.Key.Equals(e.Value, StringComparison.OrdinalIgnoreCase))
            .DistinctBy(e => e.Key, StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(e => e.Key.Length)
            .Select(e => (new Regex($@"(?<![\p{{L}}+]){Regex.Escape(e.Key)}(?![\p{{L}}])", RegexOptions.IgnoreCase), e.Value))
            .ToList();
    }

    public static ReplacementDictionary Empty { get; } = new([]);

    public int Count => _entries.Count;

    public static ReplacementDictionary Parse(string content) => new(ParseEntries(content));

    /// <summary>Missing files are skipped; for a word listed in several files the earlier file wins.</summary>
    public static ReplacementDictionary LoadOrEmpty(params IEnumerable<string> paths) =>
        new(paths.Where(File.Exists).SelectMany(p => ParseEntries(File.ReadAllText(p))).ToList());

    /// <summary>Lowercase words that already have an entry, including ones replaced with themselves.</summary>
    public static IReadOnlySet<string> ParseKeys(string content) =>
        ParseEntries(content).Select(e => e.Key.ToLowerInvariant()).ToHashSet();

    private static List<KeyValuePair<string, string>> ParseEntries(string content)
    {
        var entries = new List<KeyValuePair<string, string>>();
        foreach (var rawLine in content.Split('\n'))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line.StartsWith('#'))
                continue;

            var separator = line.IndexOf('=');
            if (separator <= 0)
                continue;

            entries.Add(new(line[..separator].Trim(), line[(separator + 1)..].Trim()));
        }
        return entries;
    }

    public string Apply(string text)
    {
        foreach (var (pattern, replacement) in _entries)
        {
            var source = text;
            text = pattern.Replace(source, m => EndsSentence(m, source) ? replacement + "." : replacement);
        }
        return text;
    }

    /// <summary>An abbreviation like "и т.д." at the end of a sentence also carries its final period.</summary>
    private static bool EndsSentence(Match match, string text)
    {
        if (!match.Value.EndsWith('.'))
            return false;
        var rest = text.AsSpan(match.Index + match.Length).TrimStart();
        return rest.IsEmpty || char.IsUpper(rest[0]) || rest[0] is '—' or '«';
    }
}
