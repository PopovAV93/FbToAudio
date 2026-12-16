using System.Globalization;
using System.IO.MemoryMappedFiles;
using System.Security.Cryptography;
using System.Text;

namespace FbToAudio.Vosk;

/// <summary>
/// Pronunciations of the vosk-tts dictionary, highest probability per word.
/// The text file is compiled once into <c>dictionary.lex</c> and then searched from a memory-mapped
/// view, so a running synthesis does not keep every entry as a .NET string.
/// </summary>
internal sealed class VoskLexicon : IDisposable
{
    private const int HeaderSize = 28;
    private const int EntrySize = 12;
    private static readonly byte[] Magic = [(byte)'V', (byte)'L', (byte)'E', (byte)'X'];

    private readonly MemoryMappedFile? _map;
    private readonly MemoryMappedViewAccessor? _view;
    private readonly Dictionary<string, string>? _memory;
    private readonly int _count;
    private readonly long _blob;

    private VoskLexicon(MemoryMappedFile map, MemoryMappedViewAccessor view, int count)
    {
        _map = map;
        _view = view;
        _count = count;
        _blob = HeaderSize + (long)count * EntrySize;
    }

    private VoskLexicon(Dictionary<string, string> memory)
    {
        _memory = memory;
        _count = memory.Count;
    }

    public static VoskLexicon Open(string dictionaryPath, CancellationToken cancellationToken)
    {
        var candidates = new[] { dictionaryPath + ".lex", CachePath(dictionaryPath) };
        foreach (var candidate in candidates)
        {
            try
            {
                using var gate = new Mutex(false, MutexName(candidate));
                try
                {
                    gate.WaitOne();
                }
                catch (AbandonedMutexException)
                {
                }
                try
                {
                    var built = false;
                    if (!IsCurrent(candidate, dictionaryPath))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        Build(dictionaryPath, candidate, cancellationToken);
                        built = true;
                    }

                    var lexicon = Map(candidate);
                    if (built)
                    {
                        // The compile step held every winning entry as a string; release that before the models load.
                        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
                    }
                    return lexicon;
                }
                finally
                {
                    gate.ReleaseMutex();
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }

        return new VoskLexicon(ReadWinners(dictionaryPath, cancellationToken));
    }

    public string? Find(string word)
    {
        if (_memory is not null)
            return _memory.GetValueOrDefault(word);
        if (_count == 0 || _view is null)
            return null;

        var keyBytes = Encoding.UTF8.GetBytes(word);
        var lo = 0;
        var hi = _count - 1;
        while (lo <= hi)
        {
            var mid = lo + ((hi - lo) / 2);
            var order = Compare(mid, keyBytes);
            if (order == 0)
                return Phonemes(mid);
            if (order < 0)
                lo = mid + 1;
            else
                hi = mid - 1;
        }
        return null;
    }

    public void Dispose()
    {
        _view?.Dispose();
        _map?.Dispose();
    }

    private int Compare(int index, byte[] key)
    {
        var length = _view!.ReadUInt16(Entry(index) + 4);
        var bytes = new byte[length];
        _view.ReadArray(WordPosition(index), bytes, 0, length);
        return bytes.AsSpan().SequenceCompareTo(key);
    }

    private string Phonemes(int index)
    {
        var length = _view!.ReadUInt16(Entry(index) + 6);
        var bytes = new byte[length];
        _view.ReadArray(PhonePosition(index), bytes, 0, length);
        return Encoding.UTF8.GetString(bytes);
    }

    private long Entry(int index) => HeaderSize + (long)index * EntrySize;

    private long WordPosition(int index) => _blob + _view!.ReadUInt32(Entry(index));

    private long PhonePosition(int index) => _blob + _view!.ReadUInt32(Entry(index) + 8);

    private static VoskLexicon Map(string path)
    {
        var map = MemoryMappedFile.CreateFromFile(path, FileMode.Open, null, 0, MemoryMappedFileAccess.Read);
        var view = map.CreateViewAccessor(0, 0, MemoryMappedFileAccess.Read);
        try
        {
            var count = view.ReadInt32(8);
            if (count < 0)
                throw new InvalidDataException(path);
            return new VoskLexicon(map, view, count);
        }
        catch
        {
            view.Dispose();
            map.Dispose();
            throw;
        }
    }

    private static bool IsCurrent(string lexPath, string dictionaryPath)
    {
        if (!File.Exists(lexPath))
            return false;
        var source = new FileInfo(dictionaryPath);
        using var stream = File.Open(lexPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        if (stream.Length < HeaderSize)
            return false;
        using var reader = new BinaryReader(stream);
        var magic = reader.ReadBytes(4);
        if (!magic.AsSpan().SequenceEqual(Magic))
            return false;
        _ = reader.ReadUInt32();
        _ = reader.ReadInt32();
        var length = reader.ReadInt64();
        var ticks = reader.ReadInt64();
        return length == source.Length && ticks == source.LastWriteTimeUtc.Ticks;
    }

    private static void Build(string dictionaryPath, string lexPath, CancellationToken cancellationToken)
    {
        var winners = ReadWinners(dictionaryPath, cancellationToken);
        var keys = winners.Keys.ToArray();
        Array.Sort(keys, StringComparer.Ordinal);
        var source = new FileInfo(dictionaryPath);
        Directory.CreateDirectory(Path.GetDirectoryName(lexPath)!);
        var temporary = lexPath + ".tmp";
        try
        {
            using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using var writer = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true);
                writer.Write(Magic);
                writer.Write(1);
                writer.Write(keys.Length);
                writer.Write(source.Length);
                writer.Write(source.LastWriteTimeUtc.Ticks);
                writer.Flush();
                var indexPosition = stream.Position;
                stream.Write(new byte[keys.Length * EntrySize]);
                var blobStart = stream.Position;
                var index = new byte[keys.Length * EntrySize];
                for (var i = 0; i < keys.Length; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var word = Encoding.UTF8.GetBytes(keys[i]);
                    var phonemes = Encoding.UTF8.GetBytes(winners[keys[i]]);
                    if (word.Length > ushort.MaxValue || phonemes.Length > ushort.MaxValue)
                        throw new VoskException($"Слишком длинная запись словаря: {keys[i]}");
                    var wordOffset = checked((uint)(stream.Position - blobStart));
                    stream.Write(word);
                    var phoneOffset = checked((uint)(stream.Position - blobStart));
                    stream.Write(phonemes);
                    var at = i * EntrySize;
                    BitConverter.TryWriteBytes(index.AsSpan(at), wordOffset);
                    BitConverter.TryWriteBytes(index.AsSpan(at + 4), (ushort)word.Length);
                    BitConverter.TryWriteBytes(index.AsSpan(at + 6), (ushort)phonemes.Length);
                    BitConverter.TryWriteBytes(index.AsSpan(at + 8), phoneOffset);
                }
                stream.Position = indexPosition;
                stream.Write(index);
            }
            File.Move(temporary, lexPath, overwrite: true);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Same selection as vosk-tts: probability 0 is ignored, a later weaker variant does not replace a stronger one.</summary>
    private static Dictionary<string, string> ReadWinners(string path, CancellationToken cancellationToken)
    {
        var phonemes = new Dictionary<string, string>(StringComparer.Ordinal);
        var probabilities = new Dictionary<string, double>(StringComparer.Ordinal);
        var count = 0;
        foreach (var line in File.ReadLines(path))
        {
            if ((++count & 0xFFFF) == 0)
                cancellationToken.ThrowIfCancellationRequested();
            var span = line.AsSpan().Trim();
            var firstSpace = span.IndexOfAny(' ', '\t');
            if (firstSpace <= 0)
                continue;
            var rest = span[(firstSpace + 1)..].TrimStart();
            var secondSpace = rest.IndexOfAny(' ', '\t');
            if (secondSpace <= 0 || !double.TryParse(rest[..secondSpace], NumberStyles.Float, CultureInfo.InvariantCulture, out var probability))
                continue;
            if (probabilities.GetValueOrDefault(span[..firstSpace].ToString()) >= probability)
                continue;
            var word = span[..firstSpace].ToString();
            probabilities[word] = probability;
            phonemes[word] = rest[(secondSpace + 1)..].Trim().ToString();
        }
        return phonemes;
    }

    private static string CachePath(string dictionaryPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(dictionaryPath))))[..16];
        return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FbToAudio", "lexicon", hash + ".lex");
    }

    private static string MutexName(string lexPath) =>
        @"Local\FbToAudio-lex-" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(lexPath))))[..16];

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}
