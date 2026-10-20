using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using Dragonet.Core;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;
public class PipelineTests {
    [Fact] public async Task HardwareWarmupKeepsFollowingReferenceFramesInBoundedWindow() {
        var output=new FakeOutput();await using var receiver=new ReceiverSession(new WarmupTransport(),new FakeCodec(false,200),output);
        await receiver.StartAsync(new AppSettings{Width=16,Height=16,Decoder="d3d11va",JitterMs=30});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(receiver.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(receiver.Error);Assert.Contains(12ul,output.Ids);Assert.Equal(1,receiver.Metrics.Snapshot().Counters["dependency_resets"]);
    }
    private sealed class WarmupTransport:FakePlugin,ITransportPlugin {
        public ValueTask SendAsync(VideoFrame frame,IPEndPoint endpoint,CancellationToken token)=>ValueTask.CompletedTask;
        public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token){for(ulong i=1;i<=12;i++){yield return Frame(i,i==1);await Task.Delay(30,token);}}
    }
    [Fact] public async Task SlowFirstDecodeDoesNotRepeatedlyResetTheDecoder() {
        var codec=new FakeCodec(false,150);var output=new FakeOutput();
        await using var receiver=new ReceiverSession(new FakeTransport([(1,true),(2,false),(3,false)]),codec,output);
        await receiver.StartAsync(new AppSettings{Width=16,Height=16,JitterMs=30});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(receiver.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(receiver.Error);Assert.Equal(new ulong[]{2,3},output.Ids);
        Assert.Equal(1,receiver.Metrics.Snapshot().Counters["stale_dropped"]);
        Assert.False(receiver.Metrics.Snapshot().Counters.ContainsKey("decode_errors"));
    }
    [Fact] public async Task GpuDeviceLossWaitsForKeyframeAndRecoversWithNewDecoder() {
        var output=new RecoveryOutput();
        await using var receiver=new ReceiverSession(new FakeTransport([(1,true),(2,false),(3,true),(4,true)]),new FakeCodec(false),output);
        await receiver.StartAsync(new AppSettings{Width=16,Height=16,Decoder="d3d11va-direct",JitterMs=500});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));while(receiver.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(receiver.Error);Assert.Equal(new ulong[]{3,4},output.Ids);
        Assert.Equal(1,receiver.Metrics.Snapshot().Counters["gpu_device_losses"]);
        Assert.Equal(1,receiver.Metrics.Snapshot().Counters["gpu_device_recoveries"]);
    }
    [Fact] public async Task DirectDecoderRejectsCpuOnlyOutputBeforeStarting() {
        var codec=new FakeCodec(false);await using var receiver=new ReceiverSession(new FakeTransport([]),codec,new FakeOutput());
        await Assert.ThrowsAsync<NotSupportedException>(()=>receiver.StartAsync(new AppSettings{Decoder="d3d11va-direct"}));Assert.Null(codec.InitializedSettings);
    }
    private sealed class RecoveryOutput:FakePlugin,IOutputPlugin,IGpuVideoOutput {
        public object? View=>null;public List<ulong> Ids=[];private bool lost;
        public ValueTask PresentAsync(VideoFrame frame,CancellationToken token){if(!lost){lost=true;throw new GpuDeviceLostException("test device lost");}Ids.Add(frame.Metadata.FrameId);return ValueTask.CompletedTask;}
    }
    [Fact] public async Task SynchronousAudioDoesNotPreventVideoFromStarting() {
        var transport=new FakeAudioTransport();
        await using var sender=new SenderSession(new FakeInput(),new FakeCodec(true),transport,new SynchronousAudio());
        await sender.StartAsync(new AppSettings{Width=16,Height=16,AudioEnabled=true});
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(3));
        while(sender.IsRunning)await Task.Delay(5,timeout.Token);
        Assert.Null(sender.Error);Assert.Equal(1,sender.Metrics.Snapshot().Counters["sent_frames"]);
    }
    private sealed class SynchronousAudio:FakePlugin,IAudioInputPlugin {
        public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
            await Task.CompletedTask;ulong sequence=0;
            while(!token.IsCancellationRequested){Thread.Sleep(1);yield return new(0,++sequence,AudioFormat.NowUs,Stopwatch.Frequency,new byte[AudioFormat.PacketBytes]);}
        }
    }
    [Fact] public async Task RtpLoopbackPreflightDiscoversFileFormatWithoutStartingPlayback() {
        await using var input=new FakeMediaFile();
        var format=await PipelineSession.ProbeInputFormatAsync(input,new AppSettings{Width=16,Height=16});
        Assert.Equal(input.SourceFormat,format);Assert.Equal(1,input.Initializations);Assert.Equal(0,input.Starts);
    }
    [Fact] public async Task CaptureSourceFormatAndSelectionReachEncoder() {
        var capture=new FakeCapture();var codec=new FakeCodec(false);
        await using var sender=new SenderSession(capture,codec,new FakeTransport([]));
        await sender.StartAsync(new AppSettings{Width=16,Height=16,Device="stable-id",CaptureFormatId="format-id"});
        Assert.Equal(capture.SourceFormat,codec.InitializedSettings!.Format);
        Assert.Equal(capture.SourceFormat,sender.ActiveFormat);
        Assert.Equal("stable-id",capture.Initialized!.Get("device"));Assert.Equal("format-id",capture.Initialized.Get("captureFormat"));
    }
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
    private sealed class FakeCapture:FakePlugin,IVideoCaptureInput {
        public PluginSettings? Initialized;
        public VideoFormat SourceFormat=>new(352,198,30,CodecId.H264);
        public bool IsCompressed=>false;public IReadOnlyList<string> Devices=>[];
        public Task<IReadOnlyList<VideoCaptureDevice>> GetDevicesAsync(CancellationToken token=default)=>Task.FromResult<IReadOnlyList<VideoCaptureDevice>>([]);
        public Task<IReadOnlyList<VideoCaptureFormat>> GetFormatsAsync(string deviceId,CancellationToken token=default)=>Task.FromResult<IReadOnlyList<VideoCaptureFormat>>([]);
        public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default){Initialized=settings;return base.InitializeAsync(settings,token);}
        public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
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
    private sealed class FakeCodec(bool forbidden,int firstDecodeDelayMs=0):FakePlugin,ICodecPlugin {
        private int decodeCalls;
        public PluginSettings? InitializedSettings;
        public override ValueTask InitializeAsync(PluginSettings s,CancellationToken token=default) {
            if(forbidden)throw new InvalidOperationException("Encoder initialized during bypass");
            InitializedSettings=s;return base.InitializeAsync(s,token);
        }
        public ValueTask<VideoFrame?> EncodeAsync(VideoFrame f,CancellationToken token)=>throw new InvalidOperationException("Encoder called during bypass");
        public async ValueTask<VideoFrame?> DecodeAsync(VideoFrame f,CancellationToken token){if(++decodeCalls==1 && firstDecodeDelayMs>0)await Task.Delay(firstDecodeDelayMs,token);return Frame(f.Metadata.FrameId,f.Metadata.Keyframe,CodecId.Bgra);}
        public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
    }
    private sealed class FakeOutput:FakePlugin,IOutputPlugin {
        public List<ulong> Ids=[];public object? View=>null;
        public ValueTask PresentAsync(VideoFrame f,CancellationToken token){Ids.Add(f.Metadata.FrameId);return ValueTask.CompletedTask;}
    }
}
