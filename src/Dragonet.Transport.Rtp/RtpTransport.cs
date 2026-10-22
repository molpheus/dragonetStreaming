using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Transport.Rtp;

public sealed partial class RtpTransport : PluginBase,IRtpSessionTransport,IAudioTransportPlugin,IRtpClockStatus {
    public override PluginInfo Info=>new("transport.rtp2110","RTP compressed / ST 2110-22 migration","0.2.0");
    public override IReadOnlyList<Capability> Capabilities=>[
        new("H264/H265 RTP",true,"RFC 6184 FU-A/STAP-A; RFC 7798 FU/AP without DONL; fixed frame IP bytes and packet count"),
        new("ST 2110-22 conformance",false,"PTP/ST 2059, ST 2110-21 timing and independent equipment interoperability are not verified"),
        new("PCM audio",true,"48kHz L16/L24, 1ms RTP packets, 1..8 channel interleaved send/receive; common reference clock")];
    private Socket? sender,receiver,audioReceiver;private IMediaReferenceClock referenceClock=new LocalReferenceClock();private sealed record VideoPeer(IPEndPoint Endpoint,uint Ssrc);private VideoPeer? videoPeer;private ushort sequence;private bool receiving;
    private readonly SemaphoreSlim sending=new(1,1);private PtpClockPool.Lease? ptpLease;private TrafficModel? traffic;public string ClockStatus=>referenceClock.Description;
    private long epoch,nextFrame;
    private byte VideoPayloadType=>(byte)Settings.Int("rtpPayloadType",96);
    private int FrameBytes=>Settings.Int("rtpFrameBytes",131072);
    public override ValueTask InitializeAsync(PluginSettings settings,CancellationToken token=default) {
        if(settings.Get("audioOnly")!="true"){
            CompressedRtp.PayloadType(settings.Format.Codec);
            int bytes=settings.Int("rtpFrameBytes",131072);if(bytes!=0 || settings.Get("role")!="decode")CompressedRtp.PacketCount(bytes);
        }
        if(settings.Int("rtpPayloadType",96) is <96 or >127 || settings.Int("rtpAudioPayloadType",97) is <96 or >127)throw new ArgumentOutOfRangeException(nameof(settings));
        if(settings.Get("rtpAudioEncoding","L24") is not("L16" or "L24") || settings.Int("rtpAudioChannels",1) is <1 or >8)throw new NotSupportedException("48kHz L16/L24 with 1..8 channels required.");
        AudioChannelOrder.Validate(settings.Get("audioChannelOrder"),settings.Int("rtpAudioChannels",1));
        RtpNetwork.Interface(settings.Get("localInterface"));ParameterSets.Parse(settings.Get("rtpParameterSets"),settings.Format.Codec);

        return base.InitializeAsync(settings,token);
    }
    public override async ValueTask StartAsync(CancellationToken token=default) {
        if(Running)throw new InvalidOperationException("Already started.");
        if(Settings.Get("rtpClockMode","local") is not("local" or "ptp"))throw new ArgumentException("Clock mode must be local or ptp.");
        try {
            if(Settings.Get("rtpClockMode","local")=="ptp"){ptpLease=await PtpClockPool.Acquire(Settings.Get("localInterface"),Settings.Get("ptpMasterAddress"),Settings.Int("ptpDomain",127),token);referenceClock=ptpLease.Clock;if(Settings.Get("ptpExpectedIdentity") is {Length:>0} expected && !string.Equals(expected,ptpLease.Clock.Grandmaster,StringComparison.OrdinalIgnoreCase))throw new IOException("PTP grandmaster does not match SDP.");}
            else referenceClock=new LocalReferenceClock();
            await base.StartAsync(token);
        }catch{if(ptpLease!=null){await ptpLease.DisposeAsync();ptpLease=null;}throw;}
        sender=RtpNetwork.Sender(Settings.Get("localInterface"));videoPeer=null;audioTimeline.Reset();traffic=Settings.Get("audioOnly")!="true" && FrameBytes>0?new TrafficModel(CompressedRtp.PacketCount(FrameBytes),Settings.Format.Fps):null;audioSequence=(ushort)Random.Shared.Next(65536);
        sequence=(ushort)Random.Shared.Next(65536);epoch=0;nextFrame=0;
    }
    public async ValueTask SendAsync(VideoFrame frame,IPEndPoint endpoint,CancellationToken token) {
        if(!Running || sender==null)throw new InvalidOperationException("Transport not started.");
        if(frame.Metadata.Codec!=Settings.Format.Codec || frame.Metadata.Width!=Settings.Format.Width || frame.Metadata.Height!=Settings.Format.Height || frame.Metadata.Fps!=Settings.Format.Fps)throw new InvalidDataException("RTP format differs from the configured session; regenerate SDP before changing format.");
        if(frame.Metadata.StreamId==0 || endpoint.AddressFamily!=AddressFamily.InterNetwork)throw new ArgumentException("IPv4 and nonzero SSRC required.");
        await sending.WaitAsync(token);
        try {
            if(epoch==0)epoch=Stopwatch.GetTimestamp();
            long now=Stopwatch.GetTimestamp();long frameTicks=Stopwatch.Frequency/Settings.Format.Fps;
            // No catch-up burst after a slow encoder. Late slots are skipped on the RTP timeline.
            nextFrame=Math.Max(nextFrame,(long)((Int128)(now-epoch)*Settings.Format.Fps/Stopwatch.Frequency));
            uint timestamp=MediaTimestamp.Encode(referenceClock,frame.Metadata.CaptureTimestamp,90000);
            IReadOnlyList<byte[]> packets;
            try {packets=CompressedRtp.Packetize(frame.Buffer.CpuMemory.Span,frame.Metadata.Codec,sequence,timestamp,frame.Metadata.StreamId,FrameBytes,VideoPayloadType);}
            catch(InvalidDataException ex)when(ex.Message.Contains("fixed RTP frame budget",StringComparison.Ordinal)) {
                Metrics.Add("rtp_frame_budget_exceeded");
                throw new InvalidDataException($"{ex.Message} Encoded access unit: {frame.Buffer.Length} bytes; configured IP frame budget: {FrameBytes} bytes; frame ID: {frame.Metadata.FrameId}.",ex);
            }
            sequence=unchecked((ushort)(sequence+packets.Count));long start=epoch+(long)((Int128)nextFrame*Stopwatch.Frequency/Settings.Format.Fps);
            int packetIndex=0;
            foreach(var packet in packets) {
                long due=start+(long)((Int128)packetIndex*frameTicks/packets.Count);packetIndex++;
                await WaitUntil(due,token);
                if(traffic!=null)while(true) {
                    long tick=Stopwatch.GetTimestamp(),ns=referenceClock.NanosecondsAt(tick),eligible=traffic.NextTransmissionNanoseconds(ns);
                    if(eligible<=ns)break;await WaitUntil(tick+(long)((Int128)(eligible-ns)*Stopwatch.Frequency/1_000_000_000)+1,token);
                }
                await sender.SendToAsync(packet,SocketFlags.None,endpoint,token);
                if(traffic!=null){try{long occupancy=traffic.Observe(referenceClock.NanosecondsAt(Stopwatch.GetTimestamp()));Metrics.Time("st2110_21_software_cinst_packets",occupancy);if(occupancy>traffic.Limit)Metrics.Add("st2110_21_software_violations");}catch(InvalidOperationException){Metrics.Add("reference_clock_step");throw;}}
                Metrics.Add("sent_packets");Metrics.Add("sent_bytes",packet.Length);Metrics.Add("rtp_ip_bytes",packet.Length+28);
                Metrics.Time("rtp_send_lateness_ms",Math.Max(0,Stopwatch.GetElapsedTime(due).TotalMilliseconds));
            }
            nextFrame++;Metrics.Add("sent_frames");
        }catch(Exception e)when(e is not OperationCanceledException){LastError=e.Message;throw;}finally{sending.Release();}
    }
    private static async ValueTask WaitUntil(long due,CancellationToken token) {
        while(Stopwatch.GetTimestamp()<due){token.ThrowIfCancellationRequested();double left=Stopwatch.GetElapsedTime(Stopwatch.GetTimestamp(),due).TotalMilliseconds;if(left>2)await Task.Delay(Math.Max(1,(int)left-1),token);else Thread.SpinWait(32);}
    }
    public async IAsyncEnumerable<VideoFrame> ReceiveAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token) {
        if(!Running || receiving)throw new InvalidOperationException("Start first; one RTP receiver per instance.");receiving=true;
        using var socket=RtpNetwork.Receiver(bind,Settings.Get("receiveGroup"),Settings.Get("localInterface"));receiver=socket;
        var assembly=new RtpFrameAssembler(Settings.Format,FrameBytes,Metrics,VideoPayloadType,referenceClock,ParameterSets.Parse(Settings.Get("rtpParameterSets"),Settings.Format.Codec));var bytes=new byte[65536];Task<SocketReceiveFromResult>? pending=null;
        try {

            while(Running && !token.IsCancellationRequested) {
                pending??=socket.ReceiveFromAsync(bytes,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).AsTask();
                if(await Task.WhenAny(pending,Task.Delay(10,token))!=pending){_ = referenceClock.NanosecondsAt(Stopwatch.GetTimestamp());assembly.Expire();continue;}
                var result=await pending;pending=null;
                var frame=assembly.Push(bytes.AsSpan(0,result.ReceivedBytes),(IPEndPoint)result.RemoteEndPoint);
                if(frame!=null){Volatile.Write(ref videoPeer,new VideoPeer((IPEndPoint)result.RemoteEndPoint,frame.Metadata.StreamId));yield return frame;}
            }
        }finally{receiver=null;receiving=false;socket.Dispose();if(pending!=null)try{await pending;}catch(Exception e)when(e is OperationCanceledException or SocketException or ObjectDisposedException){} }
    }
    public string CreateSessionDescription(IPEndPoint destination) {
        string codec=Settings.Format.Codec==CodecId.H264?"H264":"H265";int fps=Settings.Format.Fps;
        string fmtp=$"width={Settings.Format.Width};height={Settings.Format.Height}"+(codec=="H264"?";packetization-mode=1":";sprop-max-don-diff=0");
        int pt=VideoPayloadType;long kbps=((long)FrameBytes*fps*8+999)/1000;
        // Deliberately no SSN, TP or PTP assertion until these requirements are implemented and measured.
        var clockLines=referenceClock is PtpClockClient ptp && ptp.Synchronized
            ?new[]{$"a=ts-refclk:ptp=IEEE1588-2008:{ptp.Grandmaster}:{ptp.Domain}","a=mediaclk:direct=0"}
            :new[]{"a=x-dragonet-clock:local-unsynchronized"};
        var lines=new List<string>{"v=0","o=- 1 1 IN IP4 127.0.0.1","s=Dragonet ST 2110 migration - conformance not certified","t=0 0"};
        if(Settings.Get("audioOnly")!="true"){
            lines.AddRange(new[]{$"m=video {destination.Port} RTP/AVP {pt}",$"c=IN IP4 {destination.Address}",$"b=AS:{kbps}",$"a=rtpmap:{pt} {codec}/90000",$"a=framerate:{fps.ToString(CultureInfo.InvariantCulture)}",$"a=fmtp:{pt} {fmtp}"});
            lines.AddRange(clockLines);if(FrameBytes>0)lines.Add($"a=x-dragonet-frame-ip-bytes:{FrameBytes}");
        }
        if(Settings.Get("audioEnabled")=="true") {
            int port=Settings.Int("audioPort",destination.Port+2),audioPt=Settings.Int("rtpAudioPayloadType",97);
            var address=Settings.Get("audioDestination");if(address.Length==0)address=destination.Address.ToString();
            string order=AudioChannelOrder.Validate(Settings.Get("audioChannelOrder"),Settings.Int("rtpAudioChannels",1));
            lines.AddRange(new[]{$"m=audio {port} RTP/AVP {audioPt}",$"c=IN IP4 {address}",$"a=rtpmap:{audioPt} {Settings.Get("rtpAudioEncoding","L24")}/48000/{Settings.Int("rtpAudioChannels",1)}",$"a=fmtp:{audioPt} channel-order={order}","a=ptime:1","a=maxptime:1"});lines.AddRange(clockLines);
        }
        lines.Add("");return string.Join("\r\n",lines);
    }
    public override async ValueTask StopAsync(){receiver?.Dispose();audioReceiver?.Dispose();await sending.WaitAsync();try{sender?.Dispose();sender=null;if(ptpLease!=null){await ptpLease.DisposeAsync();ptpLease=null;}await base.StopAsync();}finally{sending.Release();}}
}

// A bounded one-frame reorder window. The fixed profile is agreed out of band.
public sealed class RtpFrameAssembler(VideoFormat format,int frameIpBytes,MetricBook metrics,byte? payloadType=null,IMediaReferenceClock? clock=null,byte[]? parameterSets=null) {
    private readonly int count=frameIpBytes==0?0:CompressedRtp.PacketCount(frameIpBytes);
    private readonly Dictionary<ushort,RtpPacket> packets=[];
    private IPEndPoint? peer;private uint ssrc,timestamp,closedTimestamp;private bool active,closed;
    private long started,lastArrival,localEpoch;private uint rtpEpoch;private ushort first;private ulong frameId;
    private long ipBytes;
    public void Expire(){if(active && Stopwatch.GetElapsedTime(started).TotalMilliseconds>Math.Max(100,2000.0/format.Fps)){packets.Clear();active=false;closed=true;closedTimestamp=timestamp;metrics.Add("rtp_incomplete_frames");}}
    public VideoFrame? Push(ReadOnlySpan<byte> datagram,IPEndPoint endpoint) {
        Expire();
        if(datagram.Length>1452 || !RtpPacket.TryParse(datagram,out var packet) || packet.Ssrc==0 || packet.PayloadType!=(payloadType??CompressedRtp.PayloadType(format.Codec))){metrics.Add("rtp_invalid_packets");return null;}
        long now=Stopwatch.GetTimestamp();
        if(peer==null || !peer.Equals(endpoint) || ssrc!=packet.Ssrc) {
            if(peer!=null && Stopwatch.GetElapsedTime(lastArrival).TotalSeconds<1){metrics.Add("rtp_foreign_packets");return null;}
            peer=endpoint;ssrc=packet.Ssrc;packets.Clear();active=false;closed=false;localEpoch=0;frameId=0;
        }
        lastArrival=now;
        if(closed && unchecked((int)(packet.Timestamp-closedTimestamp))<=0){metrics.Add("rtp_late_packets");return null;}
        if(active && packet.Timestamp!=timestamp) {
            if(unchecked((int)(packet.Timestamp-timestamp))<0){metrics.Add("rtp_late_packets");return null;}
            packets.Clear();active=false;metrics.Add("rtp_incomplete_frames");
        }
        if(!active){active=true;timestamp=packet.Timestamp;first=packet.Sequence;started=now;ipBytes=0;frameId++;}
        if(!packets.TryAdd(packet.Sequence,packet)){metrics.Add("rtp_duplicates");return null;}
        // Do not trigger the legacy DNET sequence-loss percentage display:
        // RTP has its own counters and does not claim that unknown loss is zero.
        ipBytes+=datagram.Length+28;metrics.Add("rtp_received_packets");metrics.Add("received_bytes",datagram.Length);
        if(packets.Count>(count==0?8192:count) || ipBytes>(frameIpBytes==0?CompressedRtp.MaxFrame:frameIpBytes)){Close();metrics.Add("rtp_invalid_frames");return null;}
        if((count!=0 && packets.Count!=count) || !packets.Values.Any(p=>p.Marker))return null;
        var ordered=packets.Values.OrderBy(p=>unchecked((short)(p.Sequence-first))).ToArray();
        try {
            if(frameIpBytes!=0 && ipBytes!=frameIpBytes)throw new InvalidDataException("RTP frame byte budget mismatch.");
            var data=CompressedRtp.Depacketize(ordered,format.Codec,out bool key,payloadType);if(key && parameterSets is {Length:>0}){if(data.Length+parameterSets.Length>CompressedRtp.MaxFrame)throw new InvalidDataException("Access unit plus parameter sets exceeds limit.");data=parameterSets.Concat(data).ToArray();}var buffer=new PooledBuffer(data.Length);data.CopyTo(buffer.CpuMemory);
            if(localEpoch==0){localEpoch=started;rtpEpoch=timestamp;}
            // Development-only local clock mapping, NOT a PTP or sender-QPC claim.
            long capture=clock==null?localEpoch+(long)((Int128)unchecked((uint)(timestamp-rtpEpoch))*Stopwatch.Frequency/90000):MediaTimestamp.Decode(clock,timestamp,90000,started);
            var result=new VideoFrame(buffer,new(ssrc,frameId,capture,format.Codec,key,format.Width,format.Height,format.Fps,started));metrics.Add("received_frames");Close();return result;
        }catch(InvalidDataException){metrics.Add("rtp_invalid_frames");Close();return null;}
    }
    private void Close(){packets.Clear();active=false;closed=true;closedTimestamp=timestamp;}
}
