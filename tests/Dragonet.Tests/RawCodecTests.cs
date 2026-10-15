using Dragonet.Codec.Raw;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;
public class RawCodecTests {
    [Fact] public async Task RawFramesRoundTripAndOwnIndependentBuffers() {
        await using var codec=new RawCodec();await codec.InitializeAsync(new(new(320,180,15),new Dictionary<string,string>()));await codec.StartAsync();
        var buffer=new PooledBuffer(320*180*4);new Random(42).NextBytes(buffer.CpuMemory.Span);
        using var raw=new VideoFrame(buffer,new(1,1,0,CodecId.Bgra,true,320,180,15));
        using var encoded=await codec.EncodeAsync(raw,CancellationToken.None);Assert.NotNull(encoded);
        using var decoded=await codec.DecodeAsync(encoded,CancellationToken.None);Assert.NotNull(decoded);
        Assert.True(raw.Buffer.CpuMemory.Span.SequenceEqual(decoded.Buffer.CpuMemory.Span));
        encoded.Dispose();Assert.True(raw.Buffer.CpuMemory.Span.SequenceEqual(decoded.Buffer.CpuMemory.Span));
    }
    [Fact] public async Task RawPluginRejectsCompressedModesAndOversizedRawFrames() {
        await using var codec=new RawCodec();
        await Assert.ThrowsAsync<NotSupportedException>(async()=>await codec.InitializeAsync(new(new(320,180,15,CodecId.H264),new Dictionary<string,string>())));
        await Assert.ThrowsAsync<NotSupportedException>(async()=>await codec.InitializeAsync(new(new(3840,2160,60),new Dictionary<string,string>())));
    }
}
