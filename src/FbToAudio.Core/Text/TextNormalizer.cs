using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Humanizer;

namespace FbToAudio.Core.Text;

/// <summary>
/// Prepares book text for Silero: the model drops digits and fails on Latin letters,
/// so everything it cannot read is spelled out in Cyrillic beforehand.
/// </summary>
public sealed partial class TextNormalizer(ReplacementDictionary dictionary)
{
    private static readonly CultureInfo Russian = new("ru-RU");

    private static readonly Dictionary<char, string> Latin = new()
    {
        ['a'] = "а", ['b'] = "б", ['c'] = "к", ['d'] = "д", ['e'] = "е", ['f'] = "ф", ['g'] = "г",
        ['h'] = "х", ['i'] = "и", ['j'] = "дж", ['k'] = "к", ['l'] = "л", ['m'] = "м", ['n'] = "н",
        ['o'] = "о", ['p'] = "п", ['q'] = "к", ['r'] = "р", ['s'] = "с", ['t'] = "т", ['u'] = "у",
        ['v'] = "в", ['w'] = "в", ['x'] = "кс", ['y'] = "ы", ['z'] = "з",
    };

    public string Normalize(string text)
    {
        text = text.Replace('\u00A0', ' ').Replace('\u202F', ' ');
        text = dictionary.Apply(text);
        text = NumberedHeadingRegex().Replace(text, m =>
            $"{m.Groups["kind"].Value} {Ordinal(m.Groups["number"].Value, m.Groups["kind"].Value)}");
        text = ThousandsSeparatorRegex().Replace(text, "");
        text = NumberRegex().Replace(text, m => Cardinal(m.Value));
        text = LatinWordRegex().Replace(text, m => Transliterate(m.Value));
        text = HyphenInWordRegex().Replace(text, " ");
        text = UnsupportedCharRegex().Replace(text, " ");
        return WhitespaceRegex().Replace(text, " ").Trim();
    }

    public static bool HasSpeakableText(string text) => text.Any(char.IsLetter);

    private static string Ordinal(string number, string kind)
    {
        var value = int.TryParse(number, out var arabic) ? arabic : RomanToInt(number);
        if (value <= 0)
            return number;

        var gender = kind.Equals("том", StringComparison.OrdinalIgnoreCase)
            ? GrammaticalGender.Masculine
            : GrammaticalGender.Feminine;
        return TrimLeadingOne(value.ToOrdinalWords(gender, Russian));
    }

    private static string Cardinal(string digits)
    {
        if (digits.Length > 15 || !long.TryParse(digits, out var value))
            return string.Join(" ", digits.Select(d => ((long)(d - '0')).ToWords(Russian)));

        var words = value.ToWords(Russian);
        return digits.Length > 1 && digits[0] == '0'
            ? string.Join(" ", digits.TakeWhile(d => d == '0').Select(_ => "ноль").Append(words))
            : TrimLeadingOne(words);
    }

    private static string TrimLeadingOne(string words) =>
        words.StartsWith("одна тысяча", StringComparison.Ordinal) ? words["одна ".Length..] : words;

    private static string Transliterate(string word)
    {
        var builder = new StringBuilder(word.Length);
        foreach (var c in word.ToLowerInvariant())
            builder.Append(Latin.TryGetValue(c, out var cyrillic) ? cyrillic : c.ToString());
        return builder.ToString();
    }

    private static int RomanToInt(string roman)
    {
        var values = new Dictionary<char, int> { ['I'] = 1, ['V'] = 5, ['X'] = 10, ['L'] = 50, ['C'] = 100, ['D'] = 500, ['M'] = 1000 };
        var total = 0;
        var upper = roman.ToUpperInvariant();
        for (var i = 0; i < upper.Length; i++)
        {
            if (!values.TryGetValue(upper[i], out var current))
                return 0;
            var next = i + 1 < upper.Length && values.TryGetValue(upper[i + 1], out var n) ? n : 0;
            total += current < next ? -current : current;
        }
        return total;
    }

    [GeneratedRegex(@"\b(?<kind>(?i:глава|часть|книга|том))\s+(?<number>\d+|[IVXLCDM]+)\b")]
    private static partial Regex NumberedHeadingRegex();

    [GeneratedRegex(@"(?<=\d) (?=\d{3}\b)")]
    private static partial Regex ThousandsSeparatorRegex();

    [GeneratedRegex(@"\d+")]
    private static partial Regex NumberRegex();

    [GeneratedRegex(@"[A-Za-z]+")]
    private static partial Regex LatinWordRegex();

    [GeneratedRegex(@"(?<=[А-Яа-яЁё])-(?=[А-Яа-яЁё])")]
    private static partial Regex HyphenInWordRegex();

    [GeneratedRegex(@"[^А-Яа-яЁё .,!?…:;—–\-«»""„“”'()+]")]
    private static partial Regex UnsupportedCharRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhitespaceRegex();
}
