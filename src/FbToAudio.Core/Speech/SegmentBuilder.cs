using FbToAudio.Core.Books;
using FbToAudio.Core.Text;

namespace FbToAudio.Core.Speech;

public sealed class SegmentBuilder(TextNormalizer normalizer)
{
    private const int PauseBetweenChunksMs = 150;

    public IReadOnlyList<SpeechSegment> Build(Chapter chapter) => Build(chapter.Blocks);

    public IReadOnlyList<SpeechSegment> Build(IEnumerable<Block> blocks)
    {
        var segments = new List<SpeechSegment>();
        foreach (var block in blocks)
        {
            var text = normalizer.Normalize(block.Text);
            if (!TextNormalizer.HasSpeakableText(text))
                continue;

            if (block.Kind != BlockKind.Paragraph && !".!?…".Contains(text[^1]))
                text += ".";

            var chunks = TextChunker.Split(text);
            for (var i = 0; i < chunks.Count; i++)
            {
                if (!TextNormalizer.HasSpeakableText(chunks[i]))
                    continue;
                segments.Add(SpeechSegment.Speak(chunks[i]));
                segments.Add(SpeechSegment.Pause(i == chunks.Count - 1 ? PauseAfter(block.Kind) : PauseBetweenChunksMs));
            }
        }
        return segments;
    }

    private static int PauseAfter(BlockKind kind) => kind switch
    {
        BlockKind.Title => 900,
        BlockKind.Subtitle => 600,
        BlockKind.Epigraph => 600,
        BlockKind.PoemLine => 300,
        _ => 450,
    };
}
