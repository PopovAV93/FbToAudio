using FbToAudio.Vosk;

namespace FbToAudio.Tests;

/// <summary>Expected values were produced by vosk-tts 0.3.61 (g2p.convert and Synth.g2p_multistream).</summary>
public class VoskPhonemizerTests
{
    private static readonly string[] Symbols =
    [
        "_", "^", "$", " ", "!", "'", "(", ")", ",", "-", ".", "...", ":", ";", "?",
        "a0", "a1", "b", "bj", "c", "ch", "d", "dj", "e0", "e1", "f", "fj", "g", "gj", "h", "hj", "i0", "i1", "j",
        "k", "kj", "l", "lj", "m", "mj", "n", "nj", "o0", "o1", "p", "pj", "r", "rj", "s", "sch", "sh", "sj",
        "t", "tj", "u0", "u1", "v", "vj", "y0", "y1", "z", "zh", "zj",
    ];

    private static readonly Dictionary<string, long> PhonemeIds =
        Symbols.Select((s, i) => (s, i)).ToDictionary(p => p.s, p => (long)p.i);

    private static readonly Dictionary<string, string> Dictionary = new()
    {
        ["утро"] = "u1 t r o0", ["выдалось"] = "v y1 d a0 l o0 sj", ["туманным"] = "t u0 m a1 n n y0 m", ["и"] = "i0",
        ["старый"] = "s t a1 r y0 j", ["на"] = "n a0", ["холме"] = "h o0 l mj e1", ["едва"] = "j e0 d v a1",
        ["угадывался"] = "u0 g a1 d y0 v a0 l sj a0", ["что"] = "sh t o1", ["же"] = "zh e0", ["ты"] = "t y1",
        ["молчишь"] = "m o0 l ch i1 sh", ["спросила"] = "s p r o0 sj i1 l a0", ["она"] = "o0 n a1", ["тихо"] = "tj i1 h o0",
        ["неужели"] = "nj e0 u0 zh e1 lj i0", ["премьер-майором"] = "p rj e0 mj j e1 r m a0 j o1 r o0 m",
        ["вчера"] = "v ch e0 r a1", ["ю"] = "j u1", ["да"] = "d a0",
    };

    [Theory]
    [InlineData("абстракцион+истов", "a0 b s t r a0 k c i0 o0 nj i1 s t o0 v")]
    [InlineData("объём", "o0 b j o0 m")]
    [InlineData("щ+ука", "sch u1 k a0")]
    [InlineData("ч+ей", "ch e1 j")]
    [InlineData("подъ+езд", "p o0 d j e1 z d")]
    [InlineData("м+ать", "m a1 tj")]
    [InlineData("сине", "sj i0 nj e0")]
    [InlineData("ёж", "j o0 zh")]
    [InlineData("жизнь", "zh i0 z nj")]
    public void Convert_MatchesVoskG2p(string word, string expected) =>
        Assert.Equal(expected, VoskPhonemizer.Convert(word));

    [Theory]
    [InlineData(
        "Утро выдалось туманным, и старый з+амок на холме едва угадывался.",
        "1,0,0,8,10;55,0,0,8,10;52,0,0,8,10;46,0,0,8,10;42,0,0,8,10;3,0,0,8,10;56,0,0,8,10;59,0,0,8,10;21,0,0,8,10;15,0,0,8,10;36,0,0,8,10;42,0,0,8,10;51,0,0,8,10;3,0,0,8,10;52,0,0,8,10;54,0,0,8,10;38,0,0,8,10;16,0,0,8,10;40,0,0,8,10;40,0,0,8,10;58,0,0,8,10;38,0,0,8,10;3,8,0,8,10;31,0,0,10,10;3,0,0,10,10;48,0,0,10,10;52,0,0,10,10;16,0,0,10,10;46,0,0,10,10;58,0,0,10,10;33,0,0,10,10;3,0,0,10,10;60,0,0,10,10;16,0,0,10,10;38,0,0,10,10;42,0,0,10,10;34,0,0,10,10;3,0,0,10,10;40,0,0,10,10;15,0,0,10,10;3,0,0,10,10;29,0,0,10,10;42,0,0,10,10;36,0,0,10,10;39,0,0,10,10;24,0,0,10,10;3,0,0,10,10;33,0,0,10,10;23,0,0,10,10;21,0,0,10,10;56,0,0,10,10;16,0,0,10,10;3,0,0,10,10;54,0,0,10,10;27,0,0,10,10;16,0,0,10,10;21,0,0,10,10;58,0,0,10,10;56,0,0,10,10;15,0,0,10,10;36,0,0,10,10;51,0,0,10,10;15,0,0,10,10;3,10,0,10,10;2,0,0,3,3",
        "0,1,1,1,1,2,2,2,2,2,2,2,2,3,3,3,3,3,3,3,3,3,4,4,5,5,5,5,5,5,5,6,6,6,6,6,6,7,7,7,8,8,8,8,8,8,9,9,9,9,9,9,10,10,10,10,10,10,10,10,10,10,10,11,11")]
    [InlineData(
        "- Что же ты молчишь? - спросила она тихо... \"Неужели\", премьер-майором (вчера) Ю. да!",
        "1,0,0,14,14;50,0,0,14,14;52,0,0,14,14;43,0,0,14,14;3,0,0,14,14;61,0,0,14,14;23,0,0,14,14;3,0,0,14,14;52,0,0,14,14;59,0,0,14,14;3,0,0,14,14;38,0,0,14,14;42,0,0,14,14;36,0,0,14,14;20,0,0,14,14;32,0,0,14,14;50,0,0,14,14;3,14,0,14,14;48,0,0,11,11;44,0,0,11,11;46,0,0,11,11;42,0,0,11,11;51,0,0,11,11;32,0,0,11,11;36,0,0,11,11;15,0,0,11,11;3,0,0,11,11;42,0,0,11,11;40,0,0,11,11;16,0,0,11,11;3,0,0,11,11;53,0,0,11,11;32,0,0,11,11;29,0,0,11,11;42,0,0,11,11;3,11,0,11,11;41,0,1,8,10;23,0,1,8,10;54,0,1,8,10;61,0,1,8,10;24,0,1,8,10;37,0,1,8,10;31,0,1,8,10;3,8,0,8,10;44,0,0,7,10;47,0,0,7,10;23,0,0,7,10;39,0,0,7,10;33,0,0,7,10;24,0,0,7,10;46,0,0,7,10;38,0,0,7,10;15,0,0,7,10;33,0,0,7,10;43,0,0,7,10;46,0,0,7,10;42,0,0,7,10;38,0,0,7,10;3,0,0,7,10;56,0,0,7,10;20,0,0,7,10;23,0,0,7,10;46,0,0,7,10;16,0,0,7,10;3,7,0,7,10;33,0,0,10,10;55,0,0,10,10;3,10,0,10,10;21,0,0,4,4;15,0,0,4,4;3,4,0,4,4;2,0,0,3,3",
        "0,1,1,1,2,2,2,3,3,3,4,4,4,4,4,4,4,5,5,5,5,5,5,5,5,5,6,6,6,6,7,7,7,7,7,8,8,8,8,8,8,8,8,9,9,9,9,9,9,9,9,9,9,9,9,9,9,9,10,10,10,10,10,10,11,11,11,12,12,12,13,13")]
    public void Phonemize_MatchesVoskMultistream(string text, string expectedFrames, string expectedBertWords)
    {
        var frames = VoskPhonemizer.Phonemize(text, Dictionary.GetValueOrDefault, PhonemeIds);

        Assert.Equal(expectedFrames, string.Join(";", frames.Select(f =>
            $"{f.Phoneme},{f.Punctuation},{f.InQuote},{f.LastPunctuation},{f.LastSentencePunctuation}")));
        Assert.Equal(expectedBertWords, string.Join(",", frames.Select(f => f.BertWord)));
    }

    [Fact]
    public void Phonemize_DropsSymbolsTheModelDoesNotKnow()
    {
        var frames = VoskPhonemizer.Phonemize("да q", Dictionary.GetValueOrDefault, PhonemeIds);

        Assert.DoesNotContain(frames, f => f.Phoneme == PhonemeIds["_"]);
        Assert.Equal(["^", "d", "a0", " ", " ", "$"], frames.Select(f => Symbols[f.Phoneme]));
    }

    [Fact]
    public void Words_SkipsPunctuationAndKeepsHyphenatedWords() =>
        Assert.Equal(["кто-то", "сказал", "да", "нет", "ну"],
            VoskPhonemizer.Words("— Кто-то сказал: «Да, нет — ну…»"));

    [Theory]
    [InlineData("Наталья", "female_1")]
    [InlineData("Павел", "male_1")]
    [InlineData("female_2", "female_2")]
    public void ResolveSpeakerId_AcceptsNamesAndRawIds(string speaker, string expected) =>
        Assert.Equal(expected, VoskEngine.ResolveSpeakerId(speaker));

    [Fact]
    public void Voices_OnlyIrinaHasUnclearLicense() =>
        Assert.Equal(["Ирина"], VoskEngine.Voices.Where(v => v.LicenseUnclear).Select(v => v.Name));

    [Theory]
    [InlineData("  — Ну… «да» – и всё ", "- Ну... \"да\" - и всё")]
    [InlineData("д'Артаньян", "дАртаньян")]
    public void Prepare_MapsBookPunctuation(string text, string expected) =>
        Assert.Equal(expected, VoskPhonemizer.Prepare(text));
}
