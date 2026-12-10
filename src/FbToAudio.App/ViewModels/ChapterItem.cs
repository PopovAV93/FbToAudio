using CommunityToolkit.Mvvm.ComponentModel;
using FbToAudio.Core.Books;

namespace FbToAudio.App.ViewModels;

public sealed partial class ChapterItem(Chapter chapter) : ObservableObject
{
    private const double CharsPerMinuteAtMediumRate = 850;

    public Chapter Chapter { get; } = chapter;

    public int Number => Chapter.Number;

    public string Title => Chapter.FullTitle;

    public string NumberedTitle => $"{Number}. {Title}";

    public string Duration => $"≈ {Math.Max(1, Math.Round(Chapter.CharCount / CharsPerMinuteAtMediumRate))} мин";

    [ObservableProperty]
    private bool _isSelected = true;

    [ObservableProperty]
    private string _fileName = "";
}

public sealed record RateOption(Core.Speech.SpeechRate Rate, string Name);

public sealed record EngineOption(Services.TtsEngineKind Kind, string Name);
