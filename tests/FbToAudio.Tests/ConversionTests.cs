using FbToAudio.Core.Books;
using FbToAudio.Core.Conversion;
using FbToAudio.Core.Speech;
using FbToAudio.Core.Text;

namespace FbToAudio.Tests;

public class FileNamerTests
{
    [Theory]
    [InlineData(1, 5, "Предисловие", "Космос. Today", AudioFormat.Mp3, "01_Предисловие_Космос_Today.mp3")]
    [InlineData(2, 5, "Глава 1", "Космос. Today", AudioFormat.Wav, "02_Глава_1_Космос_Today.wav")]
    [InlineData(7, 120, "Глава 6", "Книга", AudioFormat.Mp3, "007_Глава_6_Книга.mp3")]
    [InlineData(3, 9, "Глава: «Начало»?", "Мой/файл*", AudioFormat.Mp3, "03_Глава_Начало_Мой_файл.mp3")]
    [InlineData(4, 9, "Глава 3", "", AudioFormat.Mp3, "04_Глава_3.mp3")]
    public void Builds_numbered_names(int number, int total, string chapter, string baseName, AudioFormat format, string expected) =>
        Assert.Equal(expected, FileNamer.Build(number, total, chapter, baseName, format));
}

public class SegmentBuilderTests
{
    [Fact]
    public void Adds_pauses_and_final_period_to_headings()
    {
        var builder = new SegmentBuilder(new TextNormalizer(ReplacementDictionary.Empty));

        var segments = builder.Build([
            new Block(BlockKind.Title, "Глава 1"),
            new Block(BlockKind.Paragraph, "***"),
            new Block(BlockKind.Paragraph, "Текст главы"),
        ]);

        Assert.Equal(
            [SpeechSegment.Speak("Глава первая."), SpeechSegment.Pause(900), SpeechSegment.Speak("Текст главы"), SpeechSegment.Pause(450)],
            segments);
    }
}

public class ConversionServiceTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fbtoaudio-tests", Guid.NewGuid().ToString("N"));

    private static readonly Book Book = new("Космос. Today", ["Евгений Капба"], [
        new Chapter(1, "Предисловие", "Предисловие", true, [new Block(BlockKind.Paragraph, "Вступление.")]),
        new Chapter(2, "Глава 1", "Глава 1. Все не то", false, [new Block(BlockKind.Title, "Глава 1"), new Block(BlockKind.Paragraph, "Текст.")]),
        new Chapter(3, "Глава 2", "Глава 2", false, [new Block(BlockKind.Paragraph, "***")]),
    ]);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
            Directory.Delete(_folder, recursive: true);
    }

    private ConversionOptions Options(AudioFormat format = AudioFormat.Wav, bool skipExisting = true) =>
        new(new VoiceSettings("kseniya", SpeechRate.Medium), _folder, format, 96, "Космос. Today", skipExisting);

    private static ConversionService Service(ITtsEngine engine, IMp3Encoder? encoder = null, IAudioTagger? tagger = null) =>
        new(engine, new SegmentBuilder(new TextNormalizer(ReplacementDictionary.Empty)), encoder, tagger);

    [Fact]
    public async Task Writes_one_file_per_chapter_and_reports_progress()
    {
        var engine = new FakeEngine();
        var reports = new List<ConversionProgress>();

        var results = await Service(engine).ConvertAsync(Book, Book.Chapters, Options(), new SyncProgress<ConversionProgress>(reports.Add), default);

        Assert.Equal(
            [("01_Предисловие_Космос_Today.wav", ChapterOutcome.Created), ("02_Глава_1_Космос_Today.wav", ChapterOutcome.Created), ("03_Глава_2_Космос_Today.wav", ChapterOutcome.Empty)],
            results.Select(r => (Path.GetFileName(r.Path), r.Outcome)));
        Assert.Equal(["01_Предисловие_Космос_Today.wav", "02_Глава_1_Космос_Today.wav"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
        Assert.Equal("Глава первая.", engine.Requests[1][0].Text);
        Assert.Equal(1.0, reports[^1].OverallFraction, 3);
        Assert.True(reports.Select(r => r.OverallFraction).SequenceEqual(reports.Select(r => r.OverallFraction).Order()));
    }

    [Fact]
    public async Task Skips_existing_files_and_keeps_numbering_for_selected_chapters()
    {
        Directory.CreateDirectory(_folder);
        await File.WriteAllTextAsync(Path.Combine(_folder, "01_Предисловие_Космос_Today.wav"), "old");
        var engine = new FakeEngine();

        var results = await Service(engine).ConvertAsync(Book, [Book.Chapters[1], Book.Chapters[0]], Options(), null, default);

        Assert.Equal([ChapterOutcome.SkippedExisting, ChapterOutcome.Created], results.Select(r => r.Outcome));
        Assert.Single(engine.Requests);
        Assert.Equal("old", await File.ReadAllTextAsync(Path.Combine(_folder, "01_Предисловие_Космос_Today.wav")));
    }

    [Fact]
    public async Task Encodes_mp3_with_tags()
    {
        var encoder = new FakeEncoder();
        var tagger = new FakeTagger();

        await Service(new FakeEngine(), encoder, tagger).ConvertAsync(Book, [Book.Chapters[1]], Options(AudioFormat.Mp3), null, default);

        Assert.Equal(["02_Глава_1_Космос_Today.mp3"], Directory.GetFiles(_folder).Select(Path.GetFileName));
        Assert.Equal(96, encoder.Bitrate);
        Assert.Equal(new AudioTags("Глава 1. Все не то", "Космос. Today", "Евгений Капба", 2, 3), tagger.Tags);
    }

    [Fact]
    public async Task Removes_partial_file_when_synthesis_fails()
    {
        var engine = new FakeEngine { Failure = new InvalidOperationException("boom") };

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Service(engine).ConvertAsync(Book, Book.Chapters, Options(), null, default));

        Assert.Empty(Directory.GetFiles(_folder));
    }

    private sealed class FakeEngine : ITtsEngine
    {
        public List<IReadOnlyList<SpeechSegment>> Requests { get; } = [];

        public Exception? Failure { get; init; }

        public async Task SynthesizeAsync(IReadOnlyList<SpeechSegment> segments, VoiceSettings voice, string wavPath, IProgress<double>? progress, CancellationToken cancellationToken)
        {
            Requests.Add(segments);
            await File.WriteAllTextAsync(wavPath, "wav", cancellationToken);
            progress?.Report(0.5);
            if (Failure is not null)
                throw Failure;
            progress?.Report(1);
        }
    }

    private sealed class FakeEncoder : IMp3Encoder
    {
        public int Bitrate { get; private set; }

        public Task EncodeAsync(string wavPath, string mp3Path, int bitrateKbps, CancellationToken cancellationToken)
        {
            Bitrate = bitrateKbps;
            File.Copy(wavPath, mp3Path);
            return Task.CompletedTask;
        }
    }

    private sealed class FakeTagger : IAudioTagger
    {
        public AudioTags? Tags { get; private set; }

        public void Write(string path, AudioTags tags) => Tags = tags;
    }
}

internal sealed class SyncProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
