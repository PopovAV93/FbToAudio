using FbToAudio.Vosk;

namespace FbToAudio.Tests;

/// <summary>
/// Listening samples: the same phrases with the original fp32 BERT and an int8 copy, noise disabled
/// so the only difference is the quantization. Skipped unless FBTOAUDIO_BERT_COMPARE=1 and
/// FBTOAUDIO_BERT_INT8 points at the quantized model (build/quantize-vosk-bert.py).
/// </summary>
public class BertInt8ComparisonTests
{
    private static readonly (string Name, string Text)[] Phrases =
    [
        ("01-contrast", "Он сказал не «да», а «нет»."),
        ("02-aside", "Дом был старый, тёмный и, честно говоря, совсем нежилой."),
        ("03-question", "Неужели это и есть тот самый дом, о котором ты рассказывал?"),
        ("04-dialogue", "— Куда ты идёшь? — спросила она. — Не знаю, — ответил он. — Просто иду."),
        ("05-list", "На столе лежали хлеб, сыр, яблоки и ещё что-то, чего он не разглядел."),
        ("06-paragraph", "Утро выдалось туманным. Старый замок на холме едва угадывался сквозь белую пелену. Где-то внизу ударил колокол, и эхо долго не смолкало. «Пора», — подумал он и шагнул к двери."),
    ];

    [Fact]
    public void BertModelFile_PrefersInt8WhenPresent()
    {
        var directory = Path.Combine(Path.GetTempPath(), "fbtoaudio-bert-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(directory, "bert"));
        try
        {
            var original = Path.Combine(directory, "bert", "model.onnx");
            var quantized = Path.Combine(directory, "bert", "model.int8.onnx");
            File.WriteAllBytes(original, [1]);
            Assert.Equal(original, VoskModel.BertModelFile(directory));
            File.WriteAllBytes(quantized, [2]);
            Assert.Equal(quantized, VoskModel.BertModelFile(directory));
            foreach (var name in VoskModel.RequiredFiles)
            {
                var path = Path.Combine(directory, name);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path, [1]);
            }
            Assert.True(VoskModel.IsModelDirectory(directory));
            File.Delete(quantized);
            Assert.True(VoskModel.IsModelDirectory(directory));
            File.Delete(original);
            Assert.False(VoskModel.IsModelDirectory(directory));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public void WritesFp32AndInt8Pairs()
    {
        var bert = Environment.GetEnvironmentVariable("FBTOAUDIO_BERT_INT8");
        Skip.If(Environment.GetEnvironmentVariable("FBTOAUDIO_BERT_COMPARE") != "1" || string.IsNullOrEmpty(bert),
            "Set FBTOAUDIO_BERT_COMPARE=1 and FBTOAUDIO_BERT_INT8 to write listening samples");

        var modelDirectory = new[]
        {
            Environment.GetEnvironmentVariable("FBTOAUDIO_VOSK_MODEL"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FbToAudio", "models", VoskModelDownloader.ModelName),
        }.FirstOrDefault(c => !string.IsNullOrEmpty(c) && VoskModel.IsModelDirectory(c));
        Skip.If(modelDirectory is null, "Vosk model is not installed");

        var output = Environment.GetEnvironmentVariable("FBTOAUDIO_BERT_OUT")
            ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "samples", "bert-int8"));
        Directory.CreateDirectory(output);

        foreach (var (label, bertPath) in new[] { ("fp32", (string?)null), ("int8", bert) })
            Render(modelDirectory!, bertPath, label, output);

        var fp32 = File.ReadAllBytes(Path.Combine(output, "01-contrast-natasha-fp32.wav"));
        var int8 = File.ReadAllBytes(Path.Combine(output, "01-contrast-natasha-int8.wav"));
        Assert.True(fp32.Length > 44 && int8.Length > 44);
        Assert.NotEqual(fp32, int8);

        File.WriteAllLines(Path.Combine(output, "pairs.txt"),
        [
            "Одни и те же фразы, шум модели выключен: отличается только BERT (fp32 и int8).",
            "Слушать парой: сначала fp32, потом int8. Голоса: Наталья и Олег.",
            "",
            ..Phrases.Select(p => $"{p.Name}: {p.Text}"),
        ]);
    }

    private static void Render(string modelDirectory, string? bertPath, string label, string output)
    {
        using var model = VoskModel.Load(modelDirectory, threads: 4, bertModelPath: bertPath);
        foreach (var voice in new[] { "Наталья", "Олег" })
        {
            var speaker = Speaker(model, voice);
            var slug = voice == "Наталья" ? "natasha" : "oleg";
            foreach (var (name, text) in Phrases)
            {
                var samples = model.Synthesize(text, speaker, speechRate: 1f, noiseLevel: 0f, durationNoiseLevel: 0f);
                using var writer = new WavWriter(Path.Combine(output, $"{name}-{slug}-{label}.wav"), model.SampleRate);
                writer.Write(samples);
            }
        }
    }

    private static int Speaker(VoskModel model, string voice)
    {
        var id = VoskEngine.ResolveSpeakerId(voice);
        for (var i = 0; i < model.Speakers.Count; i++)
        {
            if (model.Speakers[i] == id)
                return i;
        }
        throw new InvalidOperationException($"В модели нет голоса {voice}");
    }
}
