using System.IO;
using System.Text.Json;
using FbToAudio.Core.Conversion;
using FbToAudio.Core.Speech;

namespace FbToAudio.App.Services;

public enum TtsEngineKind
{
    Silero,
    Vosk,
}

public sealed record AppSettings
{
    public string? LastBookFolder { get; init; }
    public TtsEngineKind Engine { get; init; } = TtsEngineKind.Silero;
    public string Speaker { get; init; } = "kseniya";
    public string VoskSpeaker { get; init; } = "female_0";
    public SpeechRate Rate { get; init; } = SpeechRate.Medium;
    public AudioFormat Format { get; init; } = AudioFormat.Mp3;
    public int Mp3BitrateKbps { get; init; } = 96;
    public bool SkipExisting { get; init; } = true;

    /// <summary>Overrides the bundled python\python.exe, e.g. for running from source.</summary>
    public string? PythonPath { get; init; }
}

public static class SettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public static AppSettings Load()
    {
        try
        {
            return File.Exists(AppPaths.SettingsFile)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(AppPaths.SettingsFile), JsonOptions) ?? new()
                : new();
        }
        catch (Exception e) when (e is IOException or JsonException)
        {
            return new();
        }
    }

    public static void Save(AppSettings settings)
    {
        try
        {
            Directory.CreateDirectory(AppPaths.UserDataDirectory);
            File.WriteAllText(AppPaths.SettingsFile, JsonSerializer.Serialize(settings, JsonOptions));
        }
        catch (IOException)
        {
        }
    }
}
