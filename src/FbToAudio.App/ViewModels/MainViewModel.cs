using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FbToAudio.App.Services;
using FbToAudio.Core.Books;
using FbToAudio.Core.Conversion;
using FbToAudio.Core.Speech;
using FbToAudio.Core.Text;
using FbToAudio.Silero;
using Microsoft.Win32;

namespace FbToAudio.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const string PreviewFallbackText = "Утро выдалось туманным, и старый замок на холме едва угадывался сквозь белую пелену.";

    private readonly MediaPlayer _player = new();
    private AppSettings _settings = SettingsStore.Load();
    private SileroEngine? _engine;
    private CancellationTokenSource? _cancellation;
    private Book? _book;
    private string? _previewFile;
    private int _warnings;

    public MainViewModel()
    {
        Speaker = Speakers.Contains(_settings.Speaker) ? _settings.Speaker : "kseniya";
        Rate = Rates.First(r => r.Rate == _settings.Rate);
        Format = _settings.Format;
        Mp3Bitrate = _settings.Mp3BitrateKbps;
        SkipExisting = _settings.SkipExisting;
        Status = "Выберите файл FB2";
        _player.MediaEnded += (_, _) => StopPlayback();
        _player.MediaFailed += (_, e) =>
        {
            StopPlayback();
            Status = $"Не удалось воспроизвести образец: {e.ErrorException.Message}";
        };
    }

    public ObservableCollection<ChapterItem> Chapters { get; } = [];

    public IReadOnlyList<string> Speakers { get; } = SileroEngine.DefaultSpeakers;

    public IReadOnlyList<RateOption> Rates { get; } =
        Enum.GetValues<SpeechRate>().Select(r => new RateOption(r, r.DisplayName())).ToList();

    public IReadOnlyList<AudioFormat> Formats { get; } = Enum.GetValues<AudioFormat>();

    public IReadOnlyList<int> Bitrates { get; } = [64, 96, 128, 192];

    public bool IsMp3 => Format == AudioFormat.Mp3;

    public bool IsIdle => !IsBusy;

    public bool HasBook => _book is not null;

    [ObservableProperty]
    private string _bookPath = "";

    [ObservableProperty]
    private string _bookInfo = "";

    [ObservableProperty]
    private string _speaker = "kseniya";

    [ObservableProperty]
    private RateOption _rate = null!;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMp3))]
    private AudioFormat _format;

    [ObservableProperty]
    private int _mp3Bitrate;

    [ObservableProperty]
    private string _outputFolder = "";

    [ObservableProperty]
    private string _baseName = "";

    [ObservableProperty]
    private bool _skipExisting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand), nameof(TogglePreviewCommand), nameof(CancelCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewActive))]
    [NotifyCanExecuteChangedFor(nameof(TogglePreviewCommand))]
    private bool _isPreviewSynthesizing;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPreviewActive))]
    [NotifyCanExecuteChangedFor(nameof(TogglePreviewCommand))]
    private bool _isPreviewPlaying;

    [ObservableProperty]
    private ChapterItem? _previewChapter;

    /// <summary>While true the preview button works as "Stop".</summary>
    public bool IsPreviewActive => IsPreviewSynthesizing || IsPreviewPlaying;

    [ObservableProperty]
    private string _status = "";

    [ObservableProperty]
    private double _chapterProgress;

    [ObservableProperty]
    private double _overallProgress;

    partial void OnFormatChanged(AudioFormat value) => UpdateFileNames();

    partial void OnBaseNameChanged(string value) => UpdateFileNames();

    [RelayCommand]
    private void BrowseBook()
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите книгу",
            Filter = "Книги FB2 (*.fb2; *.fb2.zip)|*.fb2;*.zip|Все файлы (*.*)|*.*",
            InitialDirectory = _settings.LastBookFolder ?? "",
        };
        if (dialog.ShowDialog() == true)
            LoadBook(dialog.FileName);
    }

    public void LoadBook(string path)
    {
        try
        {
            _book = Fb2Parser.Load(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Xml.XmlException or UnauthorizedAccessException)
        {
            MessageBox.Show($"Не удалось прочитать книгу:\n{e.Message}", "FB2", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        BookPath = path;
        BookInfo = string.IsNullOrEmpty(_book.AuthorsDisplay) ? _book.Title : $"{_book.AuthorsDisplay} — {_book.Title}";
        Chapters.Clear();
        foreach (var chapter in _book.Chapters)
            Chapters.Add(new ChapterItem(chapter));

        var folder = Path.GetDirectoryName(path)!;
        BaseName = _book.Title;
        OutputFolder = Path.Combine(folder, FileNamer.Sanitize(_book.Title));
        _settings = _settings with { LastBookFolder = folder };
        PreviewChapter = Chapters.FirstOrDefault(c => !c.Chapter.IsPreface) ?? Chapters.FirstOrDefault();
        UpdateFileNames();
        OnPropertyChanged(nameof(HasBook));
        Status = $"Глав: {_book.Chapters.Count}";
        ConvertCommand.NotifyCanExecuteChanged();
        TogglePreviewCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        var dialog = new OpenFolderDialog { Title = "Папка для аудиофайлов", InitialDirectory = Directory.Exists(OutputFolder) ? OutputFolder : "" };
        if (dialog.ShowDialog() == true)
            OutputFolder = dialog.FolderName;
    }

    [RelayCommand]
    private void SelectAll() => SetSelection(true);

    [RelayCommand]
    private void SelectNone() => SetSelection(false);

    [RelayCommand]
    private void EditDictionary() =>
        Process.Start(new ProcessStartInfo(AppPaths.DictionaryFile) { UseShellExecute = true });

    [RelayCommand]
    private void OpenOutputFolder()
    {
        if (Directory.Exists(OutputFolder))
            Process.Start(new ProcessStartInfo(OutputFolder) { UseShellExecute = true });
    }

    [RelayCommand(CanExecute = nameof(CanTogglePreview), AllowConcurrentExecutions = true)]
    private async Task TogglePreviewAsync()
    {
        if (IsPreviewPlaying)
        {
            StopPlayback();
            Status = "Прослушивание остановлено";
            return;
        }
        if (IsPreviewSynthesizing)
        {
            _cancellation?.Cancel();
            return;
        }

        IsPreviewSynthesizing = true;
        try
        {
            await RunAsync("Подготовка прослушивания…", async (engine, builder, token) =>
            {
                var blocks = PreviewChapter?.Chapter.Blocks ?? [new Block(BlockKind.Paragraph, PreviewFallbackText)];
                var segments = builder.Build(blocks).Take(6).ToList();
                var wav = Path.Combine(Path.GetTempPath(), $"fbtoaudio-preview-{Guid.NewGuid():N}.wav");

                Status = "Синтез образца…";
                await engine.SynthesizeAsync(segments, CurrentVoice(), wav, new Progress<double>(p => ChapterProgress = p), token);
                StopPlayback();
                _previewFile = wav;
                _player.Open(new Uri(wav));
                _player.Play();
                IsPreviewPlaying = true;
                Status = $"Воспроизведение: {PreviewChapter?.Title ?? "образец"} — {Speaker}, {Rate.Name.ToLowerInvariant()}";
            });
        }
        finally
        {
            IsPreviewSynthesizing = false;
        }
    }

    private bool CanTogglePreview() => IsPreviewActive || CanRun();

    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task ConvertAsync()
    {
        var selected = Chapters.Where(c => c.IsSelected).Select(c => c.Chapter).ToList();
        if (_book is null || selected.Count == 0)
        {
            Status = "Отметьте хотя бы одну главу";
            return;
        }
        if (string.IsNullOrWhiteSpace(OutputFolder))
        {
            Status = "Укажите папку для вывода";
            return;
        }

        SaveSettings();
        var book = _book;
        await RunAsync("Подготовка…", async (engine, builder, token) =>
        {
            var service = new ConversionService(engine, builder, new MediaFoundationMp3Encoder(), new TagLibAudioTagger());
            var options = new ConversionOptions(CurrentVoice(), OutputFolder, Format, Mp3Bitrate, BaseName, SkipExisting);
            var progress = new Progress<ConversionProgress>(p =>
            {
                ChapterProgress = p.ChapterFraction;
                OverallProgress = p.OverallFraction;
                Status = $"Файл {p.FileIndex + 1} из {p.FileCount}: {p.ChapterName}";
            });

            var watch = Stopwatch.StartNew();
            var results = await service.ConvertAsync(book, selected, options, progress, token);
            var created = results.Count(r => r.Outcome == ChapterOutcome.Created);
            var skipped = results.Count(r => r.Outcome == ChapterOutcome.SkippedExisting);
            Status = $"Готово за {watch.Elapsed:h\\:mm\\:ss}: создано {created}, пропущено готовых {skipped}"
                + (_warnings > 0 ? $", не озвучено фрагментов: {_warnings}" : "");
        });
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cancellation?.Cancel();

    private bool CanRun() => !IsBusy && _book is not null;

    private async Task RunAsync(string startStatus, Func<SileroEngine, SegmentBuilder, CancellationToken, Task> action)
    {
        IsBusy = true;
        ChapterProgress = 0;
        OverallProgress = 0;
        _warnings = 0;
        Status = startStatus;
        _cancellation = new CancellationTokenSource();
        try
        {
            var engine = await GetEngineAsync(_cancellation.Token);
            var builder = new SegmentBuilder(new TextNormalizer(ReplacementDictionary.LoadOrEmpty(AppPaths.DictionaryFile)));
            await action(engine, builder, _cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Status = "Отменено";
        }
        catch (Exception e) when (e is SileroException or IOException or HttpRequestException or InvalidOperationException or UnauthorizedAccessException)
        {
            Status = "Ошибка";
            MessageBox.Show(e.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _cancellation.Dispose();
            _cancellation = null;
            IsBusy = false;
        }
    }

    private async Task<SileroEngine> GetEngineAsync(CancellationToken token)
    {
        if (_engine is not null)
            return _engine;

        var model = AppPaths.ExistingModel ?? await DownloadModelAsync(token);
        var engine = new SileroEngine(new SileroOptions(AppPaths.Python(_settings.PythonPath), AppPaths.WorkerScript, model));
        engine.Warning += _ => Interlocked.Increment(ref _warnings);

        Status = "Загрузка модели Silero…";
        await engine.StartAsync(token);
        _engine = engine;
        return engine;
    }

    private async Task<string> DownloadModelAsync(CancellationToken token)
    {
        var answer = MessageBox.Show(
            $"Модель Silero не найдена. Скачать её (около 140 МБ)?\n\n{ModelDownloader.ModelUri}",
            "Модель Silero", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer != MessageBoxResult.Yes)
            throw new OperationCanceledException();

        Status = "Загрузка модели Silero (≈140 МБ)…";
        await ModelDownloader.DownloadAsync(AppPaths.DownloadedModel, new Progress<double>(p => OverallProgress = p), token);
        OverallProgress = 0;
        return AppPaths.DownloadedModel;
    }

    private VoiceSettings CurrentVoice() => new(Speaker, Rate.Rate);

    private void SetSelection(bool selected)
    {
        foreach (var chapter in Chapters)
            chapter.IsSelected = selected;
    }

    private void UpdateFileNames()
    {
        if (_book is null)
            return;
        var options = new ConversionOptions(CurrentVoice(), OutputFolder, Format, Mp3Bitrate, BaseName, SkipExisting);
        foreach (var item in Chapters)
            item.FileName = ConversionService.FileNameFor(_book, item.Chapter, options);
    }

    public void SaveSettings()
    {
        _settings = _settings with
        {
            Speaker = Speaker,
            Rate = Rate.Rate,
            Format = Format,
            Mp3BitrateKbps = Mp3Bitrate,
            SkipExisting = SkipExisting,
        };
        SettingsStore.Save(_settings);
    }

    public void StopPlayback()
    {
        _player.Close();
        IsPreviewPlaying = false;
        DeletePreviewFile();
    }

    private void DeletePreviewFile()
    {
        if (_previewFile is null)
            return;
        try
        {
            File.Delete(_previewFile);
        }
        catch (IOException)
        {
        }
        _previewFile = null;
    }

    /// <summary>Stops the Silero worker; safe to call off the UI thread.</summary>
    public async ValueTask DisposeAsync()
    {
        _cancellation?.Cancel();
        if (_engine is not null)
            await _engine.DisposeAsync();
    }
}
