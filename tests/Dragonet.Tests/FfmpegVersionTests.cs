using Dragonet.Codec.FFmpeg;
using Xunit;
namespace Dragonet.Tests;
public class FfmpegVersionTests {
    [Theory]
    [InlineData("preset","invalid")][InlineData("gop","-1")][InlineData("gop","601")][InlineData("gop","1.5")]
    [InlineData("maxBitrate","-1")][InlineData("maxBitrate","800000001")][InlineData("maxBitrate","invalid")]
    [InlineData("maxBitrate","9000000")][InlineData("vbvBufferSize","800000")]
    public async Task RejectInvalidTuningBeforeLoadingNativeLibraries(string key,string value) {
        await using var codec=new FfmpegCodec();
        var settings=new Dragonet.Sdk.PluginSettings(new(320,180,30),new Dictionary<string,string>{[key]=value});
        await Assert.ThrowsAnyAsync<ArgumentException>(async()=>await codec.InitializeAsync(settings));
    }
    [Theory][InlineData("-1")][InlineData("65")][InlineData("1.5")][InlineData("invalid")]
    public async Task RejectInvalidEncoderThreadsBeforeLoadingNativeLibraries(string threads) {
        await using var codec=new FfmpegCodec();
        var settings=new Dragonet.Sdk.PluginSettings(new(320,180,30),new Dictionary<string,string>{["encoderThreads"]=threads});
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async()=>await codec.InitializeAsync(settings));
    }
    [Theory][InlineData("-1")][InlineData("65")][InlineData("1.5")][InlineData("invalid")]
    public async Task RejectInvalidDecoderThreadsBeforeLoadingNativeLibraries(string threads) {
        await using var codec=new FfmpegCodec();
        var settings=new Dragonet.Sdk.PluginSettings(new(320,180,30),new Dictionary<string,string>{["decoderThreads"]=threads});
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(async()=>await codec.InitializeAsync(settings));
    }
    private static uint Version(int major,int minor,int micro=100)=>(uint)(major<<16 | minor<<8 | micro);
    [Theory][InlineData(100)][InlineData(102)][InlineData(103)]
    public void Accept81AndPatchReleases(int micro)=>
        NativeRuntime.ValidateVersions(Version(62,28,micro),Version(60,26,micro),Version(9,5,micro));
    [Theory]
    [InlineData(61,28,60,26,9,5)] // Old avcodec ABI.
    [InlineData(62,11,60,8,9,1)] // FFmpeg 8.0 has the same majors.
    [InlineData(63,1,61,1,10,1)] // Future ABI requires new bindings.
    [InlineData(62,28,59,26,9,5)]
    [InlineData(62,28,60,25,9,5)]
    [InlineData(62,28,60,26,8,5)]
    [InlineData(62,28,60,26,9,4)]
    public void RejectIncompatibleOrMixedLibraries(int codecMajor,int codecMinor,int utilMajor,int utilMinor,int scaleMajor,int scaleMinor) {
        var error=Assert.Throws<NotSupportedException>(()=>NativeRuntime.ValidateVersions(
            Version(codecMajor,codecMinor),Version(utilMajor,utilMinor),Version(scaleMajor,scaleMinor)));
        Assert.Contains("FFmpeg 8.1",error.Message);
        Assert.Contains($"{codecMajor}.{codecMinor}.100",error.Message);
    }
}
