using FbToAudio.Vosk;

namespace FbToAudio.Tests;

public class VoskLexiconTests
{
    [Fact]
    public void KeepsHighestProbabilityAndSkipsZero()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fbtoaudio-lex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        var dictionary = Path.Combine(directory, "dictionary");
        try
        {
            File.WriteAllText(dictionary, """
                кот 0.2 k o0 t
                кот 0.9 k o1 t
                кот 0 k o0 t
                пёс 0 p j o1 s
                я 1 j a1
                а 1 a1
                ёж 1 j o1 sh
                котёнок 1 k a0 tj o1 n o0 k
                """);

            using (var lexicon = VoskLexicon.Open(dictionary, CancellationToken.None))
            {
                Assert.Equal("k o1 t", lexicon.Find("кот"));
                Assert.Equal("j a1", lexicon.Find("я"));
                Assert.Equal("a1", lexicon.Find("а"));
                Assert.Equal("j o1 sh", lexicon.Find("ёж"));
                Assert.Equal("k a0 tj o1 n o0 k", lexicon.Find("котёнок"));
                Assert.Null(lexicon.Find("пёс"));
                Assert.Null(lexicon.Find("Кот"));
            }

            using var again = VoskLexicon.Open(dictionary, CancellationToken.None);
            Assert.Equal("k o1 t", again.Find("кот"));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
