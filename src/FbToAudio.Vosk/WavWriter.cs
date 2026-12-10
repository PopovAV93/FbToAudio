using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace FbToAudio.Vosk;

/// <summary>Mono 16-bit PCM WAV written incrementally; the header sizes are filled in on dispose.</summary>
internal sealed class WavWriter : IDisposable
{
    private const int HeaderSize = 44;

    private readonly FileStream _stream;
    private readonly int _sampleRate;
    private long _dataBytes;

    public WavWriter(string path, int sampleRate)
    {
        _sampleRate = sampleRate;
        _stream = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
        _stream.Write(Header(0));
    }

    public double Seconds => _dataBytes / 2.0 / _sampleRate;

    public void Write(ReadOnlySpan<short> samples)
    {
        _stream.Write(MemoryMarshal.AsBytes(samples));
        _dataBytes += samples.Length * 2L;
    }

    public void WriteSilence(int milliseconds)
    {
        var silence = new short[(int)((long)_sampleRate * milliseconds / 1000)];
        Write(silence);
    }

    public void Dispose()
    {
        try
        {
            _stream.Position = 0;
            _stream.Write(Header(_dataBytes));
        }
        finally
        {
            _stream.Dispose();
        }
    }

    private byte[] Header(long dataBytes)
    {
        var size = (uint)Math.Min(dataBytes, uint.MaxValue - HeaderSize);
        var header = new byte[HeaderSize];
        var span = header.AsSpan();
        "RIFF"u8.CopyTo(span);
        BinaryPrimitives.WriteUInt32LittleEndian(span[4..], size + HeaderSize - 8);
        "WAVEfmt "u8.CopyTo(span[8..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[16..], 16);
        BinaryPrimitives.WriteUInt16LittleEndian(span[20..], 1);
        BinaryPrimitives.WriteUInt16LittleEndian(span[22..], 1);
        BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)_sampleRate);
        BinaryPrimitives.WriteUInt32LittleEndian(span[28..], (uint)_sampleRate * 2);
        BinaryPrimitives.WriteUInt16LittleEndian(span[32..], 2);
        BinaryPrimitives.WriteUInt16LittleEndian(span[34..], 16);
        "data"u8.CopyTo(span[36..]);
        BinaryPrimitives.WriteUInt32LittleEndian(span[40..], size);
        return header;
    }
}
