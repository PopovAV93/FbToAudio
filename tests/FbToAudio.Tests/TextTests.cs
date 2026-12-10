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
    [InlineData("В 1812 г. здесь", "В тысяча восемьсот двенадцать г. здесь")]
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
    public void Shipped_dictionary_expands_abbreviations()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "FbToAudio.App", "dictionary.txt");
        var normalizer = new TextNormalizer(ReplacementDictionary.LoadOrEmpty(path));

        Assert.Equal(
            "почти двести лет назад, то есть давно, и так далее. Космос. тудэй",
            normalizer.Normalize("почти двести лет назад, т. е. давно, и т.д. Космос. Today"));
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
