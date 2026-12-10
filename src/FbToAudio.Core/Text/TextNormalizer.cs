using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Humanizer;

namespace FbToAudio.Core.Text;

/// <summary>
/// Prepares book text for the engines: they drop digits and fail on Latin letters,
/// so everything they cannot read is spelled out in Cyrillic beforehand.
/// </summary>
/// <param name="keepWordHyphens">
/// Silero reads "что-то" badly, so hyphens inside words become spaces unless the engine
/// has its own pronunciations for hyphenated words (Vosk).
/// </param>
public sealed partial class TextNormalizer(ReplacementDictionary dictionary, bool keepWordHyphens = false)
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
        var source = text;
        text = YearRegex().Replace(source, m => Year(m, source));
        source = text;
        text = CenturyRegex().Replace(source, m => Century(m, source));
        text = ThousandsSeparatorRegex().Replace(text, "");
        text = NumberRegex().Replace(text, m => Cardinal(m.Value));
        text = LatinWordRegex().Replace(text, m => Transliterate(m.Value));
        if (!keepWordHyphens)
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

    private enum Case { Nominative, Genitive, Dative, Instrumental, Prepositional }

    /// <summary>"в 1812 г." -> "в тысяча восемьсот двенадцатом году"; also "1941–1945 гг." and "в 1812 году".</summary>
    private static string Year(Match match, string text)
    {
        var noun = match.Groups["noun"].Value.ToLowerInvariant();
        var plural = match.Groups["abbr"].Value.StartsWith("гг", StringComparison.OrdinalIgnoreCase)
                     || noun is "годах" or "годы" or "годов" or "годам";
        if (noun.Length > 0 && match.Groups["first"].Length < 4)
            return match.Value;

        var preposition = match.Groups["prep"].Value;
        var to = match.Groups["to"].Success;
        var @case = noun switch
        {
            "год" or "годы" => Case.Nominative,
            "года" or "годов" => Case.Genitive,
            "году" => IsLocative(preposition) && !to ? Case.Prepositional : Case.Dative,
            "годам" => Case.Dative,
            "годом" => Case.Instrumental,
            "годах" => Case.Prepositional,
            _ => to ? Case.Nominative : CaseAfter(preposition),
        };
        // "с 1941 по 1945 г.": the first year follows "с", the noun agrees with the last one.
        var years = OrdinalIn(match.Groups["first"].Value, to ? CaseAfter(preposition) : @case);
        if (match.Groups["last"].Success)
            years += (to ? " по " : " — ") + OrdinalIn(match.Groups["last"].Value, @case);

        var word = plural
            ? @case switch { Case.Genitive => "годов", Case.Dative => "годам", Case.Instrumental => "годами", Case.Prepositional => "годах", _ => "годы" }
            : @case switch { Case.Genitive => "года", Case.Dative or Case.Prepositional => "году", Case.Instrumental => "годом", _ => "год" };
        return Assemble(match, text, preposition, years, word);
    }

    /// <summary>"в XIX в." -> "в девятнадцатом веке", "XXI век" -> "двадцать первый век".</summary>
    private static string Century(Match match, string text)
    {
        var number = match.Groups["num"].Value;
        var arabic = char.IsDigit(number[0]);
        var value = arabic ? int.Parse(number, CultureInfo.InvariantCulture) : RomanToInt(number);
        // "12 в." is more likely volts than a century.
        if (value is <= 0 or > 30 || arabic && match.Groups["abbr"].Success)
            return match.Value;

        var preposition = match.Groups["prep"].Value;
        var @case = match.Groups["noun"].Value.ToLowerInvariant() switch
        {
            "век" => Case.Nominative,
            "века" => Case.Genitive,
            "веку" => Case.Dative,
            "веком" => Case.Instrumental,
            "веке" => Case.Prepositional,
            _ => CaseAfter(preposition),
        };
        var word = @case switch
        {
            Case.Genitive => "века", Case.Dative => "веку", Case.Instrumental => "веком", Case.Prepositional => "веке", _ => "век",
        };
        return Assemble(match, text, preposition, OrdinalIn(value.ToString(CultureInfo.InvariantCulture), @case), word);
    }

    private static string Assemble(Match match, string text, string preposition, string number, string noun)
    {
        var result = (preposition.Length > 0 ? preposition + " " : "") + number + " " + noun;
        if (!match.Groups["abbr"].Success)
            return result;
        var rest = text.AsSpan(match.Index + match.Length).TrimStart();
        return rest.IsEmpty || char.IsUpper(rest[0]) || rest[0] is '—' or '«' ? result + "." : result;
    }

    private static bool IsLocative(string preposition) => preposition.ToLowerInvariant() is "в" or "во" or "о" or "об" or "на";

    private static Case CaseAfter(string preposition) => preposition.ToLowerInvariant() switch
    {
        "в" or "во" or "о" or "об" or "на" => Case.Prepositional,
        "с" or "со" or "до" or "от" or "из" or "после" or "около" or "начала" or "конца" or "середины" => Case.Genitive,
        "к" or "ко" => Case.Dative,
        _ => Case.Nominative,
    };

    /// <summary>Masculine ordinal; only the last word of a compound ordinal is declined.</summary>
    private static string OrdinalIn(string digits, Case @case)
    {
        var words = TrimLeadingOne(int.Parse(digits, CultureInfo.InvariantCulture).ToOrdinalWords(GrammaticalGender.Masculine, Russian));
        if (@case == Case.Nominative)
            return words;

        var split = words.LastIndexOf(' ') + 1;
        var last = words[split..];
        var stem = last == "третий" ? "треть" : last[..^2];
        var ending = (@case, last == "третий") switch
        {
            (Case.Genitive, false) => "ого", (Case.Genitive, true) => "его",
            (Case.Dative, false) => "ому", (Case.Dative, true) => "ему",
            (Case.Instrumental, false) => "ым", (Case.Instrumental, true) => "им",
            (Case.Prepositional, false) => "ом", (Case.Prepositional, true) => "ем",
            _ => last[^2..],
        };
        return words[..split] + stem + ending;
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

    [GeneratedRegex(@"(?:(?<![А-Яа-яЁё])(?<prep>[А-Яа-яЁё]+)\s+)?(?<!\d)(?<first>\d{3,4})(?:(?:\s*[–—-]\s*|\s+(?<to>по)\s+)(?<last>\d{3,4}))?\s*(?:(?<abbr>гг?\.)|(?<noun>год|года|году|годом|годах|годы|годов|годам)(?![А-Яа-яЁё]))")]
    private static partial Regex YearRegex();

    [GeneratedRegex(@"(?:(?<![А-Яа-яЁё])(?<prep>[А-Яа-яЁё]+)\s+)?(?<![\w])(?<num>[IVXLCDM]+|\d{1,2})\s+(?:(?<abbr>в\.)|(?<noun>век|века|веке|веку|веком)(?![А-Яа-яЁё]))")]
    private static partial Regex CenturyRegex();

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
