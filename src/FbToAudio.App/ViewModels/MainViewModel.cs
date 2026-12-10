using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Reflection;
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
using FbToAudio.Vosk;
using Microsoft.Win32;

namespace FbToAudio.App.ViewModels;

public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private const string PreviewFallbackText = "Утро выдалось туманным, и старый замок на холме едва угадывался сквозь белую пелену.";

    private readonly MediaPlayer _player = new();
    private readonly CancellationTokenSource _shutdown = new();
    private Task _activeWork = Task.CompletedTask;
    private AppSettings _settings = SettingsStore.Load();
    private SileroEngine? _silero;
    private VoskEngine? _vosk;
    private string _sileroSpeaker;
    private string _voskSpeaker;
    private CancellationTokenSource? _cancellation;
    private Book? _book;
    private string? _previewFile;
    private int _warnings;
    private bool _isShuttingDown;
    private bool _inStopPlayback;

    public MainViewModel()
    {
        _sileroSpeaker = _settings.Speaker;
        _voskSpeaker = _settings.VoskSpeaker;
        Engine = Engines.FirstOrDefault(e => e.Kind == _settings.Engine) ?? Engines[0];
        Rate = Rates.First(r => r.Rate == _settings.Rate);
        Format = _settings.Format;
        Mp3Bitrate = _settings.Mp3BitrateKbps;
        SkipExisting = _settings.SkipExisting;
        Status = "Выберите файл FB2";
        _player.MediaEnded += (_, _) => RunOnPlayerThread(StopPlayback);
        _player.MediaFailed += (_, e) => RunOnPlayerThread(() =>
        {
            StopPlayback();
            Status = $"Не удалось воспроизвести образец: {e.ErrorException.Message}";
        });
        RefreshModelLabel();
    }

    private string _modelVersion = "—";
    private string? _newerModelVersion;

    public string AppInfoLine { get; } = BuildAppInfoLine();

    private static string BuildAppInfoLine()
    {
        var assembly = typeof(MainViewModel).Assembly;
        var version = assembly.GetName().Version?.ToString() ?? "";
        var copyright = assembly.GetCustomAttribute<AssemblyCopyrightAttribute>()?.Copyright ?? "";
        return $"FbToAudio {version} · {copyright}";
    }

    public string ModelStatusLine => _newerModelVersion is null || IsVosk
        ? $"Модель: {_modelVersion}"
        : $"Модель: {_modelVersion}. Вышла новая модель: {_newerModelVersion}.";

    public bool IsVosk => Engine?.Kind == TtsEngineKind.Vosk;

    public bool HasModel => IsVosk ? AppPaths.ExistingVoskModel is not null : AppPaths.ExistingModel is not null;

    public void RefreshModelLabel()
    {
        _modelVersion = !HasModel ? "—"
            : IsVosk ? $"Vosk {VoskModelDownloader.DisplayVersion}"
            : $"Silero {ModelCatalog.CurrentDisplayVersion}";
        OnPropertyChanged(nameof(ModelStatusLine));
    }

    /// <summary>Asks to download or pick a model for the selected engine when none is installed. Returns false if the user declines.</summary>
    public async Task<bool> EnsureModelAsync()
    {
        if (_isShuttingDown)
            return false;
        if (HasModel)
        {
            RefreshModelLabel();
            return true;
        }

        var vosk = IsVosk;
        var title = vosk ? "Модель Vosk" : "Модель Silero";
        IsBusy = true;
        try
        {
            while (!_isShuttingDown)
            {
                var choice = vosk
                    ? ModelPromptWindow.Ask(Application.Current.MainWindow, title,
                        "Модель Vosk не найдена. Скачайте её (около 780 МБ, после распаковки около 940 МБ) или укажите папку с моделью — она будет скопирована в папку приложения.",
                        "Указать папку…")
                    : ModelPromptWindow.Ask(Application.Current.MainWindow, title,
                        "Модель Silero не найдена. Скачайте её (около 140 МБ) или укажите файл .pt — он будет скопирован в папку приложения.",
                        "Указать файл…");
                switch (choice)
                {
                    case ModelPromptChoice.Cancel:
                        return false;
                    case ModelPromptChoice.Download:
                        try
                        {
                            await (vosk ? DownloadVoskModelAsync(_shutdown.Token) : DownloadModelAsync(_shutdown.Token));
                            RefreshModelLabel();
                            return true;
                        }
                        catch (OperationCanceledException)
                        {
                            return false;
                        }
                        catch (Exception e) when (e is SileroException or VoskException or IOException or HttpRequestException
                                                      or UnauthorizedAccessException or InvalidDataException)
                        {
                            MessageBox.Show(e.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                        break;
                    case ModelPromptChoice.Browse:
                        try
                        {
                            if (!await InstallPickedModelAsync(vosk))
                                break;
                            RefreshModelLabel();
                            return true;
                        }
                        catch (Exception e) when (e is VoskException or IOException or UnauthorizedAccessException)
                        {
                            MessageBox.Show(e.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
                        }
                        break;
                }
            }

            return false;
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <returns>False if the user closed the picker.</returns>
    private async Task<bool> InstallPickedModelAsync(bool vosk)
    {
        if (!vosk)
        {
            var file = new OpenFileDialog
            {
                Title = "Файл модели Silero",
                Filter = "Модель Silero (*.pt)|*.pt|Все файлы (*.*)|*.*",
            };
            if (file.ShowDialog() != true)
                return false;
            AppPaths.InstallLocalModel(file.FileName);
            return true;
        }

        var folder = new OpenFolderDialog { Title = "Папка с моделью Vosk (config.json, model.onnx, dictionary, bert)" };
        if (folder.ShowDialog() != true)
            return false;
        Status = "Копирование модели Vosk…";
        var copy = Task.Run(() => VoskModelDownloader.InstallFrom(folder.FolderName, AppPaths.DownloadedVoskModel));
        _activeWork = copy;
        await copy;
        Status = "Модель Vosk установлена";
        return true;
    }

    public async Task LookForNewerModelAsync()
    {
        if (AppPaths.ExistingModel is null)
            return;
        try
        {
            var newer = await ModelCatalog.FindNewerDisplayVersionAsync(_shutdown.Token);
            if (newer is null)
                return;
            _newerModelVersion = newer;
            OnPropertyChanged(nameof(ModelStatusLine));
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex);
        }
    }

    public ObservableCollection<ChapterItem> Chapters { get; } = [];

    public IReadOnlyList<EngineOption> Engines { get; } =
        [new(TtsEngineKind.Silero, "Silero"), new(TtsEngineKind.Vosk, "Vosk")];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsVosk))]
    private EngineOption _engine = null!;

    [ObservableProperty]
    private IReadOnlyList<string> _speakers = SileroEngine.DefaultSpeakers;

    // Voices trained on data without a stated license are kept out of release builds.
    private static readonly IReadOnlyList<string> VoskSpeakers = VoskEngine.Voices
#if !DEBUG
        .Where(v => !v.LicenseUnclear)
#endif
        .Select(v => v.Name)
        .ToList();

    partial void OnEngineChanged(EngineOption value)
    {
        var vosk = value.Kind == TtsEngineKind.Vosk;
        Speakers = vosk ? VoskSpeakers : SileroEngine.DefaultSpeakers;
        var remembered = vosk ? _voskSpeaker : _sileroSpeaker;
        Speaker = Speakers.Contains(remembered) ? remembered : vosk ? "Наталья" : "kseniya";
        RefreshModelLabel();
        ReleaseInactiveEngine();
    }

    partial void OnSpeakerChanged(string value)
    {
        // The combo box clears its selection while the speaker list is being swapped.
        if (string.IsNullOrEmpty(value) || !Speakers.Contains(value))
            return;
        if (IsVosk)
            _voskSpeaker = value;
        else
            _sileroSpeaker = value;
    }

    /// <summary>Each engine keeps its model in memory (Vosk about 1.5 GB), so the one not in use is stopped.</summary>
    private void ReleaseInactiveEngine()
    {
        IAsyncDisposable? inactive = null;
        if (IsVosk && _silero is not null)
        {
            inactive = _silero;
            _silero = null;
        }
        else if (!IsVosk && _vosk is not null)
        {
            inactive = _vosk;
            _vosk = null;
        }
        if (inactive is not null)
            _ = inactive.DisposeAsync().AsTask();
    }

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
    [NotifyCanExecuteChangedFor(nameof(ConvertCommand), nameof(TogglePreviewCommand), nameof(CancelCommand), nameof(OpenUnstressedWordsCommand))]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsNotConverting))]
    private bool _isConverting;

    public bool IsNotConverting => !IsConverting;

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
        OpenUnstressedWordsCommand.NotifyCanExecuteChanged();

        // Without the model installed the list is made when the user opens it and agrees to download.
        if (IsVosk && HasModel)
            _ = UpdateUnstressedWordsAsync();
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
        Process.Start(new ProcessStartInfo(AppPaths.DictionaryFile(Engine.Kind)) { UseShellExecute = true });

    /// <summary>Opens the book's list of words without stress, making it first if needed.</summary>
    [RelayCommand(CanExecute = nameof(CanRun))]
    private async Task OpenUnstressedWordsAsync()
    {
        if (_book is null || !IsVosk)
            return;

        var path = AppPaths.UnstressedWordsFile(BookPath);
        if (!File.Exists(path))
        {
            if (!await EnsureModelAsync())
                return;
            await UpdateUnstressedWordsAsync();
            if (!File.Exists(path))
                return;
        }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    /// <summary>Appends words of the whole book that Vosk would read without stress to the book's list.</summary>
    private async Task UpdateUnstressedWordsAsync()
    {
        if (_book is null || IsBusy)
            return;

        var book = _book;
        var path = AppPaths.UnstressedWordsFile(BookPath);
        await RunAsync("Поиск слов без ударения…", async (engine, builder, token) =>
        {
            var phrases = await Task.Run(() => book.Chapters
                .SelectMany(c => builder.Build(c))
                .Select(s => s.Text)
                .OfType<string>()
                .ToList(), token);
            Status = "Поиск слов без ударения…";
            var words = await ((VoskEngine)engine).FindUnstressedWordsAsync(phrases, token);
            var added = await Task.Run(() => UnstressedWordsFile.Update(path, book.Title, words), token);
            Status = $"Глав: {book.Chapters.Count}. Слов без ударения: {words.Count}"
                     + (added > 0 && added < words.Count ? $", новых: {added}" : "");
        });
    }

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

        if (!await EnsureModelAsync())
            return;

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

        if (!await EnsureModelAsync())
            return;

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
        }, converting: true);
    }

    [RelayCommand(CanExecute = nameof(IsBusy))]
    private void Cancel() => _cancellation?.Cancel();

    private bool CanRun() => !IsBusy && _book is not null;

    private async Task RunAsync(
        string startStatus,
        Func<ITtsEngine, SegmentBuilder, CancellationToken, Task> action,
        bool converting = false)
    {
        IsBusy = true;
        IsConverting = converting;
        ChapterProgress = 0;
        OverallProgress = 0;
        _warnings = 0;
        Status = startStatus;
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _activeWork = done.Task;
        _cancellation = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        try
        {
            var kind = Engine.Kind;
            var engine = await GetEngineAsync(_cancellation.Token);
            // The book's stress marks go first so they override the shared dictionary.
            var dictionary = ReplacementDictionary.LoadOrEmpty(
                HasBook ? [AppPaths.UnstressedWordsFile(BookPath), AppPaths.DictionaryFile(kind)] : [AppPaths.DictionaryFile(kind)]);
            var builder = new SegmentBuilder(new TextNormalizer(dictionary, keepWordHyphens: kind == TtsEngineKind.Vosk));
            await action(engine, builder, _cancellation.Token);
        }
        catch (OperationCanceledException)
        {
            Status = "Отменено";
        }
        catch (Exception e) when (e is SileroException or VoskException or IOException or HttpRequestException
                                      or InvalidOperationException or UnauthorizedAccessException or OutOfMemoryException)
        {
            Status = "Ошибка";
            if (!_isShuttingDown)
                MessageBox.Show(e.Message, "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            var cancellation = _cancellation;
            _cancellation = null;
            try
            {
                // Cancel() may resume this method inline; disposing the source from that stack throws.
                cancellation?.Dispose();
            }
            catch (ObjectDisposedException)
            {
            }
            IsConverting = false;
            IsBusy = false;
            done.TrySetResult();
        }
    }

    private async Task<ITtsEngine> GetEngineAsync(CancellationToken token)
    {
        if (IsVosk)
        {
            if (_vosk is not null)
                return _vosk;

            var directory = AppPaths.ExistingVoskModel ?? throw new InvalidOperationException("Модель Vosk не найдена");
            var vosk = new VoskEngine(new VoskOptions(directory));
            vosk.Warning += _ => Interlocked.Increment(ref _warnings);
            Status = "Загрузка модели Vosk…";
            try
            {
                await vosk.StartAsync(token);
            }
            catch
            {
                await vosk.DisposeAsync();
                throw;
            }
            _vosk = vosk;
            return vosk;
        }

        if (_silero is not null)
            return _silero;

        var model = AppPaths.ExistingModel ?? throw new InvalidOperationException("Модель Silero не найдена");
        var engine = new SileroEngine(new SileroOptions(AppPaths.Python(_settings.PythonPath), AppPaths.WorkerScript, model));
        engine.Warning += _ => Interlocked.Increment(ref _warnings);

        Status = "Загрузка модели Silero…";
        await engine.StartAsync(token);
        _silero = engine;
        return engine;
    }

    private async Task DownloadModelAsync(CancellationToken token)
    {
        Status = "Загрузка модели Silero (≈140 МБ)…";
        var download = ModelDownloader.DownloadAsync(AppPaths.DownloadedModel, new Progress<double>(p => OverallProgress = p), token);
        _activeWork = download;
        await download;
        OverallProgress = 0;
    }

    private async Task DownloadVoskModelAsync(CancellationToken token)
    {
        Status = "Загрузка модели Vosk (≈780 МБ)…";
        var download = VoskModelDownloader.DownloadAsync(AppPaths.DownloadedVoskModel, new Progress<double>(p =>
        {
            OverallProgress = p;
            if (p >= 1)
                Status = "Распаковка модели Vosk…";
        }), token);
        _activeWork = download;
        await download;
        OverallProgress = 0;
        Status = "Модель Vosk установлена";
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
            Engine = Engine.Kind,
            Speaker = _sileroSpeaker,
            VoskSpeaker = _voskSpeaker,
            Rate = Rate.Rate,
            Format = Format,
            Mp3BitrateKbps = Mp3Bitrate,
            SkipExisting = SkipExisting,
        };
        SettingsStore.Save(_settings);
    }

    private void RunOnPlayerThread(Action action)
    {
        if (_player.Dispatcher.CheckAccess())
        {
            action();
            return;
        }

        try
        {
            _player.Dispatcher.BeginInvoke(action);
        }
        catch (InvalidOperationException)
        {
        }
    }

    public void StopPlayback()
    {
        if (_inStopPlayback)
            return;

        _inStopPlayback = true;
        try
        {
            _player.Close();
            IsPreviewPlaying = false;
            DeletePreviewFile();
        }
        finally
        {
            _inStopPlayback = false;
        }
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

    /// <summary>Cancels in-flight work and stops the engines. Call on the UI thread: cancellation resumes playback code that touches <see cref="MediaPlayer"/>.</summary>
    public async ValueTask DisposeAsync()
    {
        _isShuttingDown = true;
        _shutdown.Cancel();

        // Let cancelled work unwind (it deletes its partial files) before the engines are stopped.
        await Task.WhenAny(_activeWork, Task.Delay(TimeSpan.FromSeconds(5)));

        var silero = _silero;
        var vosk = _vosk;
        _silero = null;
        _vosk = null;
        if (silero is not null)
            await silero.DisposeAsync();
        if (vosk is not null)
            await vosk.DisposeAsync();
    }
}
