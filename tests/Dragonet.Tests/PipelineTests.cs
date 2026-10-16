using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using Dragonet.Core;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;
public class PipelineTests {
    [Fact] public async Task MediaFileUsesOneLifecycleAndWaitsForItsAudioTail() {
        var file=new FakeMediaFile();var codec=new FakeCodec(false);var transport=new FakeAudioTransport();
        await using var sender=new SenderSession(file,codec,transport);
        await sender.StartAsync(new AppSettings{Width=16,Height=16,AudioEnabled=true});
        Assert.Equal(1,file.Initializations);Assert.Equal(1,file.Starts);
        Assert.Equal(file.SourceFormat,codec.InitializedSettings!.Format);
        Assert.Equal(file.SourceFormat,sender.ActiveFormat);
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(sender.IsRunning)await Task.Delay(5,cancel.Token);
        Assert.Null(sender.Error);Assert.Equal(1,transport.AudioPackets);
    }
    [Fact] public async Task SenderPassesLowLatencyTuningToCodec() {
        var codec=new FakeCodec(false);
        await using var sender=new SenderSession(new FakeInput(false),codec,new FakeTransport([]));
        await sender.StartAsync(new AppSettings{Width=16,Height=16,EncoderPreset="veryfast",MaxBitrate=8_000_000,VbvBufferSize=800_000,GopFrames=30});
        Assert.Equal("veryfast",codec.InitializedSettings!.Get("preset"));
        Assert.Equal("8000000",codec.InitializedSettings.Get("maxBitrate"));
        Assert.Equal("800000",codec.InitializedSettings.Get("vbvBufferSize"));
        Assert.Equal("30",codec.InitializedSettings.Get("gop"));
    }
    [Theory][InlineData(0)][InlineData(1)][InlineData(4)][InlineData(64)]
    public async Task SenderPassesEncoderThreadCountToCodec(int threads) {
        var codec=new FakeCodec(false);
        await using var sender=new SenderSession(new FakeInput(false),codec,new FakeTransport([]));
        await sender.StartAsync(new AppSettings{Width=16,Height=16,EncoderThreads=threads});
        Assert.Equal(threads.ToString(),codec.InitializedSettings!.Get("encoderThreads"));
    }
    [Theory][InlineData(-1)][InlineData(65)]
    public async Task SenderRejectsInvalidEncoderThreadCount(int threads) {
        var codec=new FakeCodec(false);
        await using var sender=new SenderSession(new FakeInput(false),codec,new FakeTransport([]));
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>sender.StartAsync(new AppSettings{EncoderThreads=threads}));
        Assert.Null(codec.InitializedSettings);
    }
    [Theory][InlineData(0)][InlineData(1)][InlineData(4)][InlineData(64)]
    public async Task ReceiverPassesDecoderThreadCountToCodec(int threads) {
        var codec=new FakeCodec(false);
        await using var receiver=new ReceiverSession(new FakeTransport([]),codec,new FakeOutput());
        await receiver.StartAsync(new AppSettings{Width=16,Height=16,DecoderThreads=threads});
        Assert.Equal(threads.ToString(),codec.InitializedSettings!.Get("decoderThreads"));
    }
    [Theory][InlineData(-1)][InlineData(65)]
    public async Task ReceiverRejectsInvalidDecoderThreadCount(int threads) {
        var codec=new FakeCodec(false);
        await using var receiver=new ReceiverSession(new FakeTransport([]),codec,new FakeOutput());
        await Assert.ThrowsAsync<ArgumentOutOfRangeException>(()=>receiver.StartAsync(new AppSettings{DecoderThreads=threads}));
        Assert.Null(codec.InitializedSettings);
    }
    [Fact] public async Task CompressedInputNeverInitializesOrCallsEncoder() {
        var transport=new FakeTransport([]);await using var sender=new SenderSession(new FakeInput(),new FakeCodec(true),transport);
        await sender.StartAsync(new AppSettings{Width=16,Height=16});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while(sender.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(sender.Error);Assert.Equal(1,transport.Sent);await sender.StopAsync();
    }
    [Fact] public async Task FrameGapWaitsForKeyframeAndRecovers() {
        var codec=new FakeCodec(false);var output=new FakeOutput();
        await using var receiver=new ReceiverSession(new FakeTransport([(1,true),(2,false),(4,false),(5,true)]),codec,output);
        await receiver.StartAsync(new AppSettings{Width=16,Height=16,JitterMs=500});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(receiver.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(receiver.Error);Assert.Equal(new ulong[]{1,2,5},output.Ids);Assert.Equal(1,receiver.Metrics.Snapshot().Counters["dependency_dropped"]);
    }
    private abstract class FakePlugin:PluginBase {
        public override PluginInfo Info=>new("test.fake","Fake test fixture","1.0");public override IReadOnlyList<Capability> Capabilities=>[];
        protected static VideoFrame Frame(ulong id,bool key,CodecId codec=CodecId.H264)=>new(new PooledBuffer(codec==CodecId.Bgra?16*16*4:100),new(1,id,Stopwatch.GetTimestamp(),codec,key,16,16,30,Stopwatch.GetTimestamp()));
    }
    private sealed class FakeMediaFile:FakePlugin,IMediaFileInput {
        public int Initializations,Starts;public VideoFormat SourceFormat=>new(352,198,24,CodecId.H264);public bool HasAudio=>true;
        public bool IsCompressed=>false;public IReadOnlyList<string> Devices=>[];
        public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default){Initializations++;return base.InitializeAsync(settings,token);}
        public override ValueTask StartAsync(CancellationToken token=default){Starts++;return base.StartAsync(token);}
        public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
        public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
            await Task.Delay(50,token);yield return new(0,1,AudioFormat.NowUs,Stopwatch.Frequency,new byte[AudioFormat.PacketBytes]);
        }
    }
    private sealed class FakeAudioTransport:FakePlugin,ITransportPlugin,IAudioTransportPlugin {
        public int AudioPackets;
        public ValueTask SendAsync(VideoFrame frame,IPEndPoint endpoint,CancellationToken token)=>ValueTask.CompletedTask;
        public ValueTask SendAudioAsync(AudioPacket packet,IPEndPoint endpoint,CancellationToken token){Assert.NotEqual(0u,packet.StreamId);AudioPackets++;return ValueTask.CompletedTask;}
        public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
        public async IAsyncEnumerable<AudioPacket> ReceiveAudioAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
    }
    private sealed class FakeInput(bool compressed=true):FakePlugin,IInputPlugin {
        public bool IsCompressed=>compressed;public IReadOnlyList<string> Devices=>[];
        public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token){token.ThrowIfCancellationRequested();if(compressed)yield return Frame(1,true);await Task.CompletedTask;}
    }
    private sealed class FakeTransport((ulong Id,bool Key)[] incoming):FakePlugin,ITransportPlugin {
        public int Sent;
        public ValueTask SendAsync(VideoFrame f,IPEndPoint endpoint,CancellationToken token){token.ThrowIfCancellationRequested();Sent++;return ValueTask.CompletedTask;}
        public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token) {
            foreach(var item in incoming) {
                token.ThrowIfCancellationRequested();var buffer=new AckBuffer();
                yield return new(buffer,new(1,item.Id,Stopwatch.GetTimestamp(),CodecId.H264,item.Key,16,16,30,Stopwatch.GetTimestamp()));
                await buffer.Consumed.Task.WaitAsync(token);
            }
        }
        private sealed class AckBuffer:IVideoBuffer {
            private readonly PooledBuffer inner=new(100);public TaskCompletionSource Consumed {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
            public MemoryKind Kind=>MemoryKind.Cpu;public Memory<byte> CpuMemory=>inner.CpuMemory;public nint NativeHandle=>0;public int Length=>inner.Length;
            public void Dispose(){inner.Dispose();Consumed.TrySetResult();}
        }
    }
    private sealed class FakeCodec(bool forbidden):FakePlugin,ICodecPlugin {
        public PluginSettings? InitializedSettings;
        public override ValueTask InitializeAsync(PluginSettings s,CancellationToken token=default) {
            if(forbidden)throw new InvalidOperationException("Encoder initialized during bypass");
            InitializedSettings=s;return base.InitializeAsync(s,token);
        }
        public ValueTask<VideoFrame?> EncodeAsync(VideoFrame f,CancellationToken token)=>throw new InvalidOperationException("Encoder called during bypass");
        public ValueTask<VideoFrame?> DecodeAsync(VideoFrame f,CancellationToken token)=>ValueTask.FromResult<VideoFrame?>(Frame(f.Metadata.FrameId,f.Metadata.Keyframe,CodecId.Bgra));
        public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
    }
    private sealed class FakeOutput:FakePlugin,IOutputPlugin {
        public List<ulong> Ids=[];public object? View=>null;
        public ValueTask PresentAsync(VideoFrame f,CancellationToken token){Ids.Add(f.Metadata.FrameId);return ValueTask.CompletedTask;}
    }
}
