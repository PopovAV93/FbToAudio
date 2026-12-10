using System.IO;
using FbToAudio.Silero;

namespace FbToAudio.App.Services;

/// <summary>
/// Portable layout: python\ (embeddable Python with torch), worker\, models\ and dictionary.txt next to the exe.
/// </summary>
public static class AppPaths
{
    public static string BaseDirectory { get; } = AppContext.BaseDirectory;

    public static string UserDataDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FbToAudio");

    public static string SettingsFile => Path.Combine(UserDataDirectory, "settings.json");

    public static string DictionaryFile => Path.Combine(BaseDirectory, "dictionary.txt");

    public static string WorkerScript => Path.Combine(BaseDirectory, "worker", "silero_worker.py");

    public static string BundledModel => Path.Combine(BaseDirectory, "models", ModelDownloader.ModelFileName);

    public static string DownloadedModel => Path.Combine(UserDataDirectory, "models", ModelDownloader.ModelFileName);

    public static string? ExistingModel =>
        File.Exists(BundledModel) ? BundledModel : File.Exists(DownloadedModel) ? DownloadedModel : null;

    public static string Python(string? configured)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;

        var bundled = Path.Combine(BaseDirectory, "python", "python.exe");
        return File.Exists(bundled) ? bundled : "python";
    }
}
