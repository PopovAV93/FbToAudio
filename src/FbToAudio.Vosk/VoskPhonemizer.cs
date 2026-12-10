using System.Text;
using System.Text.RegularExpressions;

namespace FbToAudio.Vosk;

/// <summary>One column of the multistream model input; ids come from the model's phoneme_id_map.</summary>
public readonly record struct PhonemeFrame(
    long Phoneme,
    long Punctuation,
    long InQuote,
    long LastPunctuation,
    long LastSentencePunctuation,
    int BertWord);

/// <summary>
/// Port of vosk-tts g2p.py and Synth.g2p_multistream (multistream_v1 models). Unlike the original,
/// characters missing from the phoneme map are dropped instead of failing the whole phrase.
/// </summary>
public static partial class VoskPhonemizer
{
    private const string SoftLetters = "яёюиье";
    private const string SyllableStarts = "#ъьаяоёуюэеиы-";

    private static readonly HashSet<string> Dropped = ["#", "+", "-", "ь", "ъ"];

    private static readonly Dictionary<char, string> SoftHardConsonants = new()
    {
        ['б'] = "b", ['в'] = "v", ['г'] = "g", ['Г'] = "g", ['д'] = "d", ['з'] = "z", ['к'] = "k", ['л'] = "l",
        ['м'] = "m", ['н'] = "n", ['п'] = "p", ['р'] = "r", ['с'] = "s", ['т'] = "t", ['ф'] = "f", ['х'] = "h",
    };

    private static readonly Dictionary<char, string> OtherConsonants = new()
    {
        ['ж'] = "zh", ['ц'] = "c", ['ч'] = "ch", ['ш'] = "sh", ['щ'] = "sch", ['й'] = "j",
    };

    private static readonly Dictionary<char, string> Vowels = new()
    {
        ['а'] = "a", ['я'] = "a", ['у'] = "u", ['ю'] = "u", ['о'] = "o", ['ё'] = "o", ['э'] = "e", ['е'] = "e",
        ['и'] = "i", ['ы'] = "y",
    };

    /// <summary>Rule-based phonemes for a lowercase word; "+" before a vowel marks stress, unmarked words get none.</summary>
    public static string Convert(string stressWord)
    {
        var letters = new List<(string Phone, char Letter, int Stress)>();
        var stress = 0;
        foreach (var c in "#" + stressWord + "#")
        {
            if (c == '+')
            {
                stress = 1;
                continue;
            }
            letters.Add((c.ToString(), c, stress));
            stress = 0;
        }

        for (var i = 0; i < letters.Count - 1; i++)
        {
            var letter = letters[i].Letter;
            if (SoftHardConsonants.TryGetValue(letter, out var consonant))
                letters[i] = (SoftLetters.Contains(letters[i + 1].Letter) ? consonant + "j" : consonant, letter, 0);
            else if (OtherConsonants.TryGetValue(letter, out var other))
                letters[i] = (other, letter, 0);
        }

        var phones = new List<string>();
        string previous = "";
        foreach (var (phone, letter, letterStress) in letters)
        {
            if (previous.Length == 1 && SyllableStarts.Contains(previous[0]) && "яюеё".Contains(letter))
                phones.Add("j");
            phones.Add(Vowels.TryGetValue(letter, out var vowel) ? vowel + letterStress : phone);
            previous = phone;
        }

        return string.Join(" ", phones.Where(p => !Dropped.Contains(p)));
    }

    /// <summary>Maps book punctuation onto the few symbols the model knows.</summary>
    public static string Prepare(string text)
    {
        var builder = new StringBuilder(text.Length);
        foreach (var c in text.Trim())
        {
            switch (c)
            {
                case '—' or '–':
                    builder.Append('-');
                    break;
                case '«' or '»' or '„' or '“' or '”':
                    builder.Append('"');
                    break;
                case '…':
                    builder.Append("...");
                    break;
                case '\'':
                    break;
                default:
                    builder.Append(char.IsWhiteSpace(c) ? ' ' : c);
                    break;
            }
        }
        return MultiSpaceRegex().Replace(builder.ToString(), " ");
    }

    /// <summary>Words of a phrase as <see cref="Phonemize"/> looks them up: lowercase, without punctuation.</summary>
    public static IEnumerable<string> Words(string text) =>
        SplitRegex().Split(Prepare(text).Replace(" -", "- ").ToLowerInvariant())
            .Where(w => w.Length > 0 && w is not ("\"" or "-") && !DelimiterRegex().IsMatch(w));

    /// <param name="lookup">Pronunciation dictionary: lowercase word to space-separated phonemes, or null.</param>
    public static IReadOnlyList<PhonemeFrame> Phonemize(
        string text, Func<string, string?> lookup, IReadOnlyDictionary<string, long> phonemeIds)
    {
        var phonemes = new List<(string Phone, List<string> Punctuation, int InQuote, int BertWord)> { ("^", [], 0, 0) };
        var inQuote = 0;
        var punctuation = new List<string>();
        var bertWord = 1;

        foreach (var word in SplitRegex().Split(text.Replace(" -", "- ").ToLowerInvariant()))
        {
            if (word.Length == 0)
                continue;
            if (word == "\"")
            {
                inQuote = 1 - inQuote;
                continue;
            }
            if (word is "- " or "-")
            {
                punctuation.Add("-");
                continue;
            }
            if (word != " " && DelimiterRegex().IsMatch(word))
            {
                punctuation.Add(word);
                continue;
            }
            if (word == " ")
            {
                phonemes.Add((" ", punctuation, inQuote, bertWord));
                punctuation = [];
                continue;
            }

            foreach (var phone in (lookup(word) ?? Convert(word)).Split(' ', StringSplitOptions.RemoveEmptyEntries))
                phonemes.Add((phone, [], inQuote, bertWord));
            punctuation = [];
            bertWord++;
        }
        phonemes.Add((" ", punctuation, inQuote, bertWord));
        phonemes.Add(("$", [], 0, bertWord));

        var frames = new List<PhonemeFrame>(phonemes.Count);
        var lastPunctuation = " ";
        var lastSentencePunctuation = " ";
        for (var i = phonemes.Count - 1; i >= 0; i--)
        {
            var (phone, marks, quote, word) = phonemes[i];
            foreach (var candidate in new[] { "...", ".", "!", "?", "-" })
            {
                if (marks.Contains(candidate))
                {
                    lastSentencePunctuation = candidate;
                    break;
                }
            }
            if (marks.Count > 0)
                lastPunctuation = marks[0];

            if (!phonemeIds.TryGetValue(phone, out var phoneId))
                continue;
            frames.Add(new PhonemeFrame(
                phoneId,
                phonemeIds[marks.Count > 0 ? marks[0] : "_"],
                quote,
                phonemeIds[lastPunctuation],
                phonemeIds[lastSentencePunctuation],
                word));
        }
        frames.Reverse();
        return frames;
    }

    [GeneratedRegex("""(\.\.\.|- |[ ,.?!;:"()])""")]
    private static partial Regex SplitRegex();

    [GeneratedRegex("""^(\.\.\.|- |[ ,.?!;:"()])""")]
    private static partial Regex DelimiterRegex();

    [GeneratedRegex(" {2,}")]
    private static partial Regex MultiSpaceRegex();
}
