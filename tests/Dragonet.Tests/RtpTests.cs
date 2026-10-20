using System.Diagnostics;
using System.Net;
using Dragonet.Sdk;
using Dragonet.Transport.Rtp;
using Xunit;
namespace Dragonet.Tests;

public class RtpTests {
    private static byte[] Frame(CodecId codec,int length) {
        var bytes=Enumerable.Repeat((byte)0x55,length).ToArray();bytes[0]=0;bytes[1]=0;bytes[2]=0;bytes[3]=1;
        bytes[4]=codec==CodecId.H264?(byte)0x65:(byte)0x26;if(codec==CodecId.H265)bytes[5]=1;return bytes;
    }
    private static List<RtpPacket> Read(IReadOnlyList<byte[]> bytes)=>bytes.Select(b=>{Assert.True(RtpPacket.TryParse(b,out var p));return p;}).ToList();
    [Theory][InlineData(CodecId.H264,30)][InlineData(CodecId.H264,6000)][InlineData(CodecId.H265,30)][InlineData(CodecId.H265,6000)]
    public void FixedBudgetAndNalRoundTripAcrossSequenceWrap(CodecId codec,int length) {
        var frame=Frame(codec,length);var packets=CompressedRtp.Packetize(frame,codec,65530,0xfffffff0,42,16384);
        Assert.Equal(CompressedRtp.PacketCount(16384),packets.Count);Assert.Equal(16384,packets.Sum(p=>p.Length+28));
        Assert.All(packets,p=>Assert.InRange(p.Length,14,1200));var parsed=Read(packets);
        Assert.All(parsed,p=>{Assert.Equal(42u,p.Ssrc);Assert.Equal(0xfffffff0u,p.Timestamp);});
        Assert.Single(parsed,p=>p.Marker);Assert.True(parsed[^1].Marker);
        Assert.Equal(frame,CompressedRtp.Depacketize(parsed,codec,out bool key));Assert.True(key);
    }
    [Theory][InlineData(CodecId.H264)][InlineData(CodecId.H265)]
    public void ChangingCompressedSizesHaveIdenticalWireBudget(CodecId codec) {
        var a=CompressedRtp.Packetize(Frame(codec,80),codec,0,0,1,32768);var b=CompressedRtp.Packetize(Frame(codec,12000),codec,0,0,1,32768);
        Assert.Equal(a.Count,b.Count);Assert.Equal(a.Sum(p=>p.Length+28),b.Sum(p=>p.Length+28));
    }
    [Fact] public void RefusesOversizedFrameInsteadOfViolatingFixedRate() {
        Assert.Throws<InvalidDataException>(()=>CompressedRtp.Packetize(Frame(CodecId.H264,20000),CodecId.H264,0,0,1,8192));
        Assert.Throws<NotSupportedException>(()=>CompressedRtp.Packetize(Frame(CodecId.H264,80),CodecId.Bgra,0,0,1,8192));
    }
    [Fact] public void ParsesPaddingCsrcAndExtensionWithoutTreatingThemAsNal() {
        byte[] bytes=new byte[27];bytes[0]=0xb1;bytes[1]=224;bytes[17]=0x01; // extension profile is arbitrary
        bytes[19]=1; // one extension word, starts at 16
        bytes[24]=0x65;bytes[25]=0;bytes[26]=2;
        Assert.True(RtpPacket.TryParse(bytes,out var p));Assert.Equal(new byte[]{0x65},p.Payload);Assert.True(p.Marker);
        bytes[^1]=0;Assert.False(RtpPacket.TryParse(bytes,out _));
        bytes[^1]=2;bytes[19]=100;Assert.False(RtpPacket.TryParse(bytes,out _));
    }
    [Fact] public void MissingFragmentCannotProduceDecodedAccessUnit() {
        var packets=Read(CompressedRtp.Packetize(Frame(CodecId.H264,5000),CodecId.H264,0,0,1,16384));packets.RemoveAt(1);
        Assert.Throws<InvalidDataException>(()=>CompressedRtp.Depacketize(packets,CodecId.H264,out _));
    }
    [Theory][InlineData(CodecId.H264)][InlineData(CodecId.H265)]
    public void ChangedFragmentNalTypeIsRejected(CodecId codec) {
        var packets=Read(CompressedRtp.Packetize(Frame(codec,5000),codec,0,0,1,16384));
        packets[1].Payload[codec==CodecId.H264?1:2]^=1;
        Assert.Throws<InvalidDataException>(()=>CompressedRtp.Depacketize(packets,codec,out _));
    }
    [Fact] public void ExcessNalCountIsBoundedByFixedPacketProfile() {
        var bytes=Enumerable.Range(0,100).SelectMany(_=>Frame(CodecId.H264,20)).ToArray();
        Assert.Throws<InvalidDataException>(()=>CompressedRtp.Packetize(bytes,CodecId.H264,0,0,1,8192));
    }
    [Fact] public void ReordersAndIgnoresDuplicatesWithFiniteFrameBudget() {
        var codec=CodecId.H264;var original=Frame(codec,5000);var packets=CompressedRtp.Packetize(original,codec,65530,4000,1,16384);
        var metrics=new MetricBook();var assembly=new RtpFrameAssembler(new(640,360,30,codec),16384,metrics);var peer=new IPEndPoint(IPAddress.Loopback,5000);
        Assert.Null(assembly.Push(packets[2],peer));Assert.Null(assembly.Push(packets[2],peer));
        VideoFrame? output=null;foreach(var p in packets.Where((_,i)=>i!=2).Reverse())output=assembly.Push(p,peer)??output;
        using(output){Assert.NotNull(output);Assert.Equal(original,output.Buffer.CpuMemory.ToArray());Assert.True(output.Metadata.Keyframe);}
        Assert.Equal(1,metrics.Snapshot().Counters["rtp_duplicates"]);
        Assert.Null(assembly.Push(packets[^1],peer));
    }
    [Fact] public void IncompleteFrameIsDroppedAndNextFrameRecovers() {
        var original=Frame(CodecId.H265,5000);var first=CompressedRtp.Packetize(original,CodecId.H265,0,100,1,16384);
        var second=CompressedRtp.Packetize(original,CodecId.H265,100,3100,1,16384);
        var metrics=new MetricBook();var assembly=new RtpFrameAssembler(new(640,360,30,CodecId.H265),16384,metrics);var peer=new IPEndPoint(IPAddress.Loopback,5000);
        foreach(var p in first.Skip(1))Assert.Null(assembly.Push(p,peer));
        VideoFrame? output=null;foreach(var p in second)output=assembly.Push(p,peer)??output;
        using(output){Assert.NotNull(output);Assert.Equal(2ul,output.Metadata.FrameId);}
        Assert.Equal(1,metrics.Snapshot().Counters["rtp_incomplete_frames"]);
    }
    [Fact] public void RejectsForeignSourceWhileSessionActive() {
        var bytes=CompressedRtp.Packetize(Frame(CodecId.H264,50),CodecId.H264,0,100,1,8192);
        var metrics=new MetricBook();var assembly=new RtpFrameAssembler(new(640,360,30,CodecId.H264),8192,metrics);
        Assert.Null(assembly.Push(bytes[0],new(IPAddress.Loopback,5000)));Assert.Null(assembly.Push(bytes[1],new(IPAddress.Loopback,5001)));
        Assert.Equal(1,metrics.Snapshot().Counters["rtp_foreign_packets"]);
    }
    [Theory][InlineData(CodecId.H264)][InlineData(CodecId.H265)]
    public async Task SdpIdentifiesActualCodecButNeverClaimsPtpOrConformance(CodecId codec) {
        await using var transport=new RtpTransport();await transport.InitializeAsync(new(new(1920,1080,30,codec),new Dictionary<string,string>{{"rtpFrameBytes","131072"}}));
        string sdp=transport.CreateSessionDescription(new(IPAddress.Loopback,5004));
        Assert.Contains(codec==CodecId.H264?"H264/90000":"H265/90000",sdp);Assert.Contains("b=AS:31458",sdp);
        Assert.Contains("width=1920;height=1080",sdp);Assert.DoesNotContain("SSN=",sdp);Assert.DoesNotContain("ts-refclk:ptp",sdp);Assert.DoesNotContain("TP=2110",sdp);
    }
    [Fact] public async Task RtpAudioUsesSeparateL24Flow() {
        await using var transport=new RtpTransport();await transport.InitializeAsync(new(new(640,360,30,CodecId.H264),new Dictionary<string,string>{{"audioEnabled","true"},{"audioPort","5006"}}));string sdp=transport.CreateSessionDescription(new(IPAddress.Loopback,5004));Assert.Contains("m=audio 5006 RTP/AVP 97",sdp);Assert.Contains("L24/48000/1",sdp);Assert.Contains("a=ptime:1",sdp);
    }
    [Fact] public async Task RealUdpStopAndRestart() {
        var config=new PluginSettings(new(640,360,30,CodecId.H264),new Dictionary<string,string>{{"rtpFrameBytes","8192"}});
        await using var tx=new RtpTransport();await using var rx=new RtpTransport();
        for(int cycle=0;cycle<2;cycle++) {
            await tx.InitializeAsync(config);await rx.InitializeAsync(config);await tx.StartAsync();await rx.StartAsync();
            using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(5));var endpoint=new IPEndPoint(IPAddress.Loopback,16984);
            await using var reader=rx.ReceiveAsync(endpoint,cancel.Token).GetAsyncEnumerator(cancel.Token);var receiving=reader.MoveNextAsync().AsTask();
            var data=Frame(CodecId.H264,500);var buffer=new PooledBuffer(data.Length);data.AsSpan().CopyTo(buffer.CpuMemory.Span);
            using var frame=new VideoFrame(buffer,new(42,1,Stopwatch.GetTimestamp(),CodecId.H264,true,640,360,30));
            await tx.SendAsync(frame,endpoint,cancel.Token);Assert.True(await receiving);reader.Current.Dispose();
            cancel.Cancel();await tx.StopAsync();await rx.StopAsync();
        }
    }
}
