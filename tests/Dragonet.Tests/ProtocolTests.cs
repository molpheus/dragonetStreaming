using Dragonet.Sdk;
using Dragonet.Transport.Udp;
using Xunit;
namespace Dragonet.Tests;
public class ProtocolTests {
    private static VideoFrame Frame(int bytes=4000,ulong id=1) {
        var b=new PooledBuffer(bytes);new Random(42).NextBytes(b.CpuMemory.Span);return new(b,new(10,id,123456,CodecId.H264,true,1920,1080,30));
    }
    [Fact] public void HeaderRoundTrip() {
        using var frame=Frame();var packets=Packetizer.Split(frame).ToArray();Assert.Equal(4,packets.Length);
        Assert.All(packets,p=>{Assert.InRange(p.Length,65,1200);Assert.True(PacketHeader.TryRead(p,out _));});
        Assert.True(PacketHeader.TryRead(packets[0],out var h));Assert.Equal(frame.Metadata,h.Metadata);Assert.Equal((ushort)4,h.FragmentCount);
    }
    [Theory][InlineData(false)][InlineData(true)] public void ReassembleAndReorder(bool shuffle) {
        using var f=Frame(20000);var packets=Packetizer.Split(f).ToArray();if(shuffle)Array.Reverse(packets);
        using var r=new Reassembler();foreach(var p in packets)r.Push(p,0);using var output=r.Take(1);
        Assert.NotNull(output);Assert.True(f.Buffer.CpuMemory.Span.SequenceEqual(output.Buffer.CpuMemory.Span));Assert.Equal(0,r.BufferedBytes);
        if(shuffle)Assert.True(r.Metrics.Snapshot().Counters["reordered_packets"]>0);
    }
    [Fact] public void DuplicatesDoNotCompleteEarly() {
        using var f=Frame();var p=Packetizer.Split(f).ToArray();using var r=new Reassembler();
        r.Push(p[0],0);r.Push(p[0],1);r.Push(p[1],2);r.Push(p[2],3);Assert.Null(r.Take(4));
        r.Push(p[3],5);using var output=r.Take(5);Assert.NotNull(output);Assert.Equal(1,r.Metrics.Snapshot().Counters["duplicate_fragments"]);
    }
    [Fact] public void MissingFragmentsExpireWhileIdle() {
        using var f=Frame();using var r=new Reassembler(10);r.Push(Packetizer.Split(f).First(),0);Assert.Null(r.Take(11));
        Assert.Equal(0,r.BufferedBytes);Assert.Equal(3,r.Metrics.Snapshot().Counters["missing_fragments"]);
        Assert.False(r.Push(Packetizer.Split(f).Last(),12));
    }
    [Fact] public void FrameOrderAndDeadline() {
        using var a=Frame(id:1);using var b=Frame(id:2);using var r=new Reassembler(10);
        var first=Packetizer.Split(a).ToArray();r.Push(first[0],0);foreach(var p in Packetizer.Split(b,5))r.Push(p,1);
        Assert.Null(r.Take(2));using var completed=r.Take(11);Assert.NotNull(completed);Assert.Equal(2ul,completed.Metadata.FrameId);
        Assert.False(r.Push(first[1],12));
    }
    [Fact] public void MalformedHeadersAreRejected() {
        using var f=Frame();byte[] good=Packetizer.Split(f).First();
        foreach(int index in new[]{0,4,5,6,7,40,41,42,44,46,48,52}) {
            var bad=(byte[])good.Clone();bad[index]=255;Assert.False(PacketHeader.TryRead(bad,out _));
        }
        Assert.False(PacketHeader.TryRead(good[..^1],out _));Assert.False(PacketHeader.TryRead(new byte[1201],out _));
    }
    [Fact] public void MetadataConflictsDropFrame() {
        using var f=Frame();var packets=Packetizer.Split(f).ToArray();using var r=new Reassembler();r.Push(packets[0],0);
        PacketHeader.TryRead(packets[1],out var h);(h with{Width=1280}).Write(packets[1]);Assert.False(r.Push(packets[1],1));Assert.Equal(0,r.BufferedBytes);
    }
    [Fact] public void MemoryAndFrameWindowAreBounded() {
        using var r=new Reassembler(maxFrames:2);for(ulong i=1;i<10;i++){using var f=Frame(8000,i);r.Push(Packetizer.Split(f,i*8).First(),0);}
        Assert.True(r.BufferedBytes<=16384);Assert.True(r.Metrics.Snapshot().Counters["buffer_evictions"]>0);
        using var forged=Frame(id:ulong.MaxValue);Assert.False(r.Push(Packetizer.Split(forged,100).First(),1));
    }
    [Fact] public void FuzzDatagramsNeverAllocateOrThrow() {
        using var r=new Reassembler();var random=new Random(100);
        for(int i=0;i<2000;i++){var bytes=new byte[random.Next(0,1300)];random.NextBytes(bytes);Assert.False(r.Push(bytes,i));}Assert.Equal(0,r.BufferedBytes);
    }
    [Fact] public void StreamRestartRequiresIdleWindow() {
        using var f=Frame();byte[] p=Packetizer.Split(f).First();using var r=new Reassembler();r.Push(p,0);
        PacketHeader.TryRead(p,out var h);(h with{StreamId=20}).Write(p);Assert.False(r.Push(p,10));Assert.True(r.Push(p,1100));
    }
}
