using System.Diagnostics;
using FbToAudio.Core.Speech;
using FbToAudio.Silero;

namespace FbToAudio.Tests;

/// <summary>
/// Runs the real worker protocol against fake_worker.py (a fake model on top of silero_worker.py).
/// Needs Python with torch; set FBTOAUDIO_TEST_PYTHON to choose the interpreter.
/// </summary>
public class SileroEngineTests : IAsyncLifetime
{
    private static readonly string Python = Environment.GetEnvironmentVariable("FBTOAUDIO_TEST_PYTHON")
        ?? (OperatingSystem.IsWindows() ? "python" : "python3");

    private static readonly Lazy<bool> PythonWithTorch = new(() =>
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo(Python, "-c \"import torch\"") { RedirectStandardError = true });
            process!.WaitForExit(60_000);
            return process.ExitCode == 0;
        }
        catch (System.ComponentModel.Win32Exception)
        {
            return false;
        }
    });

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "fbtoaudio-silero", Guid.NewGuid().ToString("N"));
    private SileroEngine _engine = null!;

    public Task InitializeAsync()
    {
        Directory.CreateDirectory(_folder);
        var model = Path.Combine(_folder, "model.pt");
        File.WriteAllText(model, "fake");
        _engine = new SileroEngine(new SileroOptions(Python, Path.Combine(AppContext.BaseDirectory, "fake_worker.py"), model) { Threads = 1 });
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        await _engine.DisposeAsync();
        Directory.Delete(_folder, recursive: true);
    }

    private static readonly VoiceSettings Voice = new("kseniya", SpeechRate.Slow);

    [SkippableFact]
    public async Task Writes_wav_with_speech_and_pauses()
    {
        Skip.IfNot(PythonWithTorch.Value, $"{Python} with torch is not available");
        var wav = Path.Combine(_folder, "out.wav");
        var reports = new List<double>();

        await _engine.SynthesizeAsync(
            [SpeechSegment.Speak("Глава первая."), SpeechSegment.Pause(500), SpeechSegment.Speak("Ёжик")],
            Voice, wav, new SyncProgress<double>(reports.Add), default);

        var (sampleRate, channels, bits, samples) = ReadWavHeader(wav);
        Assert.Equal((48000, 1, 16), (sampleRate, channels, bits));
        Assert.Equal(480 * 15 + 24000, samples);
        Assert.Equal([1 / 3.0, 2 / 3.0, 1.0], reports);
        Assert.Equal(["aidar", "kseniya"], _engine.Speakers);
    }

    [SkippableFact]
    public async Task Falls_back_to_plain_text_and_skips_failing_segments()
    {
        Skip.IfNot(PythonWithTorch.Value, $"{Python} with torch is not available");
        var warnings = new List<string>();
        _engine.Warning += warnings.Add;
        var wav = Path.Combine(_folder, "out.wav");

        await _engine.SynthesizeAsync([SpeechSegment.Speak("FAILSSML"), SpeechSegment.Speak("BROKEN")], Voice, wav, null, default);

        Assert.Equal(480 * 8, ReadWavHeader(wav).Samples);
        Assert.Equal(["model failure: BROKEN"], warnings);
    }

    [SkippableFact]
    public async Task Cancellation_stops_worker_and_next_call_restarts_it()
    {
        Skip.IfNot(PythonWithTorch.Value, $"{Python} with torch is not available");
        var wav = Path.Combine(_folder, "out.wav");
        await _engine.StartAsync(default);

        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var watch = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _engine.SynthesizeAsync([SpeechSegment.Speak("SLOW")], Voice, wav, null, cancellation.Token));
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(20));

        await _engine.SynthesizeAsync([SpeechSegment.Speak("Да")], Voice, wav, null, default);
        Assert.Equal(480 * 2, ReadWavHeader(wav).Samples);
    }

    [Fact]
    public async Task Reports_missing_model()
    {
        await using var engine = new SileroEngine(new SileroOptions(Python, "worker.py", Path.Combine(_folder, "missing.pt")));

        var error = await Assert.ThrowsAsync<SileroException>(() =>
            engine.SynthesizeAsync([SpeechSegment.Speak("Да")], Voice, Path.Combine(_folder, "out.wav"), null, default));
        Assert.Contains("missing.pt", error.Message);
    }

    private static (int SampleRate, int Channels, int Bits, int Samples) ReadWavHeader(string path)
    {
        using var reader = new BinaryReader(File.OpenRead(path));
        reader.BaseStream.Seek(22, SeekOrigin.Begin);
        var channels = reader.ReadInt16();
        var sampleRate = reader.ReadInt32();
        reader.BaseStream.Seek(34, SeekOrigin.Begin);
        var bits = reader.ReadInt16();
        reader.BaseStream.Seek(40, SeekOrigin.Begin);
        var dataBytes = reader.ReadInt32();
        return (sampleRate, channels, bits, dataBytes / 2);
    }
}
