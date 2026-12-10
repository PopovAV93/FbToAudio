namespace FbToAudio.Core.Conversion;

public enum AudioFormat
{
    Wav,
    Mp3,
}

public static class AudioFormatExtensions
{
    public static string Extension(this AudioFormat format) => format switch
    {
        AudioFormat.Wav => ".wav",
        AudioFormat.Mp3 => ".mp3",
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };
}

public interface IMp3Encoder
{
    Task EncodeAsync(string wavPath, string mp3Path, int bitrateKbps, CancellationToken cancellationToken);
}

public sealed record AudioTags(string Title, string Album, string Artist, int Track, int TrackCount);

public interface IAudioTagger
{
    void Write(string path, AudioTags tags);
}
