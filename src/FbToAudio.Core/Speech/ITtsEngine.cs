namespace FbToAudio.Core.Speech;

public interface ITtsEngine
{
    /// <summary>Synthesizes the segments into a mono 16-bit WAV file at <paramref name="wavPath"/>.</summary>
    /// <param name="progress">Fraction of segments done, from 0 to 1.</param>
    Task SynthesizeAsync(
        IReadOnlyList<SpeechSegment> segments,
        VoiceSettings voice,
        string wavPath,
        IProgress<double>? progress,
        CancellationToken cancellationToken);
}
