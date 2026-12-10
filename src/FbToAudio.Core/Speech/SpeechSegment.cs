namespace FbToAudio.Core.Speech;

/// <summary>Either a piece of text to speak or a pause of <see cref="PauseMs"/> milliseconds.</summary>
public sealed record SpeechSegment(string? Text, int PauseMs)
{
    public static SpeechSegment Speak(string text) => new(text, 0);

    public static SpeechSegment Pause(int milliseconds) => new(null, milliseconds);
}

public enum SpeechRate
{
    ExtraSlow,
    Slow,
    Medium,
    Fast,
    ExtraFast,
}

public static class SpeechRateExtensions
{
    public static string ToSsml(this SpeechRate rate) => rate switch
    {
        SpeechRate.ExtraSlow => "x-slow",
        SpeechRate.Slow => "slow",
        SpeechRate.Medium => "medium",
        SpeechRate.Fast => "fast",
        SpeechRate.ExtraFast => "x-fast",
        _ => throw new ArgumentOutOfRangeException(nameof(rate), rate, null),
    };

    public static string DisplayName(this SpeechRate rate) => rate switch
    {
        SpeechRate.ExtraSlow => "Очень медленно",
        SpeechRate.Slow => "Медленно",
        SpeechRate.Medium => "Обычно",
        SpeechRate.Fast => "Быстро",
        SpeechRate.ExtraFast => "Очень быстро",
        _ => throw new ArgumentOutOfRangeException(nameof(rate), rate, null),
    };
}

public sealed record VoiceSettings(string Speaker, SpeechRate Rate);
