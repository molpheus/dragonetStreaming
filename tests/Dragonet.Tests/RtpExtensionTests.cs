using System.Buffers.Binary;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Dragonet.Core;
using Dragonet.Sdk;
using Dragonet.Transport.Rtp;
using Xunit;
namespace Dragonet.Tests;
public class RtpExtensionTests {
    [Theory]
    [InlineData("\r\n", false)]
    [InlineData("\n", false)]
    [InlineData("\r", false)]
    [InlineData("\r\n", true)]
    [InlineData("\r", true)]
    public async Task ExportedSdpAcceptsEditorLineEndings(string newline, bool bom) {
        await using var transport = new RtpTransport();
        await transport.InitializeAsync(Config(true));
        string exported = transport.CreateSessionDescription(new(IPAddress.Parse("239.20.20.20"),17904));
        string pasted = (bom ? "\uFEFF" : "") + exported.Replace("\r\n", "\n").Replace('\r', '\n').Replace("\n", newline);
        var imported = RtpSettings.ImportSdp(new(), pasted);
        Assert.Equal(640, imported.Width); Assert.Equal(17904, imported.ReceivePort);
        Assert.Equal(17906, imported.AudioReceivePort); Assert.Equal(112, imported.RtpPayloadType);
        Assert.Equal(8192, imported.RtpFrameBytes); Assert.Equal("239.20.20.20", imported.ReceiveGroup);
    }
    [Fact] public void AudioRtpCountsSamplesDespiteCaptureTimestampJitterAndPreservesDroppedBlocks() {
        var timeline=new AudioRtpTimeline();
        Assert.Equal(1000u,timeline.Assign(10,1000));
        Assert.Equal(1240u,timeline.Assign(11,1200));
        Assert.Equal(1480u,timeline.Assign(12,1520));
        Assert.Equal(1960u,timeline.Assign(14,1900));
        Assert.Throws<InvalidDataException>(()=>timeline.Assign(14,2000));
        timeline.Reset();Assert.Equal(20u,timeline.Assign(1,20));
    }
    private static PluginSettings Config(bool audio=false)=>new(new(640,360,30,CodecId.H264),new Dictionary<string,string>{{"audioEnabled",audio?"true":"false"},{"rtpFrameBytes","8192"},{"rtpPayloadType","112"},{"audioPort","17906"}});
    [Fact] public async Task SdpImportAppliesDynamicPayloadAddressAndAudio() {
        await using var transport=new RtpTransport();await transport.InitializeAsync(Config(true));string sdp=transport.CreateSessionDescription(new(IPAddress.Parse("239.20.20.20"),17904));
        var imported=RtpSettings.ImportSdp(new(),sdp);Assert.Equal(112,imported.RtpPayloadType);Assert.Equal(640,imported.Width);Assert.Equal(8192,imported.RtpFrameBytes);Assert.Equal("239.20.20.20",imported.ReceiveGroup);Assert.True(imported.AudioEnabled);Assert.Equal(17906,imported.AudioReceivePort);Assert.Equal("L24",imported.RtpAudioEncoding);
    }
    [Theory][InlineData("L16")][InlineData("L24")]
    public void PcmNetworkOrderRoundTripsAllSignedExtremes(string encoding) {
        var values=new short[]{short.MinValue,-12345,-1,0,1,12345,short.MaxValue};var mono=new byte[96];for(int i=0;i<48;i++)BinaryPrimitives.WriteInt16LittleEndian(mono.AsSpan(i*2),values[i%values.Length]);
        var payload=PcmRtp.Encode(mono,encoding);Assert.Equal((byte)128,payload[0]);Assert.Equal((byte)0,payload[1]);Assert.Equal(mono,PcmRtp.Decode(payload,encoding,1));
    }
    [Fact] public void MultichannelReceiveDownmixesWithoutOverflow() {
        var stereo=new byte[48*2*3];for(int i=0;i<48;i++){stereo[i*6]=0x7f;stereo[i*6+1]=0xff;stereo[i*6+3]=0x80;}
        var mono=PcmRtp.Decode(stereo,"L24",2);Assert.All(mono,b=>Assert.Equal(0,b));Assert.Throws<InvalidDataException>(()=>PcmRtp.Decode(stereo,"L24",3));
    }
    [Fact] public void PcmAssemblyReordersAndPadsMissingTimeSlots() {
        var clock=new LocalReferenceClock();var metrics=new MetricBook();var assembly=new PcmRtpAssembler("L16",1,clock,metrics);var payload=new byte[96];payload[0]=1;
        uint epoch=MediaTimestamp.Encode(clock,Stopwatch.GetTimestamp(),48000);var all=new List<AudioPacket>();
        foreach(int slot in new[]{0,2,1,4,3})all.AddRange(assembly.Push(new((ushort)slot,unchecked(epoch+(uint)slot*48),42,97,false,payload),7));
        Assert.Single(all);Assert.Equal(7u,all[0].StreamId);Assert.Equal(480,all[0].Data.Length);
        assembly.Push(new(5,unchecked(epoch+240),42,97,false,payload),7);var flushed=assembly.Push(new(15,unchecked(epoch+720),42,97,false,payload),7);
        Assert.Single(flushed);Assert.Equal(4,metrics.Snapshot().Counters["audio_rtp_missing_slots"]);
    }
    [Fact] public void ReferenceClockUnwrapsBothMediaRates() {
        var clock=new LocalReferenceClock();long capture=Stopwatch.GetTimestamp()-Stopwatch.Frequency/5;
        long video=MediaTimestamp.Decode(clock,MediaTimestamp.Encode(clock,capture,90000),90000,Stopwatch.GetTimestamp());
        long audio=MediaTimestamp.Decode(clock,MediaTimestamp.Encode(clock,capture,48000),48000,Stopwatch.GetTimestamp());
        Assert.InRange(Math.Abs(video-audio)*1_000_000.0/Stopwatch.Frequency,0,30);
    }
    [Theory][InlineData("a=rtpmap:112 H264/90000","a=rtpmap:112 H264/48000")][InlineData("a=framerate:30","a=framerate:29.97")][InlineData("packetization-mode=1","packetization-mode=2")]
    public async Task SdpRejectsUnsupportedTimingOrPacketization(string from,string to) {
        await using var transport=new RtpTransport();await transport.InitializeAsync(Config());string sdp=transport.CreateSessionDescription(new(IPAddress.Loopback,17904));
        Assert.Throws<NotSupportedException>(()=>RtpSessionDescription.Parse(sdp.Replace(from,to)));
    }
    [Fact] public async Task SdpWithoutPrivateBudgetUsesBoundedExternalReceiveMode() {
        await using var transport=new RtpTransport();await transport.InitializeAsync(Config());string sdp=transport.CreateSessionDescription(new(IPAddress.Loopback,17904));
        var imported=RtpSettings.ImportSdp(new(),string.Join("\r\n",sdp.Split("\r\n").Where(l=>!l.StartsWith("a=x-dragonet-frame-ip-bytes:"))));Assert.Equal(0,imported.RtpFrameBytes);
    }
    [Fact] public void SoftwareTrafficModelDetectsBurstWithoutClaimingNicCompliance() {
        var spaced=new TrafficModel(100,25);for(int i=0;i<1000;i++)spaced.Observe(i*400000L);Assert.Equal(0,spaced.Violations);Assert.InRange(spaced.Maximum,1,2);
        var burst=new TrafficModel(100,25);for(int i=0;i<100;i++)burst.Observe(0);Assert.True(burst.Violations>0);Assert.Equal(100,burst.Maximum);
    }
    [Fact] public void PtpExchangeMathAndInvalidDelayAreChecked() {
        var servo=new PtpServo();long qpc=Stopwatch.GetTimestamp();long t=1_700_000_000_000_000_000;long offset=37000000000,delay=50000;
        for(int i=0;i<3;i++)Assert.True(servo.Observe(t,t+offset+delay,t+1_000_000_000+offset,t+1_000_000_000+delay,0,0,qpc));
        Assert.True(servo.Locked);Assert.Equal(offset,servo.OffsetNanoseconds);
        Assert.False(servo.Observe(t,t-1_000_000_000,t,t-1_000_000_000,0,0,qpc));servo.Reset();Assert.False(servo.Locked);
        byte[] stamp=new byte[10];PtpClockClient.WriteTimestamp(stamp,t);Assert.Equal(t,PtpClockClient.Timestamp(stamp));
    }
    [Fact] public async Task PtpHasNoUnsynchronizedFallback() {
        await using var client=new PtpClockClient(IPAddress.Loopback,IPAddress.Parse("127.0.0.2"),127,19419,19420,19319);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>client.StartAsync(timeout:TimeSpan.FromMilliseconds(150)));
        Assert.False(client.Synchronized);Assert.Throws<IOException>(()=>client.NanosecondsAt(Stopwatch.GetTimestamp()));
    }
    [Fact] public async Task PtpTwoStepFollowerLocksAndLosesSyncWithSoftwareLeader() {
        using var cancel=new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var eventSocket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);eventSocket.Bind(new IPEndPoint(IPAddress.Loopback,19329));
        using var generalSocket=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);generalSocket.Bind(new IPEndPoint(IPAddress.Loopback,19330));
        bool syncEnabled=true;byte[] identity={1,2,3,4,5,6,7,8,0,1};
        long TaiNow()=>(DateTime.UtcNow.Ticks-DateTime.UnixEpoch.Ticks)*100+37_000_000_000L;
        byte[] Message(byte type,int length,ushort seq) {var b=new byte[length];b[0]=type;b[1]=2;BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(2),(ushort)length);b[4]=127;b[7]=8;identity.CopyTo(b,20);BinaryPrimitives.WriteUInt16BigEndian(b.AsSpan(30),seq);b[33]=253;return b;}
        await using var client=new PtpClockClient(IPAddress.Loopback,IPAddress.Loopback,127,19429,19430,19329);var ready=client.StartAsync(cancel.Token,TimeSpan.FromSeconds(8));
        var responses=Task.Run(async()=>{var b=new byte[2048];try{while(!cancel.IsCancellationRequested){var r=await eventSocket.ReceiveFromAsync(b,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),cancel.Token);long time=TaiNow();if(r.ReceivedBytes<44 || (b[0]&15)!=1)continue;var response=Message(9,54,BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(30)));PtpClockClient.WriteTimestamp(response.AsSpan(34),time);b.AsSpan(20,10).CopyTo(response.AsSpan(44));await generalSocket.SendToAsync(response,SocketFlags.None,new IPEndPoint(IPAddress.Loopback,19430),cancel.Token);}}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}},cancel.Token);
        var messages=Task.Run(async()=>{ushort seq=0;try{while(!cancel.IsCancellationRequested){if(syncEnabled){var announce=Message(11,64,seq);announce[33]=0;announce[48]=6;identity.AsSpan(0,8).CopyTo(announce.AsSpan(53));await generalSocket.SendToAsync(announce,SocketFlags.None,new IPEndPoint(IPAddress.Loopback,19430),cancel.Token);var sync=Message(0,44,seq);sync[6]=2;long t1=TaiNow();await eventSocket.SendToAsync(sync,SocketFlags.None,new IPEndPoint(IPAddress.Loopback,19429),cancel.Token);var follow=Message(8,44,seq++);PtpClockClient.WriteTimestamp(follow.AsSpan(34),t1);await generalSocket.SendToAsync(follow,SocketFlags.None,new IPEndPoint(IPAddress.Loopback,19430),cancel.Token);}await Task.Delay(125,cancel.Token);}}catch(OperationCanceledException)when(cancel.IsCancellationRequested){}},cancel.Token);
        try {
            await ready;
            Assert.True(client.Synchronized);Assert.Equal("01-02-03-04-05-06-07-08",client.Grandmaster);Assert.InRange(Math.Abs(client.NanosecondsAt(Stopwatch.GetTimestamp())-TaiNow()),0,10_000_000);
            syncEnabled=false;await Task.Delay(750,cancel.Token);Assert.False(client.Synchronized);Assert.Throws<IOException>(()=>client.NanosecondsAt(Stopwatch.GetTimestamp()));
        }finally{cancel.Cancel();await Task.WhenAll(messages,responses);}
    }
}
