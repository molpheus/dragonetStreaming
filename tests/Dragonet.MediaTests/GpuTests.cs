using Dragonet.Codec.FFmpeg;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.MediaTests;
public sealed class GpuFactAttribute:FactAttribute {
    public GpuFactAttribute(){if(Environment.GetEnvironmentVariable("DRAGONET_GPU_TESTS")!="1")Skip="Opt in on a D3D11/NVENC Windows machine with DRAGONET_GPU_TESTS=1.";}
}
public class GpuTests {
    [GpuFact] public async Task TextureLeaseSurvivesDecoderResetAndStopAndReleasesExactlyOnce() {
        var config=new PluginSettings(new(320,180,30,CodecId.H264),new Dictionary<string,string>{["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??"",["encoder"]="h264_nvenc",["decoder"]="d3d11va-direct"});
        await using var tx=new FfmpegCodec();await using var rx=new FfmpegCodec();
        await tx.InitializeAsync(config);await rx.InitializeAsync(config);await tx.StartAsync();await rx.StartAsync();
        using var raw=new VideoFrame(new PooledBuffer(320*180*4),new(1,1,0,CodecId.Bgra,true,320,180,30));raw.Buffer.CpuMemory.Span.Fill(80);
        using var packet=await tx.EncodeAsync(raw,CancellationToken.None);using var decoded=await rx.DecodeAsync(packet!,CancellationToken.None);
        var texture=Assert.IsAssignableFrom<ID3D11VideoBuffer>(decoded!.Buffer);
        await rx.ResetDecoderAsync();await rx.StopAsync();
        texture.UseTexture(t=>{Assert.NotEqual(0,t.Texture);Assert.Equal(320,t.Width);Assert.Equal(180,t.Height);});
        Assert.Throws<NotSupportedException>(()=>texture.CpuMemory);texture.Dispose();texture.Dispose();
        Assert.Throws<ObjectDisposedException>(()=>texture.UseTexture(_=>{}));
        Assert.Equal(1,tx.Metrics.Snapshot().Counters["gpu_encoded_frames"]);
        Assert.False(rx.Metrics.Snapshot().Counters.ContainsKey("gpu_readback_frames"));
    }
}
