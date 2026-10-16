using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Dragonet.Core;
using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Xunit;
namespace Dragonet.Tests;
public class AudioTests {
    private static AudioPacket Packet(long pts=1_000_000,uint stream=7,byte sample=1,ulong sequence=1)=>new(stream,sequence,pts,Stopwatch.Frequency,Enumerable.Repeat(sample,AudioFormat.PacketBytes).ToArray());
    [Fact] public void AudioHeaderPreservesClockAndRejectsVideoV1() {
        var source=Packet();byte[] bytes=AudioDatagram.Write(source);
        Assert.True(bytes.Length<=1200);Assert.True(AudioDatagram.TryRead(bytes,out var read));
        Assert.Equal(source.StreamId,read!.StreamId);Assert.Equal(source.TimestampUs,read.TimestampUs);
        Assert.Equal(source.VideoClockFrequency,read.VideoClockFrequency);Assert.Equal(source.Data,read.Data);
        Assert.False(PacketHeader.TryRead(bytes,out _));
        foreach(int offset in new[]{0,4,5,6,7,36,40,41,42,44,63}) {
            var invalid=(byte[])bytes.Clone();invalid[offset]=255;Assert.False(AudioDatagram.TryRead(invalid,out _));
        }
        Assert.False(AudioDatagram.TryRead(bytes[..^1],out _));
    }
    [Fact] public void MissingPacketBecomesSilenceWithoutMovingLaterAudio() {
        var buffer=new AudioPlayoutBuffer(40);buffer.Push(Packet(),0,0);buffer.Push(Packet(1_010_000,sample:3,sequence:3),10_000,10_000);
        var bytes=new byte[AudioFormat.PacketBytes*3];buffer.Render(bytes,40_000);
        Assert.All(bytes[..480],b=>Assert.Equal((byte)1,b));Assert.All(bytes[480..960],b=>Assert.Equal((byte)0,b));Assert.All(bytes[960..],b=>Assert.Equal((byte)3,b));
        Assert.Equal(0,buffer.BufferedPackets);
    }
    [Fact] public void ReorderDuplicatesAndStreamRestartStayBounded() {
        var buffer=new AudioPlayoutBuffer(80);buffer.Push(Packet(),0,0);
        buffer.Push(Packet(1_010_000,sample:3,sequence:3),10_000,10_000);buffer.Push(Packet(1_005_000,sample:2,sequence:2),11_000,11_000);
        buffer.Push(Packet(1_005_000,sample:2,sequence:2),12_000,12_000);Assert.Equal(3,buffer.BufferedPackets);
        var bytes=new byte[1440];buffer.Render(bytes,80_000);Assert.All(bytes[480..960],b=>Assert.Equal((byte)2,b));
        buffer.Push(Packet(2_000_000,stream:8,sample:4),100_000,100_000);Assert.Equal(1,buffer.BufferedPackets);
        Assert.Equal(8u,buffer.Position(180_000,0)!.StreamId);Assert.Equal(2_000_000,buffer.Position(180_000,0)!.TimestampUs);
    }
    [Fact] public async Task SenderFrequencyIsUsedInsteadOfReceiverFrequency() {
        var frame=new FrameMetadata(7,1,4_000_000,CodecId.Bgra,true,16,16,30);
        var output=new FakeAudioOutput(new(7,1_000_000,4_000_000,Stopwatch.GetTimestamp()));
        var metrics=new MetricBook();var sync=new AvSynchronizer(output,metrics);
        Assert.True(await sync.WaitAsync(frame,80,CancellationToken.None));
        Assert.Equal(0,metrics.Snapshot().Timings["av_sync_error_ms"].Mean);
    }
    [Fact] public async Task LateVideoIsDroppedAndWaitingIsCancellable() {
        var output=new FakeAudioOutput(new(7,2_000_000,1_000_000,Stopwatch.GetTimestamp()));var metrics=new MetricBook();
        var sync=new AvSynchronizer(output,metrics);
        Assert.False(await sync.WaitAsync(new(7,1,1_000_000,CodecId.Bgra,true,16,16,30),80,CancellationToken.None));
        using var cancel=new CancellationTokenSource(20);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(async()=>await sync.WaitAsync(new(7,2,3_000_000,CodecId.Bgra,true,16,16,30),80,cancel.Token));
    }
    [Fact] public void TenMinuteClockSkewDoesNotAccumulateAudioVideoDrift() {
        var buffer=new AudioPlayoutBuffer(80);long now=0;
        for(int i=0;i<120_000;i++) {
            now=(long)(i*5000/1.0001);buffer.Push(Packet(1_000_000+i*5000L,sequence:(ulong)i+1),now,now);
        }
        long source=buffer.Position(now,0)!.TimestampUs;
        Assert.InRange(1_000_000+119_999*5000L-source,60_000,100_000);
        Assert.InRange(buffer.BufferedPackets,1,120);
    }
    [Theory][InlineData(39)][InlineData(501)]
    public void RejectOutOfRangeSyncBuffer(int milliseconds)=>Assert.Throws<ArgumentOutOfRangeException>(()=>new AudioPlayoutBuffer(milliseconds));
    [Fact] public void NoPacketsBeforeThePresentationTimeAndCopiedPacketOwnership() {
        var buffer=new AudioPlayoutBuffer(80);var packet=Packet();buffer.Push(packet,0,0);Array.Clear(packet.Data);
        var bytes=new byte[480];buffer.Render(bytes,0);Assert.All(bytes,b=>Assert.Equal((byte)0,b));
        buffer.Render(bytes,80_000);Assert.All(bytes,b=>Assert.Equal((byte)1,b));
    }
    [Fact] public async Task MissingAudioDoesNotStallEveryVideoFrame() {
        var metrics=new MetricBook();var sync=new AvSynchronizer(new NoAudioOutput(),metrics);
        var frame=new FrameMetadata(7,1,1_000_000,CodecId.Bgra,true,16,16,30);
        Assert.True(await sync.WaitAsync(frame,40,CancellationToken.None));
        Assert.True(await sync.WaitAsync(frame with{FrameId=2},40,CancellationToken.None));
        Assert.Equal(1,metrics.Snapshot().Counters["av_clock_unavailable"]);
    }
    [Fact] public async Task AudioUdpRequiresMatchingVideoSessionAndStopsCleanly() {
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var reserve=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));
        int videoPort=((IPEndPoint)reserve.LocalEndPoint!).Port;reserve.Close();
        using var audioReserve=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);audioReserve.Bind(new IPEndPoint(IPAddress.Loopback,0));
        int audioPort=((IPEndPoint)audioReserve.LocalEndPoint!).Port;audioReserve.Close();
        await using var tx=new UdpTransport();await using var rx=new UdpTransport();var settings=new PluginSettings(new(16,16,30),new Dictionary<string,string>());
        await tx.InitializeAsync(settings);await rx.InitializeAsync(settings);await tx.StartAsync();await rx.StartAsync();
        await using var videos=rx.ReceiveAsync(new(IPAddress.Loopback,videoPort),cancel.Token).GetAsyncEnumerator();var pendingVideo=videos.MoveNextAsync().AsTask();
        using var video=new VideoFrame(new PooledBuffer(16*16*4),new(7,1,Stopwatch.GetTimestamp(),CodecId.Bgra,true,16,16,30));
        await tx.SendAsync(video,new(IPAddress.Loopback,videoPort),cancel.Token);Assert.True(await pendingVideo);videos.Current.Dispose();
        await using var audio=rx.ReceiveAudioAsync(new(IPAddress.Loopback,audioPort),cancel.Token).GetAsyncEnumerator();var pendingAudio=audio.MoveNextAsync().AsTask();
        await tx.SendAudioAsync(Packet(stream:8),new(IPAddress.Loopback,audioPort),cancel.Token);
        await tx.SendAudioAsync(Packet(),new(IPAddress.Loopback,audioPort),cancel.Token);
        Assert.True(await pendingAudio);Assert.Equal(7u,audio.Current.StreamId);
        var waiting=audio.MoveNextAsync().AsTask();await rx.StopAsync();Assert.False(await waiting);
        Assert.Equal(1,rx.Metrics.Snapshot().Counters["audio_foreign_packets"]);
    }
    private sealed class FakeAudioOutput(AudioPlaybackPosition position):PluginBase,IAudioOutputPlugin {
        public override PluginInfo Info=>new("test.audio","Audio test","1");public override IReadOnlyList<Capability> Capabilities=>[];
        public AudioPlaybackPosition? PlaybackPosition=>position;
        public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token)=>ValueTask.CompletedTask;
    }
    private sealed class NoAudioOutput:PluginBase,IAudioOutputPlugin {
        public override PluginInfo Info=>new("test.audio.none","No audio test","1");public override IReadOnlyList<Capability> Capabilities=>[];
        public AudioPlaybackPosition? PlaybackPosition=>null;
        public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token)=>ValueTask.CompletedTask;
    }
}
