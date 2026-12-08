using Dragonet.Codec.RoyaltyFree;
using Dragonet.Core;
using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Dragonet.Transport.Rtp;
using Xunit;

namespace Dragonet.RoyaltyFreeTests;

public class CodecTests {
    private static PluginSettings Settings(CodecId codec, string role, int threads = 1) =>
        new(new(160, 96, 12, codec), new Dictionary<string, string> {
            ["role"] = role, ["bitrate"] = "400000", ["gop"] = "6", ["encoderThreads"] = threads.ToString(), ["decoderThreads"] = threads.ToString() });

    private static VideoFrame Frame(ulong id) {
        var buffer = new PooledBuffer(160 * 96 * 4);
        for (int y = 0; y < 96; y++) for (int x = 0; x < 160; x++) {
            int p = (y * 160 + x) * 4;
            bool square = x >= (int)id * 2 && x < (int)id * 2 + 32 && y >= 24 && y < 56;
            buffer.CpuMemory.Span[p] = square ? (byte)190 : (byte)40;
            buffer.CpuMemory.Span[p + 1] = square ? (byte)80 : (byte)130;
            buffer.CpuMemory.Span[p + 2] = square ? (byte)100 : (byte)60;
            buffer.CpuMemory.Span[p + 3] = 255;
        }
        return new(buffer, new(10, id, 123456, CodecId.Bgra, true, 160, 96, 12));
    }

    [Theory]
    [InlineData(CodecId.Vp8, 1)] [InlineData(CodecId.Vp9, 1)] [InlineData(CodecId.Av1, 1)]
    [InlineData(CodecId.Vp8, 2)] [InlineData(CodecId.Vp9, 2)] [InlineData(CodecId.Av1, 2)]
    public async Task NativeRoundtripThroughDnetPreservesImageAndRecoversAtKeyframe(CodecId codec, int threads) {
        Assert.Contains("libaom", RoyaltyFreeCodec.NativeVersions);
        await using var encoder = new RoyaltyFreeCodec(); await using var decoder = new RoyaltyFreeCodec();
        await encoder.InitializeAsync(Settings(codec, "encode", threads)); await decoder.InitializeAsync(Settings(codec, "decode", threads));
        await encoder.StartAsync(); await decoder.StartAsync();
        int keyframes = 0, decodedFrames = 0; bool waitingForKey = false; ulong sequence = 1;
        for (ulong id = 1; id <= 24; id++) {
            using var raw = Frame(id);
            using var encoded = await encoder.EncodeAsync(raw, default);
            Assert.NotNull(encoded); Assert.Equal(codec, encoded.Metadata.Codec);
            Assert.True(encoded.Buffer.Length < raw.Buffer.Length);
            if (encoded.Metadata.Keyframe) keyframes++;
            // Simulate losing a complete frame and abandoning dependent pictures.
            if (id == 9) { await decoder.ResetDecoderAsync(); waitingForKey = true; continue; }
            if (waitingForKey && !encoded.Metadata.Keyframe) continue;
            waitingForKey = false;
            using var assembler = new Reassembler();
            var packets = Packetizer.Split(encoded, sequence).ToArray(); sequence += (ulong)packets.Length;
            foreach (var packet in packets) Assert.True(assembler.Push(packet, 0));
            using var assembled = assembler.Take(0); Assert.NotNull(assembled);
            using var decoded = await decoder.DecodeAsync(assembled, default);
            Assert.NotNull(decoded); Assert.Equal(CodecId.Bgra, decoded.Metadata.Codec);
            Assert.Equal(raw.Metadata.FrameId, decoded.Metadata.FrameId); Assert.Equal(raw.Metadata.CaptureTimestamp, decoded.Metadata.CaptureTimestamp);
            Assert.Equal(raw.Buffer.Length, decoded.Buffer.Length);
            double error = 0;
            for (int p = 0; p < raw.Buffer.Length; p++) {
                if ((p & 3) == 3) Assert.Equal(255, decoded.Buffer.CpuMemory.Span[p]);
                else error += Math.Abs(raw.Buffer.CpuMemory.Span[p] - decoded.Buffer.CpuMemory.Span[p]);
            }
            Assert.True(error / (160 * 96 * 3) < 12, "Decoded colors differ excessively from source."); decodedFrames++;
        }
        Assert.True(keyframes >= 3); Assert.True(decodedFrames >= 18);
        Assert.Equal(24, encoder.Metrics.Snapshot().Counters["encoded_frames"]);
        // Stop/reinitialize and ensure first frame starts a fresh stream.
        await encoder.StopAsync(); await encoder.InitializeAsync(Settings(codec, "encode")); await encoder.StartAsync();
        using var fresh = Frame(1); using var first = await encoder.EncodeAsync(fresh, default);
        Assert.NotNull(first); Assert.True(first.Metadata.Keyframe);
    }

    [Theory] [InlineData(CodecId.Vp8)] [InlineData(CodecId.Vp9)] [InlineData(CodecId.Av1)]
    public async Task CorruptInputCanBeResetAndWrongCodecIsRejected(CodecId codec) {
        await using var decoder = new RoyaltyFreeCodec(); await decoder.InitializeAsync(Settings(codec, "decode")); await decoder.StartAsync();
        using var corrupt = new VideoFrame(new PooledBuffer(32), new(1, 1, 0, codec, true, 160, 96, 12));
        corrupt.Buffer.CpuMemory.Span.Fill(255);
        await Assert.ThrowsAsync<IOException>(async () => { using var frame = await decoder.DecodeAsync(corrupt, default); });
        await decoder.ResetDecoderAsync();
        using var wrong = Frame(1);
        await Assert.ThrowsAsync<ArgumentException>(async () => { using var frame = await decoder.DecodeAsync(wrong, default); });
        Assert.Throws<NotSupportedException>(() => CompressedRtp.PayloadType(codec));
        Assert.Equal("codec.royaltyfree", CodecSelection.Plugin(codec.ToString()));
    }

    [Fact]
    public async Task RejectsUnsupportedConfigurationAndCancellation() {
        await using var codec = new RoyaltyFreeCodec();
        await Assert.ThrowsAsync<NotSupportedException>(async () => await codec.InitializeAsync(Settings(CodecId.H264, "encode")));
        var config = Settings(CodecId.Vp8, "encode");
        await Assert.ThrowsAsync<NotSupportedException>(async () => await codec.InitializeAsync(config with {
            Values = new Dictionary<string, string> { ["role"] = "encode", ["decoder"] = "d3d11va" } }));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async () => await codec.InitializeAsync(Settings(CodecId.Vp8, "encode", 65)));
        await codec.InitializeAsync(config); using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await codec.StartAsync(cancelled.Token));
    }
}
