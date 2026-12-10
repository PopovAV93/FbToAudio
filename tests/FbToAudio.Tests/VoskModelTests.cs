using FbToAudio.Core.Speech;
using FbToAudio.Vosk;

namespace FbToAudio.Tests;

/// <summary>
/// Compares the C# pipeline with vosk-tts 0.3.61 on the real model. Skipped unless the model folder
/// is set in FBTOAUDIO_VOSK_MODEL or installed in %LOCALAPPDATA%\FbToAudio\models.
/// </summary>
public class VoskModelTests
{
    private static readonly string? ModelDirectory = FindModel();

    private static string? FindModel()
    {
        var candidates = new[]
        {
            Environment.GetEnvironmentVariable("FBTOAUDIO_VOSK_MODEL"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FbToAudio", "models", VoskModelDownloader.ModelName),
        };
        return candidates.FirstOrDefault(c => !string.IsNullOrEmpty(c) && VoskModel.IsModelDirectory(c));
    }

    private static readonly Lazy<VoskModel> Model = new(() => VoskModel.Load(ModelDirectory!, 4));

    [SkippableTheory]
    [InlineData("Утро выдалось туманным, и старый з+амок на холме едва угадывался.",
        "101,41844,115653,12560,815,121,107,8906,10556,660,38065,4390,35992,1992,126,102", 65, 130048)]
    [InlineData("— Что же ты молчишь? — спросила она тихо... \"Неужели\", премьер-майором (вчера) Ю. да!",
        "101,133,1357,834,947,74497,161,133,5196,960,4519,126,126,126,152,7736,152,121,3848,133,58792,160,5171,158,220,126,789,177,102", 72, 172544)]
    public void Synthesize_MatchesVoskTts(string text, string expectedTokens, int expectedFrames, int expectedSamples)
    {
        Skip.If(ModelDirectory is null, "Vosk model is not installed");
        var prepared = VoskPhonemizer.Prepare(text);

        Assert.Equal(expectedTokens, string.Join(",", Model.Value.TokenIds(prepared.Replace("+", ""))));
        Assert.Equal(expectedFrames, Model.Value.Frames(prepared).Count);
        var samples = Model.Value.Synthesize(text, speakerId: 0, speechRate: 1f, noiseLevel: 0f, durationNoiseLevel: 0f);
        Assert.Equal(expectedSamples, samples.Length);
    }

    [SkippableFact]
    public async Task Engine_WritesWavWithPauses()
    {
        Skip.If(ModelDirectory is null, "Vosk model is not installed");
        var wav = Path.Combine(Path.GetTempPath(), $"vosk-test-{Guid.NewGuid():N}.wav");
        await using var engine = new VoskEngine(new VoskOptions(ModelDirectory!));
        try
        {
            var progress = new List<double>();
            await engine.SynthesizeAsync(
                [SpeechSegment.Speak("Привет, мир."), SpeechSegment.Pause(500), SpeechSegment.Speak("Как дела?")],
                new VoiceSettings("male_0", SpeechRate.Medium), wav, new SyncProgress(progress), CancellationToken.None);

            var bytes = await File.ReadAllBytesAsync(wav);
            Assert.Equal("RIFF", System.Text.Encoding.ASCII.GetString(bytes, 0, 4));
            Assert.Equal(22050, BitConverter.ToInt32(bytes, 24));
            Assert.Equal(bytes.Length - 44, BitConverter.ToInt32(bytes, 40));
            Assert.True(bytes.Length - 44 > 22050 * 2, "expected more than a second of audio");
            Assert.Equal(1.0, progress[^1]);
        }
        finally
        {
            File.Delete(wav);
        }
    }

    [SkippableFact]
    public async Task Engine_CancelsMidSynthesis()
    {
        Skip.If(ModelDirectory is null, "Vosk model is not installed");
        var wav = Path.Combine(Path.GetTempPath(), $"vosk-test-{Guid.NewGuid():N}.wav");
        await using var engine = new VoskEngine(new VoskOptions(ModelDirectory!));
        await engine.StartAsync(CancellationToken.None);
        using var cancellation = new CancellationTokenSource();
        var segments = Enumerable.Range(0, 50).Select(_ => SpeechSegment.Speak("Длинная фраза, чтобы синтез точно не успел закончиться.")).ToList();
        try
        {
            var task = engine.SynthesizeAsync(segments, new VoiceSettings("female_0", SpeechRate.Medium), wav,
                new SyncProgress([], () => cancellation.Cancel()), cancellation.Token);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => task);
        }
        finally
        {
            File.Delete(wav);
        }
    }

    private sealed class SyncProgress(List<double> values, Action? onReport = null) : IProgress<double>
    {
        public void Report(double value)
        {
            values.Add(value);
            onReport?.Invoke();
        }
    }
}
