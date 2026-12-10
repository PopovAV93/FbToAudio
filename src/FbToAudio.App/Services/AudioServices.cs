using FbToAudio.Core.Conversion;
using NAudio.MediaFoundation;
using NAudio.Wave;

namespace FbToAudio.App.Services;

/// <summary>Uses the MP3 encoder built into Windows (Media Foundation), so no LAME DLL has to be shipped.</summary>
public sealed class MediaFoundationMp3Encoder : IMp3Encoder
{
    public Task EncodeAsync(string wavPath, string mp3Path, int bitrateKbps, CancellationToken cancellationToken) =>
        Task.Run(() =>
        {
            MediaFoundationApi.Startup();
            using var reader = new WaveFileReader(wavPath);
            var format = reader.WaveFormat;
            var mediaType = MediaFoundationEncoder.GetOutputMediaTypes(AudioSubtypes.MFAudioFormat_MP3)
                .Where(t => t.SampleRate == format.SampleRate && t.ChannelCount == format.Channels)
                .OrderBy(t => Math.Abs(t.AverageBytesPerSecond * 8 - bitrateKbps * 1000))
                .FirstOrDefault()
                ?? throw new InvalidOperationException(
                    $"MP3-кодировщик Windows не поддерживает {format.SampleRate} Гц, каналов: {format.Channels}");

            using var encoder = new MediaFoundationEncoder(mediaType);
            encoder.Encode(mp3Path, reader);
        }, cancellationToken);
}

public sealed class TagLibAudioTagger : IAudioTagger
{
    public void Write(string path, AudioTags tags)
    {
        using var file = TagLib.File.Create(path);
        file.Tag.Title = tags.Title;
        file.Tag.Album = tags.Album;
        file.Tag.Performers = [tags.Artist];
        file.Tag.AlbumArtists = [tags.Artist];
        file.Tag.Track = (uint)tags.Track;
        file.Tag.TrackCount = (uint)tags.TrackCount;
        file.Tag.Genres = ["Audiobook"];
        file.Save();
    }
}
