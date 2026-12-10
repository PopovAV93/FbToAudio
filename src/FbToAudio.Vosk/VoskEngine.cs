using FbToAudio.Core.Speech;

namespace FbToAudio.Vosk;

public sealed record VoskOptions(string ModelDirectory)
{
    public int Threads { get; init; } = Math.Clamp(Environment.ProcessorCount / 2, 1, 8);
}

/// <summary>
/// Runs a vosk-tts model in-process with ONNX Runtime; no Python is involved.
/// The model is loaded once (several seconds, about 1.5 GB of memory) and kept until disposal.
/// </summary>
public sealed class VoskEngine(VoskOptions options) : ITtsEngine, IAsyncDisposable
{
    public static IReadOnlyList<string> DefaultSpeakers { get; } = ["female_0", "female_1", "female_2", "male_0", "male_1"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private VoskModel? _model;
    private bool _disposed;

    public event Action<string>? Warning;

    public IReadOnlyList<string> Speakers => _model?.Speakers ?? DefaultSpeakers;

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task SynthesizeAsync(
        IReadOnlyList<SpeechSegment> segments,
        VoiceSettings voice,
        string wavPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var model = await EnsureLoadedAsync(cancellationToken);
            var speakerId = IndexOf(model.Speakers, voice.Speaker);
            var speechRate = SpeechRateFor(voice.Rate);
            await Task.Run(() =>
            {
                using var writer = new WavWriter(Path.GetFullPath(wavPath), model.SampleRate);
                for (var i = 0; i < segments.Count; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var segment = segments[i];
                    if (segment.Text is null)
                    {
                        writer.WriteSilence(segment.PauseMs);
                    }
                    else
                    {
                        try
                        {
                            writer.Write(model.Synthesize(segment.Text, speakerId, speechRate, cancellationToken: cancellationToken));
                        }
                        catch (Exception e) when (e is not OperationCanceledException && !cancellationToken.IsCancellationRequested)
                        {
                            Warning?.Invoke($"{e.Message}: {segment.Text}");
                        }
                    }
                    progress?.Report((i + 1) / (double)segments.Count);
                }
            }, cancellationToken);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Waits for a running synthesis to stop (it should already be cancelled) before freeing the model.</summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(5)))
            return;
        try
        {
            _model?.Dispose();
            _model = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public static float SpeechRateFor(SpeechRate rate) => rate switch
    {
        SpeechRate.ExtraSlow => 0.7f,
        SpeechRate.Slow => 0.85f,
        SpeechRate.Medium => 1f,
        SpeechRate.Fast => 1.2f,
        SpeechRate.ExtraFast => 1.4f,
        _ => throw new ArgumentOutOfRangeException(nameof(rate), rate, null),
    };

    private async Task<VoskModel> EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_model is not null)
            return _model;

        var model = await Task.Run(() => VoskModel.Load(options.ModelDirectory, options.Threads, cancellationToken), cancellationToken);
        if (_disposed)
        {
            model.Dispose();
            throw new OperationCanceledException(cancellationToken);
        }
        _model = model;
        return model;
    }

    private static int IndexOf(IReadOnlyList<string> speakers, string speaker)
    {
        for (var i = 0; i < speakers.Count; i++)
        {
            if (speakers[i] == speaker)
                return i;
        }
        throw new VoskException($"В модели Vosk нет голоса {speaker}");
    }
}
