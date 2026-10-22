using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dragonet.Core;
using Dragonet.ObsBridge;
using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Xunit;

namespace Dragonet.Tests;

public class ObsBridgeTests {
    [Fact]
    public async Task WireFramesPreserveDimensionsPixelsAndBorrowedOwnership() {
        using var stream = new MemoryStream();
        await using var output = new PipeVideoOutput(stream);
        using var frame = new VideoFrame(new PooledBuffer(32 * 16 * 4), new(1, 1, 0, CodecId.Bgra, true, 32, 16, 30));
        frame.Buffer.CpuMemory.Span.Fill(173);
        await output.PresentAsync(frame, default);
        await output.PresentAsync(frame, default);
        var bytes = stream.ToArray();
        for (int offset = 0; offset < bytes.Length; offset += 32 + 32 * 16 * 4) {
            Assert.Equal("DOA2"u8.ToArray(), bytes.AsSpan(offset, 4).ToArray());
            Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4)));
            Assert.Equal(2048, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 8)));
            Assert.Equal(32, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 12)));
            Assert.Equal(16, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 16)));
            Assert.True(BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(offset + 24)) > 0);
            Assert.All(bytes.AsSpan(offset + 32, 2048).ToArray(), b => Assert.Equal((byte)173, b));
        }
        Assert.Equal(4160, bytes.Length);
        Assert.Equal(173, frame.Buffer.CpuMemory.Span[0]);
    }

    [Fact]
    public async Task RejectsMalformedFramesBeforeWritingHeader() {
        using var stream = new MemoryStream();
        await using var output = new PipeVideoOutput(stream);
        using var frame = new VideoFrame(new PooledBuffer(10), new(1, 1, 0, CodecId.Bgra, true, 32, 16, 30));
        await Assert.ThrowsAsync<InvalidDataException>(() => output.PresentAsync(frame, default).AsTask());
        Assert.Equal(0, stream.Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UdpReceiverWritesObsProtocol(bool audio) {
        using var socket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int port = ((IPEndPoint)socket.Client.LocalEndPoint!).Port;
        using var audioSocket = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        int audioPort = ((IPEndPoint)audioSocket.Client.LocalEndPoint!).Port;
        audioSocket.Close();
        socket.Close();
        var settings = new AppSettings { Width = 32, Height = 16, Fps = 15, Codec = "Bgra", AudioEnabled = audio,
            CodecId = "codec.raw", ReceiveCodecId = "codec.raw", SendPort = port, ReceivePort = port, AudioSendPort = audioPort, AudioReceivePort = audioPort };
        using var stream = new MemoryStream();
        var writer = new PipeMediaWriter(stream);
        await using var receiver = new ReceiverSession(new UdpTransport(), new Dragonet.Codec.Raw.RawCodec(), new PipeVideoOutput(writer), audio ? new PipeAudioOutput(writer) : null);
        await using var sender = new SenderSession(new Dragonet.Input.Test.TestPattern(), new Dragonet.Codec.Raw.RawCodec(), new UdpTransport(), audio ? new Dragonet.Input.Test.TestAudio() : null);
        await receiver.StartAsync(settings);
        await Task.Delay(100);
        await sender.StartAsync(settings);
        await Task.Delay(750);
        await sender.StopAsync();
        await receiver.StopAsync();
        Assert.Null(sender.Error);
        Assert.Null(receiver.Error);
        var bytes = stream.ToArray();
        int offset = 0, videos = 0, tones = 0;
        while (offset < bytes.Length) {
            Assert.Equal("DOA2"u8.ToArray(), bytes.AsSpan(offset, 4).ToArray());
            int kind = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4));
            int size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 8));
            Assert.True(size > 0 && offset + 32 + size <= bytes.Length);
            if (kind == 1) videos++;
            else {
                Assert.Equal(2, kind);
                for (int i = 0; i < size; i += 4)
                    if (BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset + 32 + i)) != 0) { tones++; break; }
            }
            offset += 32 + size;
        }
        Assert.Equal(bytes.Length, offset);
        Assert.True(videos > 0);
        Assert.Equal(audio, tones > 0);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(24)]
    public void PcmConversionPreservesChannelsAndFullScale(int bits) {
        var format = new AudioPcmFormat(2, bits);
        byte[] pcm = new byte[format.BlockAlign];
        format.Write(pcm, -format.Maximum - 1);
        format.Write(pcm.AsSpan(format.SampleBytes), format.Maximum);
        byte[] floats = new byte[8];
        PipeAudioOutput.ConvertToFloat(pcm, floats, format);
        Assert.Equal(-1, BinaryPrimitives.ReadSingleLittleEndian(floats));
        Assert.InRange(BinaryPrimitives.ReadSingleLittleEndian(floats.AsSpan(4)), .9999f, 1f);
    }

    [Fact]
    public async Task RejectsUnalignedAudioAndUnknownLayoutsBeforeWriting() {
        using var stream = new MemoryStream();
        var writer = new PipeMediaWriter(stream);
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.WriteAudioAsync(new byte[7], 2, 1, default).AsTask());
        await Assert.ThrowsAsync<InvalidDataException>(() => writer.WriteAudioAsync(new byte[28], 7, 1, default).AsTask());
        Assert.Equal(0, stream.Length);
    }

    [Fact]
    public void RtmpSettingsKeepReceiveDirectionAndListenMode() {
        var config = new ObsBridgeSettings { ReceiveTransportId = "transport.ffmpeg", MediaUrl = "rtmp://127.0.0.1:1935/live/dragonet", MediaListen = true }.MediaConfiguration();
        Assert.Equal("receive", config.Get("direction"));
        Assert.Equal("1", config.Get("listen"));
        Assert.Equal("rtmp://127.0.0.1:1935/live/dragonet", config.Get("url"));
        Assert.Throws<ArgumentException>(() => new ObsBridgeSettings { MediaUrl = "file:///tmp/a.flv" }.MediaConfiguration());
    }

    [Fact]
    public async Task MediaReceiverPreservesRelativeVideoAudioPtsAndDisposesFrames() {
        using var stream = new MemoryStream();
        await using var media = new TestMedia();
        await MediaReceiver.RunAsync(media, new ObsBridgeSettings { Width = 16, Height = 16, Fps = 30,
            MediaUrl = "rtmp://localhost/live/test", AudioEnabled = true, AudioBufferMs = 40 }, new PipeMediaWriter(stream), default);
        byte[] bytes = stream.ToArray();
        int next = 32 + 16 * 16 * 4;
        Assert.Equal(1, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4)));
        Assert.Equal(2, BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(next + 4)));
        Assert.Equal(10_000, BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(next + 24)) - BinaryPrimitives.ReadInt64LittleEndian(bytes.AsSpan(24)));
        Assert.Throws<ObjectDisposedException>(() => media.Frame.Buffer.CpuMemory);
    }

    private sealed class TestMedia : PluginBase, IMediaTransportPlugin {
        public override PluginInfo Info => new("test.media", "PTS test", "1");
        public override IReadOnlyList<Capability> Capabilities => [];
        public VideoFrame Frame { get; } = new(new PooledBuffer(16 * 16 * 4), new(1, 1, 0, CodecId.Bgra, true, 16, 16, 30));
        public ValueTask SendVideoAsync(VideoFrame frame, CancellationToken token) => throw new NotSupportedException();
        public ValueTask SendAudioAsync(ReadOnlyMemory<byte> pcm, CancellationToken token) => throw new NotSupportedException();
        public async IAsyncEnumerable<MediaFrame> ReceiveMediaAsync([EnumeratorCancellation] CancellationToken token) {
            await Task.Yield(); token.ThrowIfCancellationRequested();
            yield return new(Frame, null) { TimestampUs = -10_000 };
            yield return new(null, new byte[16]) { TimestampUs = 0 };
        }
    }
}
