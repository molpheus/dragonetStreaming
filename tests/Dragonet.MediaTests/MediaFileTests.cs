using System.Diagnostics;
using Dragonet.Codec.FFmpeg;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.MediaTests;
public class MediaFileTests {
    private static PluginSettings Settings(string file)=>new(new(640,360,30,CodecId.H264),new Dictionary<string,string>{
        ["sourcePath"]=Path.Combine(AppContext.BaseDirectory,"Fixtures",file),["audioEnabled"]="true",
        ["nativePath"]=Environment.GetEnvironmentVariable("DRAGONET_FFMPEG_PATH")??""});
    [Theory][InlineData("av-bframes-44100.mp4",0,0.04)][InlineData("av-audio-offset.mp4",.20,.28)]
    public async Task FilePreservesAudioVideoPtsAndFlushesBFrames(string file,double minimumOffset,double maximumOffset) {
        await using var input=new MediaFileInput();await input.InitializeAsync(Settings(file));
        Assert.True(input.HasAudio);Assert.Equal(352,input.SourceFormat.Width);Assert.Equal(198,input.SourceFormat.Height);Assert.Equal(24,input.SourceFormat.Fps);
        await input.StartAsync();using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(10));
        var video=new List<long>();var audio=new List<AudioPacket>();
        async Task ReadVideo() {
            await foreach(var frame in input.ReadAsync(cancel.Token))using(frame) {
                Assert.Equal(352*198*4,frame.Buffer.Length);video.Add(frame.Metadata.CaptureTimestamp);
                Assert.Contains(frame.Buffer.CpuMemory.ToArray(),b=>b!=0);
            }
        }
        async Task ReadAudio(){await foreach(var packet in input.ReadAudioAsync(cancel.Token))audio.Add(packet);}
        await Task.WhenAll(ReadVideo(),ReadAudio());
        Assert.Equal(24,video.Count);Assert.InRange(audio.Count,140,210);
        Assert.InRange(audio[0].TimestampUs-AudioFormat.ToMicroseconds(video[0],Stopwatch.Frequency),0,1_000);
        var audible=audio.First(a=>a.Data.Any(b=>b!=0));
        double offset=(audible.TimestampUs-AudioFormat.ToMicroseconds(video[0],Stopwatch.Frequency))/1_000_000.0;
        Assert.InRange(offset,minimumOffset,maximumOffset);
        Assert.Contains(audio,a=>a.Data.Any(b=>b!=0));
        Assert.All(audio,a=>Assert.Equal(AudioFormat.PacketBytes,a.Data.Length));
        int transitions=0;
        for(int i=1;i<audio.Count;i++) {
            long interval=audio[i].TimestampUs-audio[i-1].TimestampUs;
            if(interval>5002) {
                // A stream offset need not fall on the 5ms packet grid. Only
                // the silence-to-track boundary may contain that short gap.
                Assert.All(audio[i-1].Data,b=>Assert.Equal((byte)0,b));Assert.InRange(interval,5003,9999);transitions++;
            } else Assert.InRange(interval,4998,5002);
        }
        Assert.InRange(transitions,0,1);
        Assert.True(video.Zip(video.Skip(1)).All(pair=>pair.Second>pair.First));
    }
    [Fact] public async Task VideoOnlyFileCompletesWithoutRequestingMicrophone() {
        await using var input=new MediaFileInput();await input.InitializeAsync(Settings("video-only.mkv"));Assert.False(input.HasAudio);
        await input.StartAsync();int count=0;await foreach(var frame in input.ReadAsync(CancellationToken.None)){frame.Dispose();count++;}
        Assert.Equal(5,count);await foreach(var packet in input.ReadAudioAsync(CancellationToken.None))Assert.Fail("Video-only files must not produce audio.");
    }
    [Fact] public async Task FilePacingCanBeCancelledAndOpenedAgain() {
        await using var input=new MediaFileInput();await input.InitializeAsync(Settings("av-bframes-44100.mp4"));await input.StartAsync();
        using var cancel=new CancellationTokenSource(10);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>{await foreach(var frame in input.ReadAsync(cancel.Token))frame.Dispose();});
        await input.StopAsync();await input.InitializeAsync(Settings("av-bframes-44100.mp4"));await input.StartAsync();
        await using var frames=input.ReadAsync(CancellationToken.None).GetAsyncEnumerator();Assert.True(await frames.MoveNextAsync());frames.Current.Dispose();
    }
}
