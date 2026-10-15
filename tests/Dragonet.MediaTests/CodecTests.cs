using Dragonet.Sdk;
using Dragonet.Codec.FFmpeg;
using Dragonet.Input.Test;
using Xunit;
namespace Dragonet.MediaTests;
public class CodecTests {
    [Theory][InlineData(CodecId.H264,"libx264")][InlineData(CodecId.H265,"libx265")]
    public async Task TunedEncodingStillReturnsEachFrameImmediatelyAndHonorsGop(CodecId id,string encoder) {
        var config=new PluginSettings(new(320,180,30,id),new Dictionary<string,string>{
            ["encoder"]=encoder,["encoderThreads"]="4",["preset"]="veryfast",["bitrate"]="4000000",
            ["maxBitrate"]="5000000",["vbvBufferSize"]="500000",["gop"]="3",
            ["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??""});
        await using var input=new TestPattern();await using var tx=new FfmpegCodec();await using var rx=new FfmpegCodec();
        await input.InitializeAsync(config);await tx.InitializeAsync(config);await rx.InitializeAsync(config);
        await input.StartAsync();await tx.StartAsync();await rx.StartAsync();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(15));int count=0,lastKeyframe=-1;
        await foreach(var raw in input.ReadAsync(cancel.Token)) {
            using(raw) {
                using var encoded=await tx.EncodeAsync(raw,cancel.Token);Assert.NotNull(encoded);
                if(count%3==0)Assert.True(encoded.Metadata.Keyframe);
                if(encoded.Metadata.Keyframe)lastKeyframe=count;
                Assert.InRange(count-lastKeyframe,0,2);
                using var decoded=await rx.DecodeAsync(encoded,cancel.Token);Assert.NotNull(decoded);
                Assert.Equal(raw.Metadata.FrameId,decoded.Metadata.FrameId);
            }
            if(++count==12)break;
        }
        Assert.Equal(12,count);
    }
    [Theory]
    [InlineData(CodecId.H264,"libx264",1,1)][InlineData(CodecId.H265,"libx265",1,1)]
    [InlineData(CodecId.H264,"libx264",4,1)][InlineData(CodecId.H265,"libx265",4,1)]
    [InlineData(CodecId.H264,"libx264",0,1)][InlineData(CodecId.H265,"libx265",0,1)]
    [InlineData(CodecId.H264,"libx264",1,4)][InlineData(CodecId.H265,"libx265",1,4)]
    [InlineData(CodecId.H264,"libx264",1,0)][InlineData(CodecId.H265,"libx265",1,0)]
    [InlineData(CodecId.H264,"libx264",4,4)][InlineData(CodecId.H265,"libx265",4,4)]
    public async Task RealFramesRoundTripWithLowColorError(CodecId id,string encoder,int threads,int encoderThreads) {
        var values=new Dictionary<string,string>{["encoder"]=encoder,["decoderThreads"]=threads.ToString(),["encoderThreads"]=encoderThreads.ToString(),["bitrate"]="4000000",["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??""};
        var config=new PluginSettings(new(640,360,30,id),values);
        await using var input=new TestPattern();await using var tx=new FfmpegCodec();await using var rx=new FfmpegCodec();
        await input.InitializeAsync(config);await tx.InitializeAsync(config);await rx.InitializeAsync(config);await input.StartAsync();await tx.StartAsync();await rx.StartAsync();
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));int count=0;
        await foreach(var raw in input.ReadAsync(cancel.Token)) {
            using(raw) {using var encoded=await tx.EncodeAsync(raw,cancel.Token);Assert.NotNull(encoded);
                if(count==0)Assert.True(encoded.Metadata.Keyframe);
                using var decoded=await rx.DecodeAsync(encoded,cancel.Token);Assert.NotNull(decoded);Assert.Equal(raw.Buffer.Length,decoded.Buffer.Length);
                Assert.Equal(raw.Metadata.FrameId,decoded.Metadata.FrameId);
                double difference=ColorError(raw,decoded);Assert.InRange(difference,0,12);}
            if(++count==12)break;
        }
        Assert.Equal(12,count);Assert.Equal(12,tx.Metrics.Snapshot().Counters["encoded_frames"]);Assert.Equal(12,rx.Metrics.Snapshot().Counters["decoded_frames"]);
    }
    [Theory][InlineData(CodecId.H264,"libx264")][InlineData(CodecId.H265,"libx265")]
    public async Task AnnexBParserPreservesTwelveAccessUnits(CodecId id,string encoder) {
        string path=Path.Combine(Path.GetTempPath(),Guid.NewGuid()+".annexb");
        var values=new Dictionary<string,string>{["encoder"]=encoder,["bitrate"]="4000000",["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??"",["sourcePath"]=path};
        var config=new PluginSettings(new(320,180,30,id),values);
        try {
            await using var input=new TestPattern();await using var tx=new FfmpegCodec();await using var rx=new FfmpegCodec();
            await input.InitializeAsync(config);await tx.InitializeAsync(config);await rx.InitializeAsync(config);await input.StartAsync();await tx.StartAsync();await rx.StartAsync();
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));int sent=0;
            await using(var file=File.Create(path)) {
                await foreach(var raw in input.ReadAsync(cancel.Token)) {using(raw){using var f=await tx.EncodeAsync(raw,cancel.Token);Assert.NotNull(f);await file.WriteAsync(f.Buffer.CpuMemory,cancel.Token);}if(++sent==12)break;}
            }
            await using var compressed=new AnnexBInput();await compressed.InitializeAsync(config);await compressed.StartAsync();int received=0;
            await foreach(var encoded in compressed.ReadAsync(cancel.Token)) {using(encoded){if(received==0)Assert.True(encoded.Metadata.Keyframe);using var frame=await rx.DecodeAsync(encoded,cancel.Token);Assert.NotNull(frame);}received++;}
            Assert.Equal(12,received);
        }finally{File.Delete(path);}
    }
    private static double ColorError(VideoFrame a,VideoFrame b) {
        var raw=a.Buffer.CpuMemory.Span;var decoded=b.Buffer.CpuMemory.Span;double error=0;long samples=0;
        for(int i=0;i<raw.Length;i+=4*17)for(int c=0;c<3;c++){error+=Math.Abs(raw[i+c]-decoded[i+c]);samples++;}return error/samples;
    }
    [Fact] public async Task BadEncoderIsExplicitError() {
        await using var codec=new FfmpegCodec();var settings=new PluginSettings(new(320,180,30,CodecId.H264),new Dictionary<string,string>{["encoder"]="missing_encoder",["role"]="encode",["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??""});
        await codec.InitializeAsync(settings);await Assert.ThrowsAsync<NotSupportedException>(async()=>await codec.StartAsync());Assert.NotNull(codec.LastError);
    }
}
