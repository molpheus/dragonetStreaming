using System.Diagnostics;
using System.Net;
namespace Dragonet.Sdk;

// Optional contracts; existing video-only plugins retain their v1 interfaces.
public static class AudioFormat {
    public const int SampleRate=48_000,Channels=1,BitsPerSample=16,BlockAlign=2,PacketFrames=240,PacketBytes=480;
    public static long ToMicroseconds(long ticks,long frequency) => checked((long)((Int128)ticks*1_000_000/frequency));
    public static long NowUs => ToMicroseconds(Stopwatch.GetTimestamp(),Stopwatch.Frequency);
}
public sealed record AudioPacket(uint StreamId,ulong Sequence,long TimestampUs,long VideoClockFrequency,byte[] Data,long ReceivedTimestamp=0);
public sealed record AudioPlaybackPosition(uint StreamId,long TimestampUs,long VideoClockFrequency,long ObservedTimestamp);
public interface IAudioInputPlugin : IPlugin {
    IAsyncEnumerable<AudioPacket> ReadAudioAsync(CancellationToken token);
}
// One file input owns both readers and a shared playback epoch. The host must
// initialize/start/dispose it only once, even when consuming both interfaces.
public interface IMediaFileInput : IInputPlugin,IAudioInputPlugin {
    VideoFormat SourceFormat {get;}
    bool HasAudio {get;}
}
public interface IAudioOutputPlugin : IPlugin {
    // Copies before returning; the caller retains the packet buffer.
    ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token);
    AudioPlaybackPosition? PlaybackPosition {get;}
}
public interface IAudioTransportPlugin {
    ValueTask SendAudioAsync(AudioPacket packet,IPEndPoint endpoint,CancellationToken token);
    IAsyncEnumerable<AudioPacket> ReceiveAudioAsync(IPEndPoint bind,CancellationToken token);
}
