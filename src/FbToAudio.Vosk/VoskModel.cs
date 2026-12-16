using System.Text.Json;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using Microsoft.ML.Tokenizers;

namespace FbToAudio.Vosk;

public sealed class VoskException(string message) : Exception(message);

/// <summary>
/// A vosk-tts model folder (config.json, dictionary, model.onnx, bert\): the acoustic model plus
/// ruBERT, whose per-word embeddings drive intonation.
/// </summary>
public sealed class VoskModel : IDisposable
{
    private const string SupportedModelType = "multistream_v1";
    private const int BertSize = 768;

    private readonly InferenceSession _acoustic;
    private readonly InferenceSession _bert;
    private readonly BertTokenizer _tokenizer;
    private readonly string[] _vocabulary;
    private readonly VoskLexicon _lexicon;
    private readonly Dictionary<string, long> _phonemeIds;
    private readonly float _noiseLevel;
    private readonly float _durationNoiseLevel;

    private VoskModel(
        InferenceSession acoustic, InferenceSession bert, BertTokenizer tokenizer, string[] vocabulary,
        VoskLexicon lexicon, Dictionary<string, long> phonemeIds, IReadOnlyList<string> speakers,
        int sampleRate, float noiseLevel, float durationNoiseLevel)
    {
        _acoustic = acoustic;
        _bert = bert;
        _tokenizer = tokenizer;
        _vocabulary = vocabulary;
        _lexicon = lexicon;
        _phonemeIds = phonemeIds;
        Speakers = speakers;
        SampleRate = sampleRate;
        _noiseLevel = noiseLevel;
        _durationNoiseLevel = durationNoiseLevel;
    }

    public static string[] RequiredFiles { get; } =
        ["config.json", "dictionary", "model.onnx", Path.Combine("bert", "vocab.txt")];

    /// <summary>Speaker names in id order.</summary>
    public IReadOnlyList<string> Speakers { get; }

    public int SampleRate { get; }

    public static bool IsModelDirectory(string directory) =>
        RequiredFiles.All(f => File.Exists(Path.Combine(directory, f))) && HasBert(directory);

    private static bool HasBert(string directory) =>
        File.Exists(Path.Combine(directory, "bert", "model.int8.onnx"))
        || File.Exists(Path.Combine(directory, "bert", "model.onnx"));

    /// <summary>
    /// bert\model.int8.onnx when it sits next to the original, otherwise bert\model.onnx.
    /// The int8 copy is the same ruBERT with weights quantized; listening samples showed almost no change.
    /// </summary>
    public static string BertModelFile(string directory)
    {
        var quantized = Path.Combine(directory, "bert", "model.int8.onnx");
        return File.Exists(quantized) ? quantized : Path.Combine(directory, "bert", "model.onnx");
    }

    /// <param name="bertModelPath">Replaces bert\model.onnx, for example with an int8 copy. The tokenizer stays the model's own.</param>
    public static VoskModel Load(string directory, int threads, CancellationToken cancellationToken = default, string? bertModelPath = null)
    {
        var missing = RequiredFiles.FirstOrDefault(f => !File.Exists(Path.Combine(directory, f)));
        if (missing is not null)
            throw new VoskException($"В папке модели Vosk нет файла {missing}: {directory}");
        if (bertModelPath is null && !HasBert(directory))
            throw new VoskException($"В папке модели Vosk нет BERT (bert\\model.onnx или bert\\model.int8.onnx): {directory}");
        if (bertModelPath is not null && !File.Exists(bertModelPath))
            throw new VoskException($"Файл BERT не найден: {bertModelPath}");

        using var config = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "config.json")));
        var root = config.RootElement;
        var modelType = root.TryGetProperty("model_type", out var type) ? type.GetString() : null;
        if (modelType != SupportedModelType)
            throw new VoskException($"Неподдерживаемый тип модели Vosk: {modelType ?? "не указан"} (нужен {SupportedModelType})");

        var phonemeIds = root.GetProperty("phoneme_id_map").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetInt64());
        var speakers = root.GetProperty("speaker_id_map").EnumerateObject()
            .OrderBy(p => p.Value.GetInt32()).Select(p => p.Name).ToList();
        var inference = root.GetProperty("inference");
        var sampleRate = root.GetProperty("audio").GetProperty("sample_rate").GetInt32();

        var lexicon = VoskLexicon.Open(Path.Combine(directory, "dictionary"), cancellationToken);
        var vocabularyPath = Path.Combine(directory, "bert", "vocab.txt");
        var vocabulary = File.ReadAllLines(vocabularyPath);
        var tokenizer = BertTokenizer.Create(vocabularyPath, new BertOptions
        {
            LowerCaseBeforeTokenization = false,
            RemoveNonSpacingMarks = false,
        });

        cancellationToken.ThrowIfCancellationRequested();
        using var options = new SessionOptions { IntraOpNumThreads = threads, InterOpNumThreads = 1 };
        InferenceSession? acoustic = null;
        try
        {
            acoustic = new InferenceSession(Path.Combine(directory, "model.onnx"), options);
            var bert = new InferenceSession(bertModelPath ?? BertModelFile(directory), options);
            return new VoskModel(acoustic, bert, tokenizer, vocabulary, lexicon, phonemeIds, speakers, sampleRate,
                inference.TryGetProperty("noise_level", out var noise) ? noise.GetSingle() : 0.8f,
                inference.TryGetProperty("duration_noise_level", out var duration) ? duration.GetSingle() : 0.8f);
        }
        catch (OnnxRuntimeException e)
        {
            acoustic?.Dispose();
            lexicon.Dispose();
            throw new VoskException($"Не удалось загрузить модель Vosk из {directory}: {e.Message}");
        }
        catch
        {
            acoustic?.Dispose();
            lexicon.Dispose();
            throw;
        }
    }

    /// <summary>A hyphenated word missing from the dictionary is read part by part so each part keeps its stress.</summary>
    public string? Lookup(string word)
    {
        var phonemes = _lexicon.Find(word);
        if (phonemes is not null || !word.Contains('-'))
            return phonemes;

        var parts = word.Split('-', StringSplitOptions.RemoveEmptyEntries);
        return parts.Length > 1
            ? string.Join(" ", parts.Select(p => _lexicon.Find(p) ?? VoskPhonemizer.Convert(p)))
            : null;
    }

    /// <summary>
    /// True if the word would be read without stress: it has no "+", is not in the dictionary and
    /// has a part of several syllables that is not there either.
    /// </summary>
    public bool LacksStress(string word) =>
        !word.Contains('+') && _lexicon.Find(word) is null
        && word.Split('-', StringSplitOptions.RemoveEmptyEntries)
            .Any(p => _lexicon.Find(p) is null && p.Count(c => "аеёиоуыэюя".Contains(c)) > 1);

    /// <summary>Synthesizes one phrase into 16-bit samples at <see cref="SampleRate"/>.</summary>
    /// <param name="speechRate">1 is normal; larger is faster.</param>
    public short[] Synthesize(
        string text, int speakerId, float speechRate,
        float? noiseLevel = null, float? durationNoiseLevel = null, CancellationToken cancellationToken = default)
    {
        text = VoskPhonemizer.Prepare(text);
        var frames = VoskPhonemizer.Phonemize(text, Lookup, _phonemeIds);
        var bert = WordEmbeddings(text.Replace("+", ""), cancellationToken);

        var count = frames.Count;
        var input = new long[5 * count];
        var embeddings = new float[BertSize * count];
        var bertRows = bert.Length / BertSize;
        for (var n = 0; n < count; n++)
        {
            var frame = frames[n];
            input[n] = frame.Phoneme;
            input[count + n] = frame.Punctuation;
            input[2 * count + n] = frame.InQuote;
            input[3 * count + n] = frame.LastPunctuation;
            input[4 * count + n] = frame.LastSentencePunctuation;
            var row = Math.Min(frame.BertWord, bertRows - 1) * BertSize;
            for (var d = 0; d < BertSize; d++)
                embeddings[d * count + n] = bert[row + d];
        }

        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input", new DenseTensor<long>(input, [1, 5, count])),
            NamedOnnxValue.CreateFromTensor("input_lengths", new DenseTensor<long>(new long[] { count }, [1])),
            NamedOnnxValue.CreateFromTensor("scales", new DenseTensor<float>(
                new[] { noiseLevel ?? _noiseLevel, 1f / speechRate, durationNoiseLevel ?? _durationNoiseLevel }, [3])),
            NamedOnnxValue.CreateFromTensor("sid", new DenseTensor<long>(new long[] { speakerId }, [1])),
            NamedOnnxValue.CreateFromTensor("bert", new DenseTensor<float>(embeddings, [1, BertSize, count])),
        };

        using var results = Run(_acoustic, inputs, cancellationToken);
        var wav = results.First(r => r.Name == "wav").AsTensor<float>().ToDenseTensor().Buffer.Span;
        var samples = new short[wav.Length];
        for (var i = 0; i < wav.Length; i++)
            samples[i] = (short)Math.Clamp(wav[i] * 32767f, -32767f, 32767f);
        return samples;
    }

    /// <summary>ruBERT output rows for [CLS], each word's first sub-token and [SEP]; punctuation tokens are skipped.</summary>
    /// <returns>Row-major [words, 768].</returns>
    internal float[] WordEmbeddings(string text, CancellationToken cancellationToken = default)
    {
        var ids = TokenIds(text);
        var length = ids.Count;
        var inputs = new List<NamedOnnxValue>
        {
            NamedOnnxValue.CreateFromTensor("input_ids", new DenseTensor<long>(ids.Select(i => (long)i).ToArray(), [1, length])),
            NamedOnnxValue.CreateFromTensor("attention_mask", new DenseTensor<long>(Enumerable.Repeat(1L, length).ToArray(), [1, length])),
            NamedOnnxValue.CreateFromTensor("token_type_ids", new DenseTensor<long>([1, length])),
        };
        using var results = Run(_bert, inputs, cancellationToken);
        var output = results[0].AsTensor<float>().ToDenseTensor().Buffer.Span;

        var selected = new List<int>(length);
        for (var i = 0; i < length; i++)
        {
            var token = _vocabulary[ids[i]];
            if (token.Length > 0 && token[0] != '#' && !"-,.?!;:\"".Contains(token[0]))
                selected.Add(i);
        }

        var rows = new float[Math.Max(1, selected.Count) * BertSize];
        for (var r = 0; r < selected.Count; r++)
            output.Slice(selected[r] * BertSize, BertSize).CopyTo(rows.AsSpan(r * BertSize));
        return rows;
    }

    internal IReadOnlyList<int> TokenIds(string text) => _tokenizer.EncodeToIds(text, addSpecialTokens: true);

    internal IReadOnlyList<PhonemeFrame> Frames(string text) => VoskPhonemizer.Phonemize(text, Lookup, _phonemeIds);

    private static IDisposableReadOnlyCollection<DisposableNamedOnnxValue> Run(
        InferenceSession session, IReadOnlyCollection<NamedOnnxValue> inputs, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        using var runOptions = new RunOptions();
        using var registration = cancellationToken.Register(() => runOptions.Terminate = true);
        try
        {
            return session.Run(inputs, session.OutputNames, runOptions);
        }
        catch (OnnxRuntimeException) when (cancellationToken.IsCancellationRequested)
        {
            throw new OperationCanceledException(cancellationToken);
        }
    }

    public void Dispose()
    {
        _acoustic.Dispose();
        _bert.Dispose();
        _lexicon.Dispose();
    }
}
