using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using Dragonet.Sdk;
namespace Dragonet.Transport.Rtp;
public sealed partial class RtpTransport {
    private ushort audioSequence;private bool audioReceiving;private readonly AudioRtpTimeline audioTimeline=new();
    public async ValueTask SendAudioAsync(AudioPacket packet,IPEndPoint endpoint,CancellationToken token) {
        if(!Running || sender==null)throw new InvalidOperationException("RTP transport not started.");
        if(packet.Data.Length!=packet.Format.PacketBytes || packet.StreamId==0 || packet.Format.Channels!=Settings.Int("rtpAudioChannels",1))throw new InvalidDataException("5ms PCM with configured channel count required.");
        byte pt=(byte)Settings.Int("rtpAudioPayloadType",97);string encoding=Settings.Get("rtpAudioEncoding","L24");
        long qpc=(long)((Int128)packet.TimestampUs*Stopwatch.Frequency/1_000_000);
        uint start=audioTimeline.Assign(packet.Sequence,MediaTimestamp.Encode(referenceClock,qpc,48000));long due=Math.Max(qpc,Stopwatch.GetTimestamp());
        for(int i=0;i<5;i++) {
            int size=PcmRtp.SampleFrames*packet.Format.BlockAlign;
            var payload=PcmRtp.Encode(packet.Data.AsSpan(i*size,size),encoding,packet.Format);
            var datagram=new RtpPacket(audioSequence++,unchecked(start+(uint)(i*48)),packet.StreamId,pt,false,payload).Encode();
            await WaitUntil(due+(long)((Int128)i*Stopwatch.Frequency/1000),token);
            await sender.SendToAsync(datagram,SocketFlags.None,endpoint,token);Metrics.Add("audio_sent_packets");Metrics.Add("audio_sent_bytes",datagram.Length);
        }
    }
    public async IAsyncEnumerable<AudioPacket> ReceiveAudioAsync(IPEndPoint bind,[EnumeratorCancellation]CancellationToken token) {
        if(!Running || audioReceiving)throw new InvalidOperationException("Start first; one audio receiver per instance.");audioReceiving=true;
        using var socket=RtpNetwork.Receiver(bind,Settings.Get("audioReceiveGroup"),Settings.Get("localInterface"),2*1024*1024);audioReceiver=socket;
        var bytes=new byte[2048];int channels=Settings.Int("rtpAudioChannels",1);var format=new AudioPcmFormat(channels,Settings.Int("audioBits",Settings.Get("rtpAudioEncoding","L24")=="L24"?24:16));
        var assembly=new PcmRtpAssembler(Settings.Get("rtpAudioEncoding","L24"),channels,referenceClock,Metrics,format);
        IPEndPoint? audioPeer=null;uint audioSsrc=0;
        try {
            while(Running && !token.IsCancellationRequested) {
                var pending=socket.ReceiveFromAsync(bytes,SocketFlags.None,new IPEndPoint(IPAddress.Any,0),token).AsTask();
                while(!pending.IsCompleted){await Task.WhenAny(pending,Task.Delay(10,token));token.ThrowIfCancellationRequested();_ = referenceClock.NanosecondsAt(Stopwatch.GetTimestamp());}
                var result=await pending;
                var peer=Volatile.Read(ref videoPeer);var source=(IPEndPoint)result.RemoteEndPoint;
                if(!RtpPacket.TryParse(bytes.AsSpan(0,result.ReceivedBytes),out var packet) || packet.PayloadType!=Settings.Int("rtpAudioPayloadType",97) || packet.Ssrc==0){Metrics.Add("audio_invalid_packets");continue;}
                if(packet.Payload.Length!=48*channels*(Settings.Get("rtpAudioEncoding","L24")=="L24"?3:2)){Metrics.Add("audio_invalid_packets");continue;}
                uint stream;
                if(Settings.Get("audioOnly")=="true") {
                    if(audioPeer==null){audioPeer=source;audioSsrc=packet.Ssrc;}
                    if(!audioPeer.Equals(source) || audioSsrc!=packet.Ssrc){Metrics.Add("audio_foreign_packets");continue;}stream=audioSsrc;
                }else{if(peer==null || !peer.Endpoint.Address.Equals(source.Address)){Metrics.Add("audio_foreign_packets");continue;}stream=peer.Ssrc;}
                IReadOnlyList<AudioPacket> packets;
                try{packets=assembly.Push(packet,stream);}catch(InvalidDataException){Metrics.Add("audio_invalid_packets");continue;}
                Metrics.Add("audio_rtp_received_packets");Metrics.Add("audio_received_bytes",result.ReceivedBytes);
                foreach(var output in packets)yield return output;
            }
        }finally{audioReceiver=null;audioReceiving=false;}
    }
}

// Hardware buffer QPC timestamps contain jitter. RTP counts actual samples;
// a dropped host block leaves a gap instead of overlapping adjacent packets.
public sealed class AudioRtpTimeline {
    private ulong? sequence;private uint timestamp;
    public void Reset()=>sequence=null;
    public uint Assign(ulong next,uint referenceTimestamp) {
        if(sequence is {} previous) {
            if(next<=previous)throw new InvalidDataException("Audio block sequence must increase.");
            timestamp=unchecked(timestamp+(uint)((next-previous)*240));
        }else timestamp=referenceTimestamp;
        sequence=next;return timestamp;
    }
}

// Collects 1ms RTP into the host's 5ms mono blocks. Missing slots are silence;
// no samples are shifted in time. A bounded window absorbs packet reordering.
public sealed class PcmRtpAssembler(string encoding,int channels,IMediaReferenceClock clock,MetricBook metrics,AudioPcmFormat? outputFormat=null) {
    private readonly AudioPcmFormat format=outputFormat??AudioPcmFormat.Mono16;
    private sealed class Block(int bytes) {public byte[] Data=new byte[bytes];public bool[] Slots=new bool[5];}
    private readonly SortedDictionary<long,Block> blocks=[];
    private uint ssrc,hostStream,baseTimestamp,lastTimestamp;private long extended,lastEmitted=-1;private ulong sequence;
    public IReadOnlyList<AudioPacket> Push(RtpPacket packet,uint stream) {
        var pcm=outputFormat==null?PcmRtp.Decode(packet.Payload,encoding,channels):PcmRtp.DecodeInterleaved(packet.Payload,encoding,format);var result=new List<AudioPacket>();
        if(ssrc!=packet.Ssrc || hostStream!=stream){blocks.Clear();ssrc=packet.Ssrc;hostStream=stream;baseTimestamp=lastTimestamp=packet.Timestamp;extended=0;lastEmitted=-1;sequence=0;}
        long sample=extended+unchecked((int)(packet.Timestamp-lastTimestamp));if(sample<0 || sample%48!=0){metrics.Add("audio_rtp_late_packets");return result;}
        if(sample>extended){extended=sample;lastTimestamp=packet.Timestamp;}
        long key=sample/240;int slot=(int)(sample%240/48);
        if(key<=lastEmitted){metrics.Add("audio_rtp_late_packets");return result;}
        if(!blocks.TryGetValue(key,out var block))blocks[key]=block=new(format.PacketBytes);
        if(block.Slots[slot]){metrics.Add("audio_rtp_duplicates");return result;}pcm.CopyTo(block.Data,slot*PcmRtp.SampleFrames*format.BlockAlign);block.Slots[slot]=true;
        while(blocks.Count>0) {
            var first=blocks.First();if(!first.Value.Slots.All(s=>s) && key-first.Key<2 && blocks.Count<=8)break;
            blocks.Remove(first.Key);long wholeMissing=lastEmitted<0?0:Math.Max(0,first.Key-lastEmitted-1);lastEmitted=first.Key;int missing=first.Value.Slots.Count(s=>!s);
            metrics.Add("audio_rtp_missing_blocks",wholeMissing);metrics.Add("audio_rtp_missing_slots",missing+wholeMissing*5);
            uint timestamp=unchecked(baseTimestamp+(uint)(first.Key*240));long qpc=MediaTimestamp.Decode(clock,timestamp,48000,Stopwatch.GetTimestamp());
            result.Add(new(stream,++sequence,AudioFormat.ToMicroseconds(qpc,Stopwatch.Frequency),Stopwatch.Frequency,first.Value.Data){Format=format});
        }
        return result;
    }
}
