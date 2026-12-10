using System.IO.Compression;
using FbToAudio.Core.IO;

namespace FbToAudio.Vosk;

public static class VoskModelDownloader
{
    public const string ModelName = "vosk-model-tts-ru-0.9-multi";

    public const string DisplayVersion = "0.9";

    public static readonly Uri ModelUri = new($"https://alphacephei.com/vosk/models/{ModelName}.zip");

    /// <summary>Downloads and unpacks the model into <paramref name="modelDirectory"/>.</summary>
    /// <param name="progress">Fraction downloaded, from 0 to 1.</param>
    public static async Task DownloadAsync(string modelDirectory, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        modelDirectory = Path.GetFullPath(modelDirectory);
        var zip = modelDirectory + ".zip";
        var unpacked = modelDirectory + ".unpacking";
        try
        {
            await FileDownloader.DownloadAsync(ModelUri, zip, progress, cancellationToken);
            DeleteDirectory(unpacked);
            await Task.Run(() => ZipFile.ExtractToDirectory(zip, unpacked), cancellationToken);
            Install(FindModelDirectory(unpacked), modelDirectory);
        }
        finally
        {
            TryDelete(() => File.Delete(zip));
            TryDelete(() => DeleteDirectory(unpacked));
        }
    }

    /// <summary>Copies a user-picked model folder (or a folder that contains one) to <paramref name="modelDirectory"/>.</summary>
    public static void InstallFrom(string sourceDirectory, string modelDirectory)
    {
        var source = Path.GetFullPath(FindModelDirectory(sourceDirectory));
        modelDirectory = Path.GetFullPath(modelDirectory);
        if (source.Equals(modelDirectory, StringComparison.OrdinalIgnoreCase))
            return;

        var staging = modelDirectory + ".copying";
        try
        {
            DeleteDirectory(staging);
            CopyDirectory(source, staging);
            Install(staging, modelDirectory);
        }
        finally
        {
            TryDelete(() => DeleteDirectory(staging));
        }
    }

    private static string FindModelDirectory(string directory)
    {
        if (VoskModel.IsModelDirectory(directory))
            return directory;
        return Directory.EnumerateDirectories(directory, "*", SearchOption.AllDirectories).FirstOrDefault(VoskModel.IsModelDirectory)
            ?? throw new VoskException($"В папке нет модели Vosk (нужны {string.Join(", ", VoskModel.RequiredFiles)}, а также bert\\model.onnx или bert\\model.int8.onnx): {directory}");
    }

    private static void Install(string source, string target)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(target)!);
        DeleteDirectory(target);
        Directory.Move(source, target);
    }

    private static void CopyDirectory(string source, string target)
    {
        foreach (var directory in Directory.EnumerateDirectories(source, "*", SearchOption.AllDirectories))
            Directory.CreateDirectory(Path.Combine(target, Path.GetRelativePath(source, directory)));
        Directory.CreateDirectory(target);
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            File.Copy(file, Path.Combine(target, Path.GetRelativePath(source, file)), overwrite: true);
    }

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }

    private static void TryDelete(Action delete)
    {
        try
        {
            delete();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
        }
    }
}
