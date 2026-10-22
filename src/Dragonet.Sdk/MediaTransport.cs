namespace Dragonet.Sdk;

// Each result is exclusively owned by the reader. Audio is interleaved stereo float32 at 48 kHz.
public sealed class MediaFrame(VideoFrame? video, byte[]? audio) : IDisposable
{
    public VideoFrame? Video { get; } = video;
    public ReadOnlyMemory<byte> Audio { get; } = audio ?? ReadOnlyMemory<byte>.Empty;
    // Optional container presentation time in microseconds, common to video and audio.
    // Negative AAC priming timestamps are valid. Older producers may leave this unset.
    public long? TimestampUs { get; init; }
    public void Dispose() => Video?.Dispose();
}

// URL-based, multiplexed transport. Input video is packed BGRA; input audio is interleaved PCM16.
// The plugin owns codec, container and network resources; the host never calls FFmpeg directly.
public interface IMediaTransportPlugin : IPlugin
{
    ValueTask SendVideoAsync(VideoFrame frame, CancellationToken token);
    ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm16, CancellationToken token);
    IAsyncEnumerable<MediaFrame> ReceiveMediaAsync(CancellationToken token);
}
