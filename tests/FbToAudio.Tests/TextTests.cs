using FbToAudio.Core.Text;

namespace FbToAudio.Tests;

public class TextNormalizerTests
{
    private static readonly TextNormalizer Normalizer = new(ReplacementDictionary.Parse("""
        # comment
        today = тудэй
        по-другому = по друг+ому
        """));

    [Theory]
    [InlineData("Глава 1. Все не то", "Глава первая. Все не то")]
    [InlineData("ГЛАВА 21", "ГЛАВА двадцать первая")]
    [InlineData("Часть II", "Часть вторая")]
    [InlineData("Том 3", "Том третий")]
    [InlineData("В 1812 г. здесь", "В тысяча восемьсот двенадцатом году здесь")]
    [InlineData("Это было в 1812 г. Потом", "Это было в тысяча восемьсот двенадцатом году. Потом")]
    [InlineData("с 1941 по 1945 г.", "с тысяча девятьсот сорок первого по тысяча девятьсот сорок пятый год.")]
    [InlineData("с 1941 по 1945 год шла", "с тысяча девятьсот сорок первого по тысяча девятьсот сорок пятый год шла")]
    [InlineData("в 1941–1945 гг. шла", "в тысяча девятьсот сорок первом — тысяча девятьсот сорок пятом годах шла")]
    [InlineData("к 2003 году", "к две тысячи третьему году")]
    [InlineData("зима 1812 года", "зима тысяча восемьсот двенадцатого года")]
    [InlineData("прошло 100 лет и 2 года", "прошло сто лет и два года")]
    [InlineData("в XIX в. жили", "в девятнадцатом веке жили")]
    [InlineData("XXI век", "двадцать первый век")]
    [InlineData("до XX века", "до двадцатого века")]
    [InlineData("в 20 веке", "в двадцатом веке")]
    [InlineData("батарейка 12 в. и всё", "батарейка двенадцать в. и всё")]
    [InlineData("стоило 1 000 000 рублей", "стоило один миллион рублей")]
    [InlineData("агент 007", "агент ноль ноль семь")]
    [InlineData("Космос. Today.", "Космос. тудэй.")]
    [InlineData("сказал OK", "сказал ок")]
    [InlineData("совсем по-другому", "совсем по друг+ому")]
    [InlineData("кое-что, что-то", "кое что, что то")]
    [InlineData("Это — космические приключения", "Это — космические приключения")]
    [InlineData("«Неужели опять дождь?» — подумала", "«Неужели опять дождь?» — подумала")]
    [InlineData("цена 5% и #хэштег ★", "цена пять и хэштег")]
    [InlineData("Ёжик  в\u00A0тумане", "Ёжик в тумане")]
    public void Normalizes_text_for_silero(string input, string expected) =>
        Assert.Equal(expected, Normalizer.Normalize(input));

    [Fact]
    public void Dictionary_matches_whole_words_only()
    {
        var normalizer = new TextNormalizer(ReplacementDictionary.Parse("замок = зам+ок"));

        Assert.Equal("старый зам+ок и замки", normalizer.Normalize("старый замок и замки"));
    }

    [Fact]
    public void Earlier_file_wins_and_self_replacements_are_ignored()
    {
        var book = Path.GetTempFileName();
        var shared = Path.GetTempFileName();
        try
        {
            File.WriteAllText(book, "уже = уже\nкрамбулон = крамб+улон\nзамок = зам+ок");
            File.WriteAllText(shared, "уже = уж+е\nзамок = з+амок");
            var normalizer = new TextNormalizer(ReplacementDictionary.LoadOrEmpty(book, shared, "missing.txt"));

            Assert.Equal("уж+е крамб+улон зам+ок", normalizer.Normalize("уже крамбулон замок"));
            Assert.True(ReplacementDictionary.ParseKeys(File.ReadAllText(book)).SetEquals(["уже", "крамбулон", "замок"]));
        }
        finally
        {
            File.Delete(book);
            File.Delete(shared);
        }
    }

    [Fact]
    public void Keeps_word_hyphens_when_asked()
    {
        var normalizer = new TextNormalizer(ReplacementDictionary.Empty, keepWordHyphens: true);

        Assert.Equal("кое-что, что-то — да", normalizer.Normalize("кое-что, что-то — да"));
    }

    [Theory]
    [InlineData("dictionary.txt", false, "т. е. что-то и т.д. Today", "то есть чт+о то и так далее. тудэй")]
    [InlineData("dictionary-vosk.txt", true, "т. е. что-то, что то и т.д. Today", "то есть что-то, что-то и так далее. туд+эй")]
    [InlineData("dictionary-vosk.txt", true, "уже чуть-чуть, 5 млн руб.", "уж+е чуть чуть, пять миллионов рублей.")]
    [InlineData("dictionary.txt", false, "5 млн руб. и всё", "пять миллионов рублей и всё")]
    public void Shipped_dictionaries_expand_abbreviations(string file, bool keepWordHyphens, string input, string expected)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "FbToAudio.App", file);
        var normalizer = new TextNormalizer(ReplacementDictionary.LoadOrEmpty(path), keepWordHyphens);

        Assert.Equal(expected, normalizer.Normalize(input));
    }
}

public class TextChunkerTests
{
    [Fact]
    public void Merges_short_sentences_up_to_limit()
    {
        var chunks = TextChunker.Split("Раз. Два. Три.", maxLength: 9);

        Assert.Equal(["Раз. Два.", "Три."], chunks);
    }

    [Fact]
    public void Splits_long_sentence_at_commas_then_spaces_without_losing_text()
    {
        var sentence = string.Join(", ", Enumerable.Range(1, 60).Select(i => $"слово{i} ещё слово"));
        var chunks = TextChunker.Split(sentence, maxLength: 100);

        Assert.All(chunks, c => Assert.InRange(c.Length, 1, 100));
        Assert.Equal(sentence.Replace(" ", ""), string.Concat(chunks).Replace(" ", ""));
    }

    [Fact]
    public void Splits_text_without_spaces_by_length()
    {
        var chunks = TextChunker.Split(new string('а', 250), maxLength: 100);

        Assert.Equal([100, 100, 50], chunks.Select(c => c.Length));
    }
}
