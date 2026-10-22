using System.Collections.Concurrent;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Dragonet.Core;
using Dragonet.Sdk;
using Xunit;

namespace Dragonet.Tests;

public class SenderConcurrencyTests {
    private static TaskCompletionSource Signal()=>new(TaskCreationOptions.RunContinuationsAsynchronously);
    private static async Task Until(Func<bool> predicate) {
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while(!predicate())await Task.Delay(1,timeout.Token);
    }
    [Fact]
    public async Task EncodingOverlapsSendWithOneWaitingPacketAndDropsOnlyRawInput() {
        var input=new Input();var codec=new Codec();var transport=new Transport();
        await using var sender=new SenderSession(input,codec,transport);
        await sender.StartAsync(new AppSettings{Width=16,Height=16});
        input.Push(1);await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        input.Push(2);await Until(()=>codec.Output.Count==2);
        // Send(1) is blocked, yet Encode(2) has completed. Further raw frames
        // must not be encoded until the single waiting packet has been taken.
        for(ulong i=3;i<=20;i++)input.Push(i);
        await Until(()=>sender.Books.Any(b=>b.Snapshot().Counters.GetValueOrDefault("queue_dropped")==17));
        Assert.Equal(2,codec.Output.Count);
        Assert.Contains(sender.Books,b=>b.Snapshot().Counters.GetValueOrDefault("queue_dropped")>0);
        input.Complete();transport.Release.TrySetResult();
        await Until(()=>!sender.IsRunning);
        Assert.Null(sender.Error);
        Assert.Equal(new ulong[]{1,2,20},transport.SourceIds);
        Assert.Equal(new ulong[]{1,2,3},transport.Ids);
        Assert.All(input.Buffers.Concat(codec.Output),b=>Assert.Equal(1,b.Disposals));
    }
    [Theory]
    [InlineData("stop")][InlineData("send")][InlineData("encode")][InlineData("input")]
    public async Task CancellationAndFailuresReleaseActiveAndQueuedFrames(string failure) {
        var input=new Input();var codec=new Codec();var transport=new Transport();
        await using var sender=new SenderSession(input,codec,transport);
        await sender.StartAsync(new AppSettings{Width=16,Height=16});
        input.Push(1);await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        input.Push(2);await Until(()=>codec.Output.Count==2);
        if(failure=="encode")codec.Fail=true;
        input.Push(3);await Until(()=>sender.Metrics.Snapshot().Counters.GetValueOrDefault("input_frames")==3);
        if(failure=="input")input.Complete(new InvalidOperationException("input failure"));
        else if(failure=="stop")await sender.StopAsync().WaitAsync(TimeSpan.FromSeconds(5));
        else {transport.Fail=failure=="send";transport.Release.TrySetResult();}
        await Until(()=>!sender.IsRunning);
        if(failure=="stop")Assert.Null(sender.Error);else Assert.Contains(failure+" failure",sender.Error);
        Assert.All(input.Buffers.Concat(codec.Output),b=>Assert.Equal(1,b.Disposals));
    }
    [Fact]
    public async Task CompressedInputIsBackpressuredAndPreservesEveryFrame() {
        var input=new Input(true);var codec=new Codec();var transport=new Transport();
        await using var sender=new SenderSession(input,codec,transport);
        await sender.StartAsync(new AppSettings{Width=16,Height=16});
        for(ulong i=1;i<=10;i++)input.Push(i);
        input.Complete();await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Empty(codec.Output);transport.Release.TrySetResult();await Until(()=>!sender.IsRunning);
        Assert.Null(sender.Error);Assert.Equal(Enumerable.Range(1,10).Select(i=>(ulong)i),transport.Ids);
        Assert.All(input.Buffers,b=>Assert.Equal(1,b.Disposals));
    }
    [Fact]
    public async Task AudioContinuesWhileRawVideoSendIsBlocked() {
        var input=new Input();var transport=new Transport();var audio=new AudioInput();
        await using var sender=new SenderSession(input,new Codec(),transport,audio);
        await sender.StartAsync(new AppSettings{Width=16,Height=16,AudioEnabled=true});
        input.Push(1);await transport.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        audio.Release.TrySetResult();await Until(()=>Volatile.Read(ref transport.AudioPackets)>0);
        Assert.Empty(transport.Ids);
        input.Complete();transport.Release.TrySetResult();await Until(()=>!sender.IsRunning);
        Assert.Null(sender.Error);Assert.Single(transport.Ids);
    }
    private sealed class AudioInput:Plugin,IAudioInputPlugin {
        public TaskCompletionSource Release=Signal();
        public async IAsyncEnumerable<AudioPacket> ReadAudioAsync([EnumeratorCancellation]CancellationToken token) {
            await Release.Task.WaitAsync(token);
            yield return new(0,1,AudioFormat.NowUs,System.Diagnostics.Stopwatch.Frequency,new byte[AudioFormat.PacketBytes]);
        }
    }
    private abstract class Plugin:PluginBase {
        public override PluginInfo Info=>new("test.sender","Sender fixture","1");
        public override IReadOnlyList<Capability> Capabilities=>[];
    }
    private sealed class Buffer:IVideoBuffer {
        private readonly byte[] data=new byte[100];private int disposals;
        public int Disposals=>Volatile.Read(ref disposals);
        public MemoryKind Kind=>MemoryKind.Cpu;public nint NativeHandle=>0;public int Length=>data.Length;
        public Memory<byte> CpuMemory {get{Assert.Equal(0,Disposals);return data;}}
        public void Dispose()=>Interlocked.Increment(ref disposals);
    }
    private sealed class Input(bool compressed=false):Plugin,IInputPlugin {
        private readonly Channel<VideoFrame> frames=Channel.CreateUnbounded<VideoFrame>();
        public ConcurrentBag<Buffer> Buffers=[];
        public bool IsCompressed=>compressed;public IReadOnlyList<string> Devices=>[];
        public void Push(ulong id) {
            var b=new Buffer();Buffers.Add(b);b.CpuMemory.Span[0]=(byte)id;
            Assert.True(frames.Writer.TryWrite(new(b,new(1,id,0,compressed?CodecId.H264:CodecId.Bgra,id==1,16,16,30))));
        }
        public void Complete(Exception? error=null)=>frames.Writer.TryComplete(error);
        public async IAsyncEnumerable<VideoFrame> ReadAsync([EnumeratorCancellation]CancellationToken token) {
            try{await foreach(var f in frames.Reader.ReadAllAsync(token))yield return f;}
            finally{while(frames.Reader.TryRead(out var f))f.Dispose();}
        }
    }
    private sealed class Codec:Plugin,ICodecPlugin {
        public ConcurrentBag<Buffer> Output=[];public bool Fail;
        public ValueTask<VideoFrame?> EncodeAsync(VideoFrame frame,CancellationToken token) {
            token.ThrowIfCancellationRequested();if(Fail)throw new InvalidOperationException("encode failure");
            var b=new Buffer();frame.Buffer.CpuMemory.CopyTo(b.CpuMemory);Output.Add(b);
            return ValueTask.FromResult<VideoFrame?>(new(b,frame.Metadata with{Codec=CodecId.H264}));
        }
        public ValueTask<VideoFrame?> DecodeAsync(VideoFrame frame,CancellationToken token)=>throw new NotSupportedException();
        public ValueTask ResetDecoderAsync()=>ValueTask.CompletedTask;
    }
    private sealed class Transport:Plugin,ITransportPlugin,IAudioTransportPlugin {
        public TaskCompletionSource Started=Signal(),Release=Signal();public bool Fail;
        public List<ulong> Ids=[],SourceIds=[];public int AudioPackets;
        public ValueTask SendAudioAsync(AudioPacket packet,IPEndPoint endpoint,CancellationToken token){Interlocked.Increment(ref AudioPackets);return ValueTask.CompletedTask;}
        public async IAsyncEnumerable<AudioPacket> ReceiveAudioAsync(IPEndPoint endpoint,[EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
        public async ValueTask SendAsync(VideoFrame frame,IPEndPoint endpoint,CancellationToken token) {
            Started.TrySetResult();await Release.Task.WaitAsync(token);
            if(Fail)throw new InvalidOperationException("send failure");
            Ids.Add(frame.Metadata.FrameId);SourceIds.Add(frame.Buffer.CpuMemory.Span[0]);
        }
        public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint endpoint,[EnumeratorCancellation]CancellationToken token){await Task.CompletedTask;yield break;}
    }
}
