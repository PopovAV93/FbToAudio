using System.Text.RegularExpressions;

namespace FbToAudio.Core.Text;

/// <summary>
/// Splits text into pieces Silero reads with a steady tempo: it starts rushing on long inputs.
/// </summary>
public static partial class TextChunker
{
    public const int DefaultMaxLength = 300;

    public static IReadOnlyList<string> Split(string text, int maxLength = DefaultMaxLength)
    {
        var chunks = new List<string>();
        var current = "";
        foreach (var sentence in SentenceBoundaryRegex().Split(text.Trim()))
        {
            foreach (var piece in SplitLong(sentence, maxLength))
            {
                if (current.Length > 0 && current.Length + 1 + piece.Length > maxLength)
                {
                    chunks.Add(current);
                    current = piece;
                }
                else
                {
                    current = current.Length == 0 ? piece : $"{current} {piece}";
                }
            }
        }

        if (current.Length > 0)
            chunks.Add(current);
        return chunks;
    }

    private static IEnumerable<string> SplitLong(string sentence, int maxLength)
    {
        var rest = sentence.Trim();
        while (rest.Length > maxLength)
        {
            var window = rest[..maxLength];
            var cut = window.LastIndexOfAny([',', ';', ':', '—', '–']);
            if (cut < maxLength / 3)
                cut = window.LastIndexOf(' ');
            if (cut <= 0)
                cut = maxLength - 1;

            yield return rest[..(cut + 1)].Trim();
            rest = rest[(cut + 1)..].Trim();
        }

        if (rest.Length > 0)
            yield return rest;
    }

    [GeneratedRegex(@"(?<=[.!?…])\s+")]
    private static partial Regex SentenceBoundaryRegex();
}
