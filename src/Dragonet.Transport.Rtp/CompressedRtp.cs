using System.Buffers.Binary;
using Dragonet.Sdk;
namespace Dragonet.Transport.Rtp;

// RFC 6184 non-interleaved H264 / RFC 7798 H265 without DONL.
// Fixed IP bytes AND fixed packet count, including valid filler NALs and RTP padding.
public static class CompressedRtp {
    public const int MaxDatagram=1200,MaxFrame=8*1024*1024;
    public static int PacketCount(int frameIpBytes) {
        if(frameIpBytes<8192 || frameIpBytes>1024*1024)throw new ArgumentOutOfRangeException(nameof(frameIpBytes));
        return (frameIpBytes+999)/1000;
    }
    public static byte PayloadType(CodecId codec)=>codec switch{CodecId.H264=>96,CodecId.H265=>98,_=>throw new NotSupportedException("RTP compressed video requires H264 or H265.")};
    public static IReadOnlyList<byte[]> Packetize(ReadOnlySpan<byte> annexB,CodecId codec,ushort sequence,uint timestamp,uint ssrc,int frameIpBytes,byte? payloadType=null) {
        byte pt=payloadType??PayloadType(codec);if(pt<96 || pt>127)throw new ArgumentOutOfRangeException(nameof(payloadType));int count=PacketCount(frameIpBytes);var result=new List<byte[]>();
        foreach(var nal in Split(annexB,count)) {
            int header=codec==CodecId.H264?1:2;
            if(nal.Length<header || (nal[0]&128)!=0 || (codec==CodecId.H265 && (nal[1]&7)==0))throw new InvalidDataException("Invalid NAL header.");
            int type=codec==CodecId.H264?nal[0]&31:(nal[0]>>1)&63;
            if((codec==CodecId.H264 && (type==0 || type>=24)) || (codec==CodecId.H265 && type>=48))throw new InvalidDataException("Annex B must contain individual codec NAL units.");
            if(nal.Length<=MaxDatagram-12)Add(nal);
            else {
                int fuHeader=codec==CodecId.H264?2:3;
                for(int offset=header;offset<nal.Length;) {
                    int size=Math.Min(MaxDatagram-12-fuHeader,nal.Length-offset);var payload=new byte[fuHeader+size];
                    if(codec==CodecId.H264){payload[0]=(byte)((nal[0]&0xe0)|28);payload[1]=(byte)type;}
                    else {payload[0]=(byte)((nal[0]&0x81)|(49<<1));payload[1]=nal[1];payload[2]=(byte)type;}
                    if(offset==header)payload[fuHeader-1]|=128;if(offset+size==nal.Length)payload[fuHeader-1]|=64;
                    nal.AsSpan(offset,size).CopyTo(payload.AsSpan(fuHeader));Add(payload);offset+=size;
                }
            }
        }
        if(result.Count==0)throw new InvalidDataException("Empty Annex B access unit.");
        int remainingPackets=count-result.Count;long remaining=(long)frameIpBytes-result.Sum(p=>p.Length+28);
        int minimum=codec==CodecId.H264?42:43;
        if(remainingPackets<0 || remaining<(long)remainingPackets*minimum)throw BudgetExceeded();
        // RTP padding is limited to 255 octets per packet. It never changes the NAL data.
        for(int i=0;remaining>(long)remainingPackets*(MaxDatagram+28) && i<result.Count;i++) {
            var old=result[i];int extra=(int)Math.Min(Math.Min(255,MaxDatagram-old.Length),remaining-(long)remainingPackets*(MaxDatagram+28));
            if(extra<=0)continue;var padded=new byte[old.Length+extra];old.CopyTo(padded,0);padded[0]|=32;padded[^1]=(byte)extra;result[i]=padded;remaining-=extra;
        }
        if(remaining>(long)remainingPackets*(MaxDatagram+28))throw BudgetExceeded();
        while(remainingPackets>0) {
            int wire=(int)Math.Min(MaxDatagram+28,remaining-(long)(remainingPackets-1)*minimum);
            var filler=Enumerable.Repeat((byte)255,wire-40).ToArray();
            if(codec==CodecId.H264)filler[0]=12;else {filler[0]=76;filler[1]=1;}
            filler[^1]=128;Add(filler);remaining-=wire;remainingPackets--;
        }
        // With zero filler packets left, distribute the remaining fixed budget as RTP padding.
        for(int i=0;remaining>0 && i<result.Count;i++) {
            var old=result[i];int existing=(old[0]&32)!=0?old[^1]:0;
            int extra=(int)Math.Min(remaining,Math.Min(255-existing,MaxDatagram-old.Length));if(extra<=0)continue;
            var padded=new byte[old.Length+extra];old.CopyTo(padded,0);padded[0]|=32;padded[^1]=(byte)(existing+extra);result[i]=padded;remaining-=extra;
        }
        if(remaining!=0 || result.Count!=count)throw BudgetExceeded();
        result[^1][1]|=128;return result;
        void Add(byte[] payload) {if(result.Count>=count)throw BudgetExceeded();result.Add(new RtpPacket(unchecked((ushort)(sequence+result.Count)),timestamp,ssrc,pt,false,payload).Encode());}
    }
    private static InvalidDataException BudgetExceeded()=>new("Compressed frame exceeds the fixed RTP frame budget. Increase RTP frame IP bytes or lower encoder rate/GOP; variable-size transmission is not allowed.");
    private static List<byte[]> Split(ReadOnlySpan<byte> bytes,int maximumNals) {
        if(bytes.Length>MaxFrame)throw new InvalidDataException("Access unit exceeds 8 MiB.");
        var result=new List<byte[]>();int start=-1;
        for(int i=0;i+2<bytes.Length;) {
            int prefix=bytes[i]==0 && bytes[i+1]==0?(bytes[i+2]==1?3:i+3<bytes.Length && bytes[i+2]==0 && bytes[i+3]==1?4:0):0;
            if(prefix==0){i++;continue;}
            if(start>=0 && i>start){if(result.Count>=maximumNals)throw BudgetExceeded();result.Add(bytes[start..i].ToArray());}start=i+prefix;i+=prefix;
        }
        if(start<0)throw new InvalidDataException("Annex B start code required.");
        if(start<bytes.Length){if(result.Count>=maximumNals)throw BudgetExceeded();result.Add(bytes[start..].ToArray());}return result;
    }
    public static byte[] Depacketize(IReadOnlyList<RtpPacket> packets,CodecId codec,out bool keyframe,byte? payloadType=null) {
        PayloadType(codec);keyframe=false;using var output=new MemoryStream();bool fragment=false;int fragmentType=0;byte fragmentHeader=0,fragmentLayer=0;uint timestamp=0,ssrc=0;ushort next=0;
        for(int index=0;index<packets.Count;index++) {
            var p=packets[index];if(p.PayloadType!=(payloadType??PayloadType(codec)) || (index>0 && (p.Sequence!=next || p.Timestamp!=timestamp || p.Ssrc!=ssrc)) || p.Marker!=(index==packets.Count-1))throw new InvalidDataException("Incomplete or mixed RTP access unit.");
            next=unchecked((ushort)(p.Sequence+1));timestamp=p.Timestamp;ssrc=p.Ssrc;
            var b=p.Payload;int header=codec==CodecId.H264?1:2;if(b.Length<header || (b[0]&128)!=0 || (header==2 && (b[1]&7)==0))throw new InvalidDataException("Invalid RTP NAL.");
            int type=codec==CodecId.H264?b[0]&31:(b[0]>>1)&63;
            if(type==(codec==CodecId.H264?28:49)) {
                if(b.Length<=header+1)throw new InvalidDataException("Empty fragmentation unit.");
                byte flags=b[header];bool start=(flags&128)!=0,end=(flags&64)!=0;int original=flags&(codec==CodecId.H264?31:63);
                if(start && end || (codec==CodecId.H264 && (flags&32)!=0) || (codec==CodecId.H264 && (original==0 || original>=24)) || (codec==CodecId.H265 && original>=48))throw new InvalidDataException("Invalid fragmentation flags.");
                if(start) {
                    if(fragment)throw new InvalidDataException("Unfinished fragmentation unit.");Start();
                    if(codec==CodecId.H264)output.WriteByte((byte)((b[0]&0xe0)|original));
                    else {output.WriteByte((byte)((b[0]&0x81)|(original<<1)));output.WriteByte(b[1]);}
                    keyframe|=Key(codec,original);fragment=true;fragmentType=original;fragmentHeader=b[0];fragmentLayer=header==2?b[1]:(byte)0;
                }else if(!fragment || original!=fragmentType || b[0]!=fragmentHeader || (header==2 && b[1]!=fragmentLayer))throw new InvalidDataException("Missing or inconsistent FU start.");
                output.Write(b,header+1,b.Length-header-1);if(end)fragment=false;
            }else if(type==(codec==CodecId.H264?24:48)) {
                if(fragment)throw new InvalidDataException("Aggregation within FU.");int offset=header;
                while(offset<b.Length) {if(offset+2>b.Length)throw new InvalidDataException("Truncated aggregation.");int length=BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(offset));offset+=2;if(length<header || offset+length>b.Length)throw new InvalidDataException("Invalid aggregation size.");WriteNal(b.AsSpan(offset,length),ref keyframe);offset+=length;}
            }else {if(fragment)throw new InvalidDataException("Missing FU end.");WriteNal(b,ref keyframe);}
            if(output.Length>MaxFrame)throw new InvalidDataException("Access unit exceeds memory limit.");
        }
        if(fragment || output.Length==0)throw new InvalidDataException("Incomplete or empty access unit.");return output.ToArray();
        void Start()=>output.Write(new byte[]{0,0,0,1});
        void WriteNal(ReadOnlySpan<byte> nal,ref bool key) {
            int type=codec==CodecId.H264?nal[0]&31:(nal[0]>>1)&63;
            if((nal[0]&128)!=0 || (codec==CodecId.H264 && (type==0 || type>=24)) || (codec==CodecId.H265 && ((nal[1]&7)==0 || type>=48)))throw new InvalidDataException("Invalid single NAL.");
            if(type==(codec==CodecId.H264?12:38))return;key|=Key(codec,type);Start();output.Write(nal);
        }
    }
    private static bool Key(CodecId codec,int type)=>codec==CodecId.H264?type==5:type is >=16 and <=21;
}
