using System.Text.RegularExpressions;

namespace FbToAudio.Core.Text;

/// <summary>
/// User-editable word replacements, one "слово = замена" per line; lines starting with # are comments.
/// A '+' before a vowel in the replacement marks stress for Silero.
/// </summary>
public sealed class ReplacementDictionary
{
    private readonly List<(Regex Pattern, string Replacement)> _entries;

    public ReplacementDictionary(IEnumerable<KeyValuePair<string, string>> entries)
    {
        _entries = entries
            .Where(e => e.Key.Length > 0)
            .OrderByDescending(e => e.Key.Length)
            .Select(e => (new Regex($@"(?<![\p{{L}}+]){Regex.Escape(e.Key)}(?![\p{{L}}])", RegexOptions.IgnoreCase), e.Value))
            .ToList();
    }

    public static ReplacementDictionary Empty { get; } = new([]);

    public int Count => _entries.Count;

    public static ReplacementDictionary Parse(string content)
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
        return new ReplacementDictionary(entries);
    }

    public static ReplacementDictionary LoadOrEmpty(string path) =>
        File.Exists(path) ? Parse(File.ReadAllText(path)) : Empty;

    public string Apply(string text)
    {
        foreach (var (pattern, replacement) in _entries)
            text = pattern.Replace(text, replacement.Replace("$", "$$"));
        return text;
    }
}
