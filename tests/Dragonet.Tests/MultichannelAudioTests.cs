using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Dragonet.Core;
using Dragonet.Input.Test;
using Dragonet.Sdk;
using Dragonet.Transport.Rtp;
using Xunit;
namespace Dragonet.Tests;
public class MultichannelAudioTests {
    [Fact] public void EntireLostFiveMillisecondBlockIsCountedAsFiveMissingSlots() {
        var format=new AudioPcmFormat(8,24);var metrics=new MetricBook();var assembler=new PcmRtpAssembler("L24",8,new LocalReferenceClock(),metrics,format);int emitted=0;
        foreach(int block in new[]{0,2})for(int i=0;i<5;i++)emitted+=assembler.Push(new((ushort)(block*5+i),(uint)((block*5+i)*48),1,97,false,PcmRtp.Encode(Samples(format,48),"L24",format)),1).Count;
        Assert.Equal(2,emitted);Assert.Equal(1,metrics.Snapshot().Counters["audio_rtp_missing_blocks"]);Assert.Equal(5,metrics.Snapshot().Counters["audio_rtp_missing_slots"]);
    }
    [Fact] public async Task InvalidAudioPayloadCannotPinAnAudioOnlyReceiver() {
        using var reserve=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));int port=((IPEndPoint)reserve.LocalEndPoint!).Port;reserve.Close();
        using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var config=new PluginSettings(new(16,16,30,CodecId.H264),new Dictionary<string,string>{["audioOnly"]="true",["audioEnabled"]="true",["rtpAudioChannels"]="8",["audioBits"]="24"});
        await using var rx=new RtpTransport();await using var tx=new RtpTransport();await rx.InitializeAsync(config);await tx.InitializeAsync(config);await rx.StartAsync();await tx.StartAsync();
        await using var packets=rx.ReceiveAudioAsync(new(IPAddress.Loopback,port),stop.Token).GetAsyncEnumerator();var receive=packets.MoveNextAsync().AsTask();
        using var noise=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);await noise.SendToAsync(new RtpPacket(1,1,99,97,false,new byte[1]).Encode(),SocketFlags.None,new IPEndPoint(IPAddress.Loopback,port),stop.Token);
        while(rx.Metrics.Snapshot().Counters.GetValueOrDefault("audio_invalid_packets")==0)await Task.Delay(1,stop.Token);
        var format=new AudioPcmFormat(8,24);await tx.SendAudioAsync(new(1,1,AudioFormat.NowUs,Stopwatch.Frequency,Samples(format,240)){Format=format},new(IPAddress.Loopback,port),stop.Token);
        Assert.True(await receive.WaitAsync(stop.Token));Assert.Equal(format,packets.Current.Format);
    }
    [Fact] public void MonitoringOnePairDoesNotDownmixOrModifyNetworkChannels() {
        var format=new AudioPcmFormat(8,24);var pcm=Samples(format,240);var packet=new AudioPacket(1,1,0,Stopwatch.Frequency,pcm){Format=format};
        var pair=AudioMonitor.SelectPair(packet,3);Assert.Equal(8,packet.Format.Channels);Assert.Equal(new AudioPcmFormat(2,24),pair.Format);
        for(int i=0;i<240;i++)for(int c=0;c<2;c++)Assert.Equal(format.Read(pcm.AsSpan(i*24+(4+c)*3)),pair.Format.Read(pair.Data.AsSpan(i*6+c*3)));
        Assert.Throws<ArgumentOutOfRangeException>(()=>AudioMonitor.SelectPair(packet with{Format=new(2,24),Data=new byte[1440]},3));
    }
    [Theory][InlineData(1,16)][InlineData(2,16)][InlineData(4,16)][InlineData(8,16)][InlineData(1,24)][InlineData(2,24)][InlineData(4,24)][InlineData(8,24)]
    public void RtpPreservesInterleavingAndEveryPcmBit(int channels,int bits) {
        var format=new AudioPcmFormat(channels,bits);var pcm=Samples(format,48);string encoding=bits==24?"L24":"L16";
        var payload=PcmRtp.Encode(pcm,encoding,format);Assert.Equal(pcm,PcmRtp.DecodeInterleaved(payload,encoding,format));
        Assert.InRange(payload.Length+12,108,1200);
    }
    [Theory][InlineData(2,16)][InlineData(8,24)]
    public void PlayoutCopiesAllChannelsAndPadsWholeLostBlockWithoutShifting(int channels,int bits) {
        var format=new AudioPcmFormat(channels,bits);var pcm=Samples(format,240);var buffer=new AudioPlayoutBuffer(80,format:format);
        buffer.Push(new(8,1,1_000_000,Stopwatch.Frequency,pcm){Format=format},0,0);
        buffer.Push(new(8,3,1_010_000,Stopwatch.Frequency,pcm){Format=format},10_000,10_000);
        var actual=new byte[format.PacketBytes];buffer.Render(actual,80_000);Assert.Equal(pcm,actual);
        buffer.Render(actual,85_000);Assert.All(actual,b=>Assert.Equal((byte)0,b));
        buffer.Render(actual,90_000);Assert.Equal(pcm,actual);
    }
    [Fact] public void GainMuteAndMetersAreIndependentOfChannelCountAndDoNotModifyBorrowedPcm() {
        var format=new AudioPcmFormat(8,24);var source=Samples(format,240);var original=(byte[])source.Clone();
        var packet=new AudioPacket(1,1,0,Stopwatch.Frequency,source){Format=format};var controls=new AudioControls();
        controls.Set(-6.020599913279624,false);var half=controls.Process(packet);Assert.Equal(original,source);
        for(int c=0;c<8;c++)Assert.InRange(Math.Abs(format.Read(half.Data.AsSpan(c*3))*2-format.Read(source.AsSpan(c*3))),0,1);
        Assert.Equal(8,controls.Meter.Levels.Count);
        controls.Set(0,true);Assert.All(controls.Process(packet).Data,b=>Assert.Equal((byte)0,b));Assert.All(controls.Meter.Levels,v=>Assert.True(double.IsNegativeInfinity(v)));
    }
    [Fact] public void AudioOnlySdpRetainsEightChannelsOrderAndPorts() {
        const string sdp="v=0\r\nc=IN IP4 239.255.43.1\r\nm=audio 16002 RTP/AVP 115\r\na=rtpmap:115 L24/48000/8\r\na=fmtp:115 channel-order=SMPTE2110.(SGRP,SGRP)\r\na=ptime:1\r\n";
        var parsed=RtpSessionDescription.Parse(sdp);Assert.Null(parsed.Video);Assert.Equal(8,parsed.Audio!.Channels);
        var settings=RtpSettings.ImportSdp(new(),sdp);Assert.True(settings.AudioOnly);Assert.True(settings.AudioEnabled);Assert.Equal(16002,settings.AudioReceivePort);Assert.Equal("SMPTE2110.(SGRP,SGRP)",settings.AudioChannelOrder);
    }
    [Theory][InlineData("SMPTE2110.(51,ST)",8)][InlineData("SMPTE2110.(U08)",8)][InlineData("SMPTE2110.(ST)",2)]
    public void ValidatesChannelGrouping(string order,int count)=>Assert.Equal(order,AudioChannelOrder.Validate(order,count));
    [Theory][InlineData("SMPTE2110.(ST)",8)][InlineData("SMPTE2110.(XYZ)",2)][InlineData("DV.LR",2)]
    public void RejectsMismatchedOrUnknownOrder(string order,int count)=>Assert.Throws<ArgumentException>(()=>AudioChannelOrder.Validate(order,count));
    [Fact] public async Task AudioOnlyUdpSessionReceivesEightChannelsWithoutOpeningVideoOrCodec() {
        using var reserve=new Socket(AddressFamily.InterNetwork,SocketType.Dgram,ProtocolType.Udp);reserve.Bind(new IPEndPoint(IPAddress.Loopback,0));int port=((IPEndPoint)reserve.LocalEndPoint!).Port;reserve.Close();
        var output=new CollectAudio();var settings=new AppSettings{AudioOnly=true,AudioEnabled=true,TransportId="transport.rtp2110",ReceiveTransportId="transport.rtp2110",RtpAudioChannels=8,RtpAudioEncoding="L24",AudioSendPort=port,AudioReceivePort=port,SendPort=port==5000?5002:5000,ReceivePort=port==5000?5002:5000};
        await using var rx=new ReceiverSession(new RtpTransport(),new ForbiddenVideo(),new ForbiddenVideo(),output);
        await using var tx=new SenderSession(new ForbiddenVideo(),new ForbiddenVideo(),new RtpTransport(),new TestAudio());
        await rx.StartAsync(settings);await tx.StartAsync(settings);
        var packet=await output.Packet.Task.WaitAsync(TimeSpan.FromSeconds(5));Assert.Equal(new AudioPcmFormat(8,24),packet.Format);Assert.Equal(5760,packet.Data.Length);Assert.Contains(packet.Data,b=>b!=0);
        Assert.DoesNotContain("m=video",tx.SessionDescription!);Assert.Contains("L24/48000/8",tx.SessionDescription!);Assert.Null(tx.Error);Assert.Null(rx.Error);
    }
    private static byte[] Samples(AudioPcmFormat format,int frames) {
        var bytes=new byte[frames*format.BlockAlign];for(int i=0;i<frames;i++)for(int c=0;c<format.Channels;c++)format.Write(bytes.AsSpan(i*format.BlockAlign+c*format.SampleBytes),(i%2==0?1:-1)*((format.Bits==24?0x123401:1200)+c*13+i));return bytes;
    }
    private sealed class ForbiddenVideo:PluginBase,IInputPlugin,ICodecPlugin,IOutputPlugin {
        public override PluginInfo Info=>new("test.forbidden","No video","1");public override IReadOnlyList<Capability> Capabilities=>[];public object? View=>null;public bool IsCompressed=>false;public IReadOnlyList<string> Devices=>[];
        public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default)=>throw new InvalidOperationException("Audio-only must not open video.");
        public IAsyncEnumerable<VideoFrame> ReadAsync(CancellationToken token)=>throw new InvalidOperationException();
        public ValueTask<VideoFrame?> EncodeAsync(VideoFrame frame,CancellationToken token)=>throw new InvalidOperationException();
        public ValueTask<VideoFrame?> DecodeAsync(VideoFrame frame,CancellationToken token)=>throw new InvalidOperationException();
        public ValueTask ResetDecoderAsync()=>throw new InvalidOperationException();public ValueTask PresentAsync(VideoFrame frame,CancellationToken token)=>throw new InvalidOperationException();
    }
    private sealed class CollectAudio:PluginBase,IAudioOutputPlugin {
        public TaskCompletionSource<AudioPacket> Packet {get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public override PluginInfo Info=>new("test.audio","Audio collector","1");public override IReadOnlyList<Capability> Capabilities=>[];public AudioPlaybackPosition? PlaybackPosition=>null;
        public ValueTask WriteAudioAsync(AudioPacket packet,CancellationToken token){Packet.TrySetResult(packet);return ValueTask.CompletedTask;}
    }
}
