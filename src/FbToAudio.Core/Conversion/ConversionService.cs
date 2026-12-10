using FbToAudio.Core.Books;
using FbToAudio.Core.Speech;

namespace FbToAudio.Core.Conversion;

public sealed record ConversionOptions(
    VoiceSettings Voice,
    string OutputFolder,
    AudioFormat Format,
    int Mp3BitrateKbps,
    string BaseName,
    bool SkipExisting);

public sealed record ConversionProgress(
    int FileIndex,
    int FileCount,
    string ChapterName,
    double ChapterFraction,
    double OverallFraction);

public enum ChapterOutcome
{
    Created,
    SkippedExisting,
    Empty,
}

public sealed record ChapterResult(Chapter Chapter, string Path, ChapterOutcome Outcome);

public sealed class ConversionService(
    ITtsEngine engine,
    SegmentBuilder segmentBuilder,
    IMp3Encoder? mp3Encoder = null,
    IAudioTagger? tagger = null)
{
    public static string FileNameFor(Book book, Chapter chapter, ConversionOptions options) =>
        FileNamer.Build(chapter.Number, book.Chapters.Count, chapter.ShortName, options.BaseName, options.Format);

    public async Task<IReadOnlyList<ChapterResult>> ConvertAsync(
        Book book,
        IReadOnlyCollection<Chapter> chapters,
        ConversionOptions options,
        IProgress<ConversionProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (options.Format == AudioFormat.Mp3 && mp3Encoder is null)
            throw new InvalidOperationException("MP3 encoder is not available");

        Directory.CreateDirectory(options.OutputFolder);
        var ordered = chapters.OrderBy(c => c.Number).ToList();
        var totalChars = Math.Max(1, ordered.Sum(c => c.CharCount));
        var doneChars = 0;
        var results = new List<ChapterResult>();

        for (var i = 0; i < ordered.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var chapter = ordered[i];
            var path = Path.Combine(options.OutputFolder, FileNameFor(book, chapter, options));
            var index = i;
            var charsBefore = doneChars;
            void Report(double fraction) => progress?.Report(new ConversionProgress(
                index, ordered.Count, chapter.ShortName, fraction, (charsBefore + fraction * chapter.CharCount) / totalChars));

            Report(0);
            results.Add(await ConvertChapterAsync(book, chapter, path, options, new InlineProgress<double>(Report), cancellationToken));
            doneChars += chapter.CharCount;
            Report(1);
        }

        return results;
    }

    private async Task<ChapterResult> ConvertChapterAsync(
        Book book, Chapter chapter, string path, ConversionOptions options, IProgress<double> progress, CancellationToken cancellationToken)
    {
        if (options.SkipExisting && File.Exists(path))
            return new ChapterResult(chapter, path, ChapterOutcome.SkippedExisting);

        var segments = segmentBuilder.Build(chapter);
        if (segments.Count == 0)
            return new ChapterResult(chapter, path, ChapterOutcome.Empty);

        var tempWav = Path.Combine(options.OutputFolder, $".{Path.GetFileNameWithoutExtension(path)}.partial.wav");
        try
        {
            await engine.SynthesizeAsync(segments, options.Voice, tempWav, progress, cancellationToken);

            if (options.Format == AudioFormat.Mp3)
            {
                var tempMp3 = Path.ChangeExtension(tempWav, ".mp3");
                await mp3Encoder!.EncodeAsync(tempWav, tempMp3, options.Mp3BitrateKbps, cancellationToken);
                tagger?.Write(tempMp3, new AudioTags(chapter.FullTitle, book.Title, book.AuthorsDisplay, chapter.Number, book.Chapters.Count));
                File.Move(tempMp3, path, overwrite: true);
            }
            else
            {
                File.Move(tempWav, path, overwrite: true);
            }

            return new ChapterResult(chapter, path, ChapterOutcome.Created);
        }
        finally
        {
            DeleteIfExists(tempWav);
            DeleteIfExists(Path.ChangeExtension(tempWav, ".mp3"));
        }
    }

    private sealed class InlineProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    private static void DeleteIfExists(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
