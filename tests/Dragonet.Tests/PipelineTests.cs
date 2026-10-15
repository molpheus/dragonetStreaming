using System.Diagnostics;
using System.Net;
using System.Runtime.CompilerServices;
using Dragonet.Core;
using Dragonet.Sdk;
using Xunit;
namespace Dragonet.Tests;
public class PipelineTests {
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
    private sealed class FakeInput:FakePlugin,IInputPlugin {
        public bool IsCompressed=>true;public IReadOnlyList<string> Devices=>[];
        public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token){token.ThrowIfCancellationRequested();yield return Frame(1,true);await Task.CompletedTask;}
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
        public override ValueTask InitializeAsync(PluginSettings s,CancellationToken token=default)=>forbidden?throw new InvalidOperationException("Encoder initialized during bypass"):base.InitializeAsync(s,token);
        public ValueTask<VideoFrame?> EncodeAsync(VideoFrame f,CancellationToken token)=>throw new InvalidOperationException("Encoder called during bypass");
        public ValueTask<VideoFrame?> DecodeAsync(VideoFrame f,CancellationToken token)=>ValueTask.FromResult<VideoFrame?>(Frame(f.Metadata.FrameId,f.Metadata.Keyframe,CodecId.Bgra));
        public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
    }
    private sealed class FakeOutput:FakePlugin,IOutputPlugin {
        public List<ulong> Ids=[];public object? View=>null;
        public ValueTask PresentAsync(VideoFrame f,CancellationToken token){Ids.Add(f.Metadata.FrameId);return ValueTask.CompletedTask;}
    }
}
