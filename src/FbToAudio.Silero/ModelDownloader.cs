using FbToAudio.Core.IO;

namespace FbToAudio.Silero;

public static class ModelDownloader
{
    public static readonly Uri ModelUri = new("https://models.silero.ai/models/tts/ru/v5_6_ru.pt");

    public const string ModelFileName = "v5_6_ru.pt";

    /// <param name="progress">Fraction downloaded, from 0 to 1; stays at 0 if the server sends no length.</param>
    public static Task DownloadAsync(string path, IProgress<double>? progress, CancellationToken cancellationToken) =>
        FileDownloader.DownloadAsync(ModelUri, path, progress, cancellationToken);
}
